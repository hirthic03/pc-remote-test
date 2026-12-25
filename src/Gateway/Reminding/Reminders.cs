using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>One reminder. The text stays on this PC and goes to his phone only, encrypted.</summary>
public sealed record Reminder
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("text")] public required string Text { get; init; }
    /// <summary>When it comes next, or when it came if it is over.</summary>
    [JsonPropertyName("at")] public required DateTimeOffset At { get; init; }
    /// <summary>On the clock of the PC, for what comes back every day.</summary>
    [JsonPropertyName("clock")] public required DateTime Clock { get; init; }
    [JsonPropertyName("every")] public Every? Every { get; init; }
    /// <summary>waiting: its time has not come. due: its time has come and he has not ticked it off.</summary>
    [JsonPropertyName("state")] public string State { get; init; } = "waiting";
    /// <summary>The alert went out to the phone.</summary>
    [JsonPropertyName("told")] public DateTimeOffset? Told { get; init; }
    /// <summary>Why no alert went out, in words for him.</summary>
    [JsonPropertyName("why")] public string? Why { get; init; }
}

/// <param name="Say">The time in words, as his PC's clock has it.</param>
/// <param name="Often">How often, in words, or null.</param>
public sealed record ReminderView([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("text")] string Text, [property: JsonPropertyName("say")] string Say, [property: JsonPropertyName("often")] string? Often, [property: JsonPropertyName("due")] bool Due, [property: JsonPropertyName("why")] string? Why);
public sealed record NewReminder([property: JsonPropertyName("text")] string? Text, [property: JsonPropertyName("at")] string? At, [property: JsonPropertyName("every")] string? Every);

/// <summary>Keeps his reminders. A file of its own, written whole each time, so a power cut leaves the old one or the new one.</summary>
public sealed class Reminders(AppPaths paths, ChainedLog log, TimeProvider time)
{
    public const int Most = 300, MaxText = 500;
    private readonly Lock _gate = new();
    private List<Reminder>? _all;
    /// <summary>For taking back: what was there before, by the name of the change. Only as long as the program runs, and the last hundred.</summary>
    private readonly LinkedList<(string Id, List<Reminder> Before, List<Reminder> After)> _changes = new();

    public DateTime Now => time.GetLocalNow().DateTime;

    private List<Reminder> Read()
    {
        if (_all is not null) return _all;
        try { return _all = AtomicFile.ReadOrNull(paths.Reminders) is { } b ? JsonSerializer.Deserialize(b, GatewayJson.Default.ListReminder) ?? [] : []; }
        catch (JsonException)
        {
            // It cannot be read. It is put aside and not written over, and he is told on the page PC.
            try { File.Copy(paths.Reminders, paths.Reminders + ".broken", overwrite: true); } catch (IOException) { }
            log.Write("reminder", "the list of reminders could not be read and was put aside");
            Broken = true;
            return _all = [];
        }
    }
    public bool Broken { get; private set; }
    private void Write(List<Reminder> all) { AtomicFile.Write(paths.Reminders, JsonSerializer.SerializeToUtf8Bytes(all, GatewayJson.Default.ListReminder)); _all = all; }

    /// <summary>What is due first, then what comes next.</summary>
    public IReadOnlyList<Reminder> All() { lock (_gate) return [.. Read().OrderByDescending(r => r.State == "due").ThenBy(r => r.At)]; }
    public IReadOnlyList<Reminder> Waiting() => [.. All().Where(r => r.State == "waiting" || r.Every is not null)];

    private DateTimeOffset Point(DateTime clock)
    {
        var zone = time.LocalTimeZone;
        // An hour that the clock leaves out in spring: the next one that there is.
        while (zone.IsInvalidTime(clock)) clock = clock.AddMinutes(30);
        return new DateTimeOffset(DateTime.SpecifyKind(clock, DateTimeKind.Unspecified), zone.GetUtcOffset(clock));
    }

    /// <returns>The name of the change, for taking it back.</returns>
    public (string Change, Reminder One) Add(string text, DateTime clock, Every? every)
    {
        text = text.Trim();
        if (text.Length == 0) throw new RefusedException("What shall I remind you of?");
        if (text.Length > MaxText) throw new RefusedException($"That is too long for a reminder. The most is {MaxText} letters.");
        if (Point(clock) <= time.GetUtcNow()) throw new RefusedException("That time is over already.");
        if (clock > Now.AddYears(20)) throw new RefusedException("That is more than 20 years ahead.");
        lock (_gate)
        {
            var all = Read();
            if (all.Count >= Most) throw new RefusedException($"There are {Most} reminders already. Delete some first.");
            var one = new Reminder { Id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), Text = text, Clock = clock, At = Point(clock), Every = every };
            return (Change([.. all, one]), one);
        }
    }

    public string Remove(IReadOnlyCollection<string> ids) { lock (_gate) return Change([.. Read().Where(r => !ids.Contains(r.Id))]); }

    public (string Change, Reminder One) Move(string id, DateTime clock, Every? every)
    {
        if (Point(clock) <= time.GetUtcNow()) throw new RefusedException("That time is over already.");
        lock (_gate)
        {
            var old = Read().FirstOrDefault(r => r.Id == id) ?? throw new RefusedException("That reminder is gone.");
            var one = old with { Clock = clock, At = Point(clock), Every = every ?? old.Every, State = "waiting", Told = null, Why = null };
            return (Change([.. Read().Select(r => r.Id == id ? one : r)]), one);
        }
    }

    /// <summary>He has seen it. One that comes back goes on to its next time, any other is over.</summary>
    public bool Tick(string id)
    {
        lock (_gate)
        {
            if (Read().FirstOrDefault(r => r.Id == id) is not { State: "due" } one) return false;
            Write([.. Read().Where(r => r.Id != id || r.Every is not null).Select(r => r.Id == id ? r with { State = "waiting", Why = null } : r)]);
            log.Write("reminder", "a reminder was ticked off");
            return true;
        }
    }

    private string Change(List<Reminder> after)
    {
        var before = Read();
        var id = "own-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        Write(after);
        _changes.AddFirst((id, before, after));
        while (_changes.Count > 100) _changes.RemoveLast();
        return id;
    }

    /// <summary>Takes one change back: what was added goes, what was deleted comes back, what was moved goes back. Other reminders stay as they are now.</summary>
    public string Undo(string change)
    {
        lock (_gate)
        {
            if (_changes.FirstOrDefault(c => c.Id == change) is not { Id: not null } c) throw new RefusedException("PC Remote was started anew since then, so this can only be changed by hand, on the page PC.");
            var now = Read().ToList();
            foreach (var added in c.After.Where(a => c.Before.All(b => b.Id != a.Id))) now.RemoveAll(r => r.Id == added.Id);
            foreach (var old in c.Before.Where(b => !c.After.Contains(b))) { now.RemoveAll(r => r.Id == old.Id); now.Add(old); }
            Write(now);
            _changes.Remove(c);
            return "Undone.";
        }
    }

    /// <summary>Those whose alert has to go out now.</summary>
    internal IReadOnlyList<Reminder> Due(DateTimeOffset now) { lock (_gate) return [.. Read().Where(r => r.At <= now && r.Told != r.At)]; }

    /// <summary>The alert went out, or nobody could be told. A repeated one gets its next time, and is shown as due until he ticks it off.</summary>
    /// <param name="why">Null when the phone was told.</param>
    internal void Went(Reminder one, string? why)
    {
        lock (_gate)
        {
            // Deleted or moved while the alert was on its way.
            if (Read().FirstOrDefault(r => r.Id == one.Id) is not { } now || now.At != one.At) return;
            if (one.Every is { } every)
            {
                var clock = every.Next(one.Clock, Now);
                now = now with { Clock = clock, At = Point(clock), State = "due", Told = null, Why = why };
            }
            else now = now with { State = "due", Told = one.At, Why = why };
            Write([.. Read().Select(r => r.Id == one.Id ? now : r)]);
            log.Write("reminder", why is null ? "a reminder was sent to the phone" : $"a reminder was due and no alert went out: {why}");
        }
    }

    // ------------------------------------------------------------------ in words

    private static readonly string[] MsDays = ["Ahad", "Isnin", "Selasa", "Rabu", "Khamis", "Jumaat", "Sabtu"], MsMonths = ["Januari", "Februari", "Mac", "April", "Mei", "Jun", "Julai", "Ogos", "September", "Oktober", "November", "Disember"];
    private static readonly string[] TaDays = ["ஞாயிறு", "திங்கள்", "செவ்வாய்", "புதன்", "வியாழன்", "வெள்ளி", "சனி"], TaMonths = ["ஜனவரி", "பிப்ரவரி", "மார்ச்", "ஏப்ரல்", "மே", "ஜூன்", "ஜூலை", "ஆகஸ்ட்", "செப்டம்பர்", "அக்டோபர்", "நவம்பர்", "டிசம்பர்"];

    /// <param name="language">0 English, 1 Malay, 2 Tamil.</param>
    public static string Say(DateTime at, int language = 0) => language switch
    {
        1 => string.Create(CultureInfo.InvariantCulture, $"{MsDays[(int)at.DayOfWeek]}, {at.Day} {MsMonths[at.Month - 1]} {at.Year}, {at:HH:mm}"),
        2 => string.Create(CultureInfo.InvariantCulture, $"{TaDays[(int)at.DayOfWeek]}, {at.Day} {TaMonths[at.Month - 1]} {at.Year}, {at:HH:mm}"),
        _ => at.ToString("dddd, d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture),
    };

    public static string? Often(Every? e, int language = 0)
    {
        if (e is null) return null;
        if (e.Days is { } d)
        {
            var names = d.Select(x => language switch { 1 => MsDays[x], 2 => TaDays[x], _ => CultureInfo.InvariantCulture.DateTimeFormat.GetDayName((DayOfWeek)x) });
            return (language switch { 1 => "setiap ", 2 => "ஒவ்வொரு ", _ => "every " }) + string.Join(", ", names);
        }
        var i = Array.IndexOf(["minute", "hour", "day", "week", "month", "year"], e.Unit);
        return language switch
        {
            1 => $"setiap {(e.N == 1 ? "" : e.N + " ")}{new[] { "minit", "jam", "hari", "minggu", "bulan", "tahun" }[i]}",
            2 => e.N == 1 ? $"ஒவ்வொரு {new[] { "நிமிடமும்", "மணி நேரமும்", "நாளும்", "வாரமும்", "மாதமும்", "ஆண்டும்" }[i]}" : $"{e.N} {new[] { "நிமிடங்களுக்கு", "மணி நேரத்திற்கு", "நாட்களுக்கு", "வாரங்களுக்கு", "மாதங்களுக்கு", "ஆண்டுகளுக்கு" }[i]} ஒருமுறை",
            _ => e.N == 1 ? $"every {e.Unit}" : $"every {e.N} {e.Unit}s",
        };
    }

    /// <summary>"day", "week:1,3", "month:2@31": how often, in one short word for the tools and the page.</summary>
    public static string? Code(Every? e) => e is null ? null : e.Days is { } d ? "days:" + string.Join(',', d) : string.Create(CultureInfo.InvariantCulture, $"{e.Unit}:{e.N}@{e.Day}");
    public static Every? Parse(string? code)
    {
        if (string.IsNullOrEmpty(code)) return null;
        var p = code.Split(':', '@');
        if (p[0] == "days" && p.Length == 2) { var d = p[1].Split(',').Select(x => int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : -1).Distinct().Order().ToList(); return d.Count > 0 && d.All(i => i is >= 0 and <= 6) ? new Every("week", 1, d) : throw new RefusedException("That is no way to repeat."); }
        var n = p.Length < 2 ? 1 : int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var a) ? a : 0;
        var day = p.Length < 3 ? 0 : int.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out var b) ? b : -1;
        if (p[0] is not ("minute" or "hour" or "day" or "week" or "month" or "year") || n is < 1 or > 1000 || p[0] == "minute" && n < 5 || day is < 0 or > 31) throw new RefusedException("That is no way to repeat.");
        return new Every(p[0], n, null, day);
    }

    public IReadOnlyList<ReminderView> View() => [.. All().Select(r => new ReminderView(r.Id, r.Text, Say(r.Clock), Often(r.Every), r.State == "due", r.Why))];
}

/// <summary>Looks every few seconds whether a reminder is due, and tells the phone. It goes on trying while the PC is without internet, and says so when it is late.</summary>
public sealed class ReminderClock(Reminders reminders, Alerts alerts, TimeProvider time, ILogger<ReminderClock> logger) : BackgroundService
{
    public static readonly TimeSpan Look = TimeSpan.FromSeconds(5), Late = TimeSpan.FromMinutes(3), Tries = TimeSpan.FromHours(24);
    private readonly Dictionary<string, (DateTimeOffset At, DateTimeOffset Next, int N)> _tries = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await LookAsync(stoppingToken); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { logger.LogWarning("The reminders could not be read or written: {Why}", e.Message); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            // Whatever it is: an error here must never end the whole program.
            catch (Exception e) { logger.LogError(e, "A look at the reminders failed."); }
            try { await Task.Delay(Look, time, stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }

    internal async Task LookAsync(CancellationToken stop)
    {
        var now = time.GetUtcNow();
        foreach (var r in reminders.Due(now))
        {
            // One that cannot be told must not hold up the others.
            try { await TellAsync(r, now, stop); }
            catch (Exception e) when (e is not (OperationCanceledException or IOException or UnauthorizedAccessException))
            {
                logger.LogError(e, "A reminder could not be told.");
                _tries[r.Id] = (r.At, now + TimeSpan.FromMinutes(1), _tries.TryGetValue(r.Id, out var t) && t.At == r.At ? t.N + 1 : 1);
            }
        }
    }

    private async Task TellAsync(Reminder r, DateTimeOffset now, CancellationToken stop)
    {
        (DateTimeOffset At, DateTimeOffset Next, int N) tried = _tries.TryGetValue(r.Id, out var t) && t.At == r.At ? t : (r.At, now, 0);
        if (tried.Next > now) return;
        var late = now - r.At > Late;
        var clock = r.Clock.ToString(r.Clock.Date == reminders.Now.Date ? "HH:mm" : "d MMMM, HH:mm", CultureInfo.InvariantCulture);
        var text = (late ? $"Late, it was for {clock}: " : "") + r.Text;
        var why = await alerts.SendAsync(text.Length > 400 ? text[..399] + "…" : text, stop, "reminder-" + r.Id, TimeSpan.FromHours(24));
        // Without internet it is tried again: after half a minute, and then every minute, for a day.
        if (why is not null && why != Alerts.Off && now - r.At < Tries) { _tries[r.Id] = (r.At, now + TimeSpan.FromSeconds(tried.N == 0 ? 30 : 60), tried.N + 1); return; }
        _tries.Remove(r.Id);
        reminders.Went(r, why);
    }
}

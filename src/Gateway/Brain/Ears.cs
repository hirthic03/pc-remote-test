using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Whisper.net;

namespace PcRemote.Gateway;

/// <param name="Exe">Only for tests. Otherwise it is this very program, started once more.</param>
public sealed record EarsSettings
{
    [JsonPropertyName("model")] public required string Model { get; init; }
    /// <summary>A small model that only finds out the language. It is thirty times as quick as the large one, and for this one question as good.</summary>
    [JsonPropertyName("guess")] public string? Guess { get; init; }
    /// <summary>A model of its own for Tamil. Measured on the same recordings of real people, the large one gets seven of ten words wrong and this one gets one in four, mostly where two words are written as one.</summary>
    [JsonPropertyName("tamil")] public string? Tamil { get; init; }
    [JsonPropertyName("threads")] public int Threads { get; init; } = 6;
    [JsonPropertyName("exe")] public string? Exe { get; init; }
    [JsonPropertyName("args")] public string[]? Args { get; init; }
}

/// <summary>
/// Turns speech into words, on this PC and nowhere else. The engine runs as a program of its own: if it falls over, nothing else does. It is started when he taps the microphone and ended when it was not needed for a while.
/// What he said is held in memory only. Neither the sound nor the words are written to the disk here.
/// </summary>
public sealed class Ears(EarsSettings settings, TimeProvider time, ILogger logger) : IDisposable
{
    public const int Rate = 16000, MostSeconds = 60;
    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(10), Load = TimeSpan.FromSeconds(60), Hear = TimeSpan.FromSeconds(180);
    private readonly SemaphoreSlim _one = new(1, 1);
    private Process? _p;
    private DateTimeOffset _needed;
    public string? Problem { get; private set; }
    public bool Awake => _p is { HasExited: false };

    public bool There => File.Exists(settings.Model);

    private async Task<Process> StartAsync(CancellationToken stop)
    {
        if (_p is { HasExited: false } p) return p;
        _p?.Dispose();
        _p = null;
        if (!There) throw new PipeException("The speech model is not on this PC. Start the installer again to get it.");
        var how = new ProcessStartInfo(settings.Exe ?? Environment.ProcessPath!) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var a in settings.Args ?? ["ears"]) how.ArgumentList.Add(a);
        how.ArgumentList.Add(settings.Model);
        how.ArgumentList.Add(settings.Threads.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var more in new[] { settings.Guess, settings.Tamil }) how.ArgumentList.Add(more is not null && File.Exists(more) ? more : "");
        var made = Process.Start(how) ?? throw new PipeException("The speech engine did not start.");
        ChildGuard.Tie(made);
        // His other work comes first.
        try { made.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        made.ErrorDataReceived += (_, _) => { };
        made.BeginErrorReadLine();
        _p = made;
        var hello = await AnswerAsync(made, Load, stop);
        if (hello?["ready"]?.GetValue<bool>() != true) { End(); throw new PipeException($"The speech engine could not open its model. {hello?["why"]?.GetValue<string>()}".Trim()); }
        return made;
    }

    private static async Task<JsonObject?> AnswerAsync(Process p, TimeSpan life, CancellationToken stop)
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(stop);
        end.CancelAfter(life);
        var line = await ReadLineAsync(p.StandardOutput.BaseStream, end.Token);
        return line is null ? null : JsonNode.Parse(line) as JsonObject;
    }
    private static async Task<string?> ReadLineAsync(Stream s, CancellationToken stop)
    {
        var all = new List<byte>(256);
        var one = new byte[1];
        while (await s.ReadAsync(one, stop) == 1) { if (one[0] == (byte)'\n') return Encoding.UTF8.GetString([.. all]); if (all.Count > 200_000) return null; all.Add(one[0]); }
        return null;
    }

    public async Task WakeAsync(CancellationToken stop)
    {
        await _one.WaitAsync(stop);
        try { _needed = time.GetUtcNow(); await StartAsync(stop); Problem = null; }
        catch (Exception e) when (IsLine(e)) { End(); Problem = "The speech engine does not start."; throw new PipeException(Problem); }
        catch (PipeException e) { Problem = e.Message; throw; }
        finally { _one.Release(); }
    }

    /// <param name="pcm">16 bit, one channel, 16000 a second.</param>
    /// <param name="language">en, ms, ta or auto.</param>
    /// <param name="names">Words that are likely to come, such as the names of his customers.</param>
    public async Task<JsonObject> HearAsync(byte[] pcm, string language, string names, CancellationToken stop)
    {
        if (pcm.Length % 2 != 0 || pcm.Length > Rate * 2 * MostSeconds) throw new PipeException("That piece of speech cannot be used.");
        if (language is not ("en" or "ms" or "ta" or "auto")) throw new PipeException("That language is not known here.");
        await _one.WaitAsync(stop);
        try
        {
            _needed = time.GetUtcNow();
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var p = await StartAsync(stop);
                    var head = Encoding.UTF8.GetBytes(new JsonObject { ["bytes"] = pcm.Length, ["language"] = language, ["names"] = names }.ToJsonString() + "\n");
                    await p.StandardInput.BaseStream.WriteAsync(head, stop);
                    await p.StandardInput.BaseStream.WriteAsync(pcm, stop);
                    await p.StandardInput.BaseStream.FlushAsync(stop);
                    var said = await AnswerAsync(p, Hear, stop) ?? throw new IOException("The engine ended.");
                    if (said["why"]?.GetValue<string>() is { } why) throw new PipeException(why);
                    (_needed, Problem) = (time.GetUtcNow(), null);
                    return said;
                }
                // It fell over or hangs. A new one gets the same piece once more. What he said is not lost.
                catch (Exception e) when (IsLine(e) && !stop.IsCancellationRequested)
                {
                    logger.LogWarning("The speech engine did not answer: {Kind}", e.GetType().Name);
                    End();
                    if (attempt == 2) { Problem = "The speech engine does not answer."; throw new PipeException(Problem + " Please type this one."); }
                }
                // He gave up. An answer that comes later would be taken for that of the next piece, so the engine is ended.
                catch (OperationCanceledException) { End(); throw; }
            }
        }
        finally { _one.Release(); }
    }

    private static bool IsLine(Exception e) => e is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception;

    /// <summary>Gives its memory back when nobody speaks any more.</summary>
    public void Tick() { if (Awake && time.GetUtcNow() - _needed > Idle && _one.Wait(0)) try { End(); } finally { _one.Release(); } }
    private void End() { try { _p?.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } _p?.Dispose(); _p = null; }
    public void Dispose() { End(); _one.Dispose(); }

    // ------------------------------------------------------------------ the engine, in a program of its own

    /// <summary>Reads pieces of speech from its input and writes one line for each. It ends when its input ends.</summary>
    public static async Task<int> RunAsync(string model, int threads, string guess = "", string tamil = "")
    {
        await using var input = Console.OpenStandardInput();
        await using var output = Console.OpenStandardOutput();
        async Task Say(JsonObject o) { await output.WriteAsync(Encoding.UTF8.GetBytes(o.ToJsonString() + "\n")); await output.FlushAsync(); }
        WhisperFactory factory;
        WhisperFactory? quick = null, own = null;
        try { factory = WhisperFactory.FromPath(model); if (guess.Length > 0) quick = WhisperFactory.FromPath(guess); if (tamil.Length > 0) own = WhisperFactory.FromPath(tamil); }
        catch (Exception e) { await Say(new JsonObject { ["ready"] = false, ["why"] = e.Message }); return 1; }
        using var _ = factory;
        using var __ = quick;
        using var ___ = own;
        await Say(new JsonObject { ["ready"] = true });
        while (await ReadLineAsync(input, CancellationToken.None) is { } line)
        {
            var ask = (JsonObject)JsonNode.Parse(line)!;
            var pcm = new byte[ask["bytes"]!.GetValue<int>()];
            await input.ReadExactlyAsync(pcm);
            try { await Say(await OneAsync(factory, quick ?? factory, own ?? factory, pcm, ask["language"]!.GetValue<string>(), ask["names"]?.GetValue<string>() ?? "", threads)); }
            catch (Exception e) when (e is not IOException) { await Say(new JsonObject { ["why"] = "The speech engine could not work on this: " + e.Message }); }
        }
        return 0;
    }

    private static async Task<JsonObject> OneAsync(WhisperFactory factory, WhisperFactory quick, WhisperFactory tamil, byte[] pcm, string language, string names, int threads)
    {
        var sound = new float[pcm.Length / 2];
        for (var i = 0; i < sound.Length; i++) sound[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(2 * i)) / 32768f;
        var voice = Sound.Voice(sound);
        // Whisper hears "Thank you for watching" in silence. Where there is no voice, it is not asked at all.
        if (voice.Seconds < 0.25) return new JsonObject { ["text"] = "", ["language"] = language == "auto" ? null : language, ["sure"] = 0 };
        Sound.Raise(sound, voice.Loudest);
        // It always gets its full room of 30 seconds. With half of it, it is twice as quick, but on the same recordings it got 9 of 100 Malay words wrong and not 5, said whole sentences twice, and wrote a last word that nobody had said (25 December 2026).
        WhisperProcessorBuilder Builder() => (language == "ta" ? tamil : factory).CreateBuilder().WithThreads(threads).WithNoContext().WithProbabilities();
        if (language == "auto")
        {
            await using var listen = quick.CreateBuilder().WithThreads(threads).WithNoContext().WithLanguageDetection().Build();
            language = Nearest(listen.DetectLanguage(sound));
        }
        var b = Builder().WithLanguage(language);
        if (names.Length > 0) b = b.WithPrompt(names);
        await using var p = b.Build();
        var (text, sure, n) = (new StringBuilder(), 0.0, 0);
        await foreach (var s in p.ProcessAsync(sound))
        {
            // Behind the end of the sound there is nothing to hear.
            if (s.Start.TotalSeconds >= sound.Length / (double)Rate - 0.05 && n > 0) break;
            // One or two words out of a place where nobody speaks: "Tidak." behind the end of a sentence.
            if (n > 0 && s.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length <= 3 && Sound.Loudest(sound, s.Start.TotalSeconds, s.End.TotalSeconds) < 0.12 * Sound.Loudest(sound, 0, sound.Length / (double)Rate)) continue;
            text.Append(s.Text); sure += s.Probability; n++;
        }
        return new JsonObject { ["text"] = Heard.Right(text.ToString(), names, voice.Seconds), ["language"] = language, ["sure"] = n == 0 ? 0 : Math.Round(sure / n, 2) };
    }

    /// <summary>It takes Malay for Indonesian and Tamil for one of its neighbours. He speaks three languages, so it is the nearest of them.</summary>
    internal static string Nearest(string? heard) => heard switch { "ms" or "id" or "jw" or "su" or "tl" or "min" => "ms", "ta" or "ml" or "te" or "kn" or "si" => "ta", _ => "en" };
}

internal static class Sound
{
    /// <summary>
    /// How long somebody speaks in it. A voice stands out from the noise of the room, however quiet both of them are, and lasts longer than a click.
    /// Real recordings differ by a hundred times in loudness, so nothing here is measured against a fixed number alone.
    /// </summary>
    public static (double Seconds, double Loudest) Voice(ReadOnlySpan<float> s)
    {
        const int Step = 320;
        var power = new List<double>();
        for (var i = 0; i + Step <= s.Length; i += Step) { double e = 0, mean = 0; foreach (var x in s.Slice(i, Step)) mean += x; mean /= Step; foreach (var x in s.Slice(i, Step)) e += (x - mean) * (x - mean); power.Add(Math.Sqrt(e / Step)); }
        if (power.Count == 0) return (0, 0);
        var sorted = power.Order().ToList();
        // One loud knock is not the measure of the voice: the loudest twentieth is.
        var (quiet, loud) = (sorted[power.Count / 10], sorted[^Math.Max(1, power.Count / 20)]);
        // Speech goes up and down with every syllable. What stays the same is a fan, however loud it is.
        if (loud < 0.0008 || loud < quiet * 1.8) return (0, loud);
        // Somebody who speaks without a pause leaves no quiet place. Then only what is loud enough for a voice counts.
        var floor = quiet > 0.02 && loud < quiet * 4 ? quiet * 0.8 : Math.Max(quiet * 3, loud * 0.12);
        var (run, all) = (0, 0);
        foreach (var p in power.Append(0)) if (p > floor) run++; else { if (run >= 4) all += run; run = 0; }
        return (all * Step / 16000.0, loud);
    }

    /// <summary>The loudest 60 ms between two moments. The engine is not exact about the end of a word, so a little more is looked at.</summary>
    public static double Loudest(ReadOnlySpan<float> s, double from, double to)
    {
        const int Step = 960;
        var most = 0.0;
        for (var i = Math.Max(0, (int)((from - 0.1) * Ears.Rate)); i + Step <= Math.Min(s.Length, (int)((to + 0.1) * Ears.Rate)); i += Step / 2) { double e = 0, mean = 0; foreach (var x in s.Slice(i, Step)) mean += x; mean /= Step; foreach (var x in s.Slice(i, Step)) e += (x - mean) * (x - mean); most = Math.Max(most, Math.Sqrt(e / Step)); }
        return most;
    }

    /// <summary>Brings a quiet voice up to the usual loudness. The engine hears it better, and nothing is cut off at the top.</summary>
    public static void Raise(Span<float> s, double loudest)
    {
        var top = 0f;
        foreach (var x in s) top = Math.Max(top, Math.Abs(x));
        var by = (float)Math.Min(Math.Min(0.1 / Math.Max(loudest, 1e-6), 0.95 / Math.Max(top, 1e-6f)), 60);
        if (by > 1.2f) for (var i = 0; i < s.Length; i++) s[i] *= by;
    }
}

/// <summary>What was heard, put into the form in which he would have typed it.</summary>
internal static partial class Heard
{
    public static string Right(string text, string names, double seconds)
    {
        var t = string.Join(' ', Noise().Replace(text, " ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        // The same words over and over: the engine got stuck.
        if (Again().Match(t) is { Success: true } again) t = t[..again.Groups[1].Index] + again.Groups[1].Value.Trim();
        t = Once(t);
        // It writes these when it hears nothing but noise. Nobody says them to his PC.
        if (Phantom().IsMatch(t) || seconds < 1.2 && t.Length > 60) return "";
        // In silence it repeats the names that it was given.
        if (names.Length > 0 && t.Length > 20 && names.Contains(t.TrimEnd('.', ' '), StringComparison.OrdinalIgnoreCase)) return "";
        t = Address().Replace(t, m => Join(m.Groups["a"].Value) + "@" + Join(m.Groups["b"].Value));
        t = Ending().Replace(t, m => $"{m.Groups[1].Value}.{(m.Groups[2].Value.Equals("text", StringComparison.OrdinalIgnoreCase) ? "txt" : m.Groups[2].Value.ToLowerInvariant())}");
        return t.Trim();
    }
    /// <summary>With little room the engine sometimes writes a whole sentence a second time, word for word. Nobody speaks like that, so it stands there once.</summary>
    private static string Once(string t)
    {
        var all = new List<string>();
        foreach (var s in Sentence().Matches(t).Select(m => m.Value.Trim()).Where(s => s.Length > 0))
        {
            var bare = Bare(s);
            if (bare.Length < 16 || !all.TakeLast(4).Any(o => Bare(o) == bare || (bare.Length > 24 || !".!?".Contains(s[^1])) && Bare(o).StartsWith(bare, StringComparison.Ordinal))) all.Add(s);
        }
        t = string.Join(' ', all);
        // The same without a full stop between them.
        t = Double().Replace(t, "$1");
        // "... kata pengkaji di universiti itu berkata pengkaji di universiti itu": at its end it says the last words once more.
        return Tail().Replace(t, "$1");
    }
    private static string Bare(string s) => string.Concat(s.Where(c => char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.SpacingCombiningMark or System.Globalization.UnicodeCategory.NonSpacingMark)).ToLowerInvariant();
    [GeneratedRegex(@"[^.!?]+(?:[.!?](?=\S)[^.!?]*)*[.!?]*")] private static partial Regex Sentence();
    [GeneratedRegex(@"\b(.{24,400}?)(?:[\s,;.]+\1)+(?![\p{L}\p{M}\d])", How)] private static partial Regex Double();

    [GeneratedRegex(@"(?<!\S)((?:\S+\s+){3,}\S+?)[.,!?]?(?:\s+\S+)?\s+\1(?=[.!?]?$)", How)] private static partial Regex Tail();

    /// <summary>"azlan dot o at perdana dot com dot my"</summary>
    private static string Join(string s) => Spaces().Replace(DotWord().Replace(s, "."), "").ToLowerInvariant();

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\[[^\]]{0,40}\]|\([^)]{0,30}(?:music|silence|noise|applause|laughter|muzik|inaudible)[^)]{0,30}\)|\*[^*]{1,30}\*|♪", How)] private static partial Regex Noise();
    [GeneratedRegex(@"\b(.{4,60}?)(?:[\s,.!?]+\1){3,}", How)] private static partial Regex Again();
    [GeneratedRegex(@"^(?:thank(?:s| you)(?: (?:very|so) much)?(?: for (?:watching|listening|your attention).*)?|(?:please )?(?:like and )?subscribe.*|terima kasih kerana (?:menonton|mendengar).*|terima kasih\.?|subtitles? by.*|bye[. !]*|you|\.+|நன்றி\.?)[\s.!]*$", How)] private static partial Regex Phantom();
    [GeneratedRegex(@"\b(?<a>[a-z0-9]+(?:\s*(?:\.|\bdot\b|\btitik\b)\s*[a-z0-9]+)*)\s+(?:at|di)\s+(?<b>[a-z0-9-]+(?:\s*(?:\.|\bdot\b|\btitik\b)\s*[a-z0-9-]+)*\s*(?:\.|\bdot\b|\btitik\b)\s*(?:com|my|net|org|biz|io|co|edu|gov))\b", How)] private static partial Regex Address();
    [GeneratedRegex(@"\b([\p{L}\p{M}\d_-]+)\s+(?:dot|point|titik)\s+(txt|text|pdf|docx?|xlsx?|csv|pptx?|jpe?g|png|zip|mp4)\b", How)] private static partial Regex Ending();
    [GeneratedRegex(@"\s*(?:\bdot\b|\btitik\b|\.)\s*", How)] private static partial Regex DotWord();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}

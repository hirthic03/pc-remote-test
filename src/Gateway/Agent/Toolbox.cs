using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <param name="Lines">Exactly what would happen, for the owner to read.</param>
/// <param name="Sign">For administrator commands: what the phone has to sign with the passkey.</param>
public sealed record Planned(string Id, IReadOnlyList<string> Lines, JsonObject? Sign = null);
/// <param name="Undo">The name under which it can be taken back, if it can.</param>
public sealed record Carried(string Text, string Brief, string? Undo, byte[]? Picture = null);

public interface IToolbox
{
    /// <summary>For tools that only look.</summary>
    Task<Seen> RunAsync(ToolCall call, int first, int room, CancellationToken stop);
    /// <summary>What is called exactly so. Null when that could not be found out for certain.</summary>
    Task<IReadOnlyList<(string Path, bool Folder)>?> ExactAsync(string name, string? folder, CancellationToken stop) => Task.FromResult<IReadOnlyList<(string, bool)>?>(null);
    /// <summary>Everything whose name begins with that word and has a number in it: report-01.txt, report 2 final.docx. Null when that could not be found out for certain.</summary>
    Task<IReadOnlyList<string>?> NumberedAsync(string noun, string? folder, CancellationToken stop) => Task.FromResult<IReadOnlyList<string>?>(null);
    /// <summary>Files whose name holds all these words, at most fifty. Null when that could not be found out for certain.</summary>
    /// <summary>The files that hold these words, looked for by code and not by the AI. Null when it is not known.</summary>
    Task<IReadOnlyList<string>?> InsideAsync(string words, CancellationToken stop) => Task.FromResult<IReadOnlyList<string>?>(null);
    Task<IReadOnlyList<string>?> LikeAsync(string words, CancellationToken stop) => Task.FromResult<IReadOnlyList<string>?>(null);
    Task<Planned> PlanAsync(ToolCall call, CancellationToken stop);
    Task<Carried> CarryOutAsync(ToolCall call, Planned plan, JsonObject? proof, CancellationToken stop);
    Task<string> UndoAsync(string id, CancellationToken stop);
    /// <summary>All of a file, if it is not larger than there is room for.</summary>
    Task<byte[]> BytesAsync(string path, long room, CancellationToken stop) => throw new RefusedException("Files cannot be taken here.");
    /// <summary>After the connection broke off: done, back, part, or null when nobody knows.</summary>
    Task<string?> FateAsync(string id);
}

/// <summary>The last few pictures of the screen, in memory only and for half an hour. They are never written to the disk and never given to the AI.</summary>
public sealed class Pictures(TimeProvider time)
{
    private readonly Lock _gate = new();
    private readonly LinkedList<(string Id, byte[] Png, DateTimeOffset Until)> _all = new();

    public string Keep(byte[] png)
    {
        var id = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        lock (_gate) { _all.AddFirst((id, png, time.GetUtcNow() + TimeSpan.FromMinutes(30))); while (_all.Count > 6) _all.RemoveLast(); }
        return id;
    }
    public byte[]? Find(string id) { lock (_gate) return _all.FirstOrDefault(p => p.Id == id && p.Until > time.GetUtcNow()).Png; }
}

/// <summary>What the gateway does with its own hands: reminders. They have to work also when nobody is signed in to Windows.</summary>
public sealed class OwnHands(Reminders reminders)
{
    private static DateTime At(ToolCall call) => DateTime.TryParseExact(call.Text("at"), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : throw new RefusedException("That is no time.");
    private static string Shown(ToolCall call, string text) => $"{Reminders.Say(At(call))}{(Reminders.Often(Reminders.Parse(call.Text("every"))) is { } often ? $", and then {often}" : "")}: {text}";

    public Planned Plan(ToolCall call) => new("own", [call.Tool.Name switch
    {
        "set_reminder" => $"Remind you on {Shown(call, call.Text("about")!)}",
        "move_reminder" => $"Remind you on {Shown(call, call.Text("text")!)}",
        "cancel_reminder" => $"Delete the reminder: {call.Text("text")}",
        _ => throw new RefusedException("An email goes out only from its own draft."),
    }]);

    public Carried CarryOut(ToolCall call)
    {
        switch (call.Tool.Name)
        {
            case "set_reminder": { var (change, _) = reminders.Add(call.Text("about")!, At(call), Reminders.Parse(call.Text("every"))); return new Carried("Done.", "set for " + Reminders.Say(At(call)), change); }
            case "move_reminder": { var (change, _) = reminders.Move(call.Text("which")!, At(call), Reminders.Parse(call.Text("every"))); return new Carried("Done.", "moved to " + Reminders.Say(At(call)), change); }
            default: return new Carried("Done.", "deleted", reminders.Remove(call.Text("which")!.Split(',')));
        }
    }

    public string Undo(string id) => reminders.Undo(id);
}

/// <summary>Brings an action to the part that carries it out, and its result back.</summary>
public sealed class Toolbox(AppPaths paths, Telemetry telemetry, OwnHands? own = null) : IToolbox
{
    public async Task<Seen> RunAsync(ToolCall call, int first, int room, CancellationToken stop)
    {
        if (call.Tool.Where == "gateway") return await OwnAsync(call.Tool.Name, stop);
        var body = new JsonObject { ["tool"] = call.Tool.Name, ["args"] = call.Args.DeepClone(), ["first"] = first, ["room"] = room };
        var reply = await Pipe.AskAsync(paths.Pipe(call.Tool.Where), "do", body, TimeSpan.FromSeconds(100), Absent, stop);
        return new Seen(reply!["text"]!.GetValue<string>(), [.. reply["items"]!.AsArray().Select(i => i!.GetValue<string>())], reply["brief"]!.GetValue<string>());
    }

    public async Task<IReadOnlyList<(string Path, bool Folder)>?> ExactAsync(string name, string? folder, CancellationToken stop)
    {
        try
        {
            var r = await Pipe.AskAsync(paths.Pipe("hands"), "exact", new JsonObject { ["name"] = name, ["folder"] = folder }, TimeSpan.FromSeconds(60), Absent, stop);
            return r!["whole"]!.GetValue<bool>() ? [.. r["hits"]!.AsArray().Select(h => (h!["path"]!.GetValue<string>(), h["folder"]!.GetValue<bool>()))] : null;
        }
        catch (PipeException) { return null; }
    }

    public async Task<IReadOnlyList<string>?> InsideAsync(string words, CancellationToken stop)
    {
        try { return await RunAsync(ToolBook.Check("find_text", new JsonObject { ["words"] = words }), 1, 3000, stop) is var seen && !seen.Text.Contains("just like that", StringComparison.Ordinal) ? seen.Items : []; }
        catch (Exception e) when (e is PipeException or RefusedException) { return null; }
    }
    public Task<IReadOnlyList<string>?> LikeAsync(string words, CancellationToken stop) => NamesAsync("like", words, null, stop);
    public Task<IReadOnlyList<string>?> NumberedAsync(string noun, string? folder, CancellationToken stop) => NamesAsync("numbered", noun, folder, stop);
    private async Task<IReadOnlyList<string>?> NamesAsync(string what, string name, string? folder, CancellationToken stop)
    {
        try
        {
            var r = await Pipe.AskAsync(paths.Pipe("hands"), what, new JsonObject { ["name"] = name, ["folder"] = folder }, TimeSpan.FromSeconds(60), Absent, stop);
            return r!["whole"]!.GetValue<bool>() ? [.. r["hits"]!.AsArray().Select(h => h!.GetValue<string>())] : null;
        }
        catch (PipeException) { return null; }
    }

    private string AbsentOf(ToolCall call) => call.Tool.Where == "admin" ? "The administrator helper is not running on the PC." : Absent;
    private string Absent => File.Exists(paths.HandsStopped) ? "You have stopped the AI at the PC. To let it work again, click the PC Remote icon near the clock there." : "The helper in your Windows session is not running. It starts when you sign in to Windows on the PC.";

    public async Task<Planned> PlanAsync(ToolCall call, CancellationToken stop)
    {
        if (call.Tool.Where == "gateway") return own!.Plan(call);
        var r = await Pipe.AskAsync(paths.Pipe(call.Tool.Where), "plan", new JsonObject { ["tool"] = call.Tool.Name, ["args"] = call.Args.DeepClone() }, TimeSpan.FromSeconds(75), AbsentOf(call), stop);
        return new Planned(r!["plan"]!.GetValue<string>(), [.. r["lines"]!.AsArray().Select(l => l!.GetValue<string>())], r["sign"]?.DeepClone() as JsonObject);
    }

    public async Task<Carried> CarryOutAsync(ToolCall call, Planned plan, JsonObject? proof, CancellationToken stop)
    {
        if (call.Tool.Where == "gateway") return own!.CarryOut(call);
        // Not stopped in the middle: a change that has begun is carried through, and then it can be undone.
        var r = await Pipe.AskAsync(paths.Pipe(call.Tool.Where), "carry-out", new JsonObject { ["plan"] = plan.Id, ["proof"] = proof?.DeepClone() }, TimeSpan.FromMinutes(22), AbsentOf(call), CancellationToken.None);
        return new Carried(r!["text"]!.GetValue<string>(), r["brief"]!.GetValue<string>(), r["undo"]?.GetValue<string>(), r["picture"]?.GetValue<string>() is { } p ? Convert.FromBase64String(p) : null);
    }

    public async Task<byte[]> BytesAsync(string path, long room, CancellationToken stop)
    {
        var ask = new JsonObject { ["path"] = path, ["from"] = 0L, ["count"] = LiveFiles.Chunk };
        using var all = new MemoryStream();
        while (true)
        {
            var r = (JsonObject)(await Pipe.AskAsync(paths.Pipe("hands"), "piece", ask, TimeSpan.FromMinutes(2), Absent, stop))!;
            var size = r["size"]!.GetValue<long>();
            if (size > room) throw new RefusedException($"{PathRules.Cut(path.Split('/', '\\')[^1])} is too large for an email. All files together may have {Postman.Mb(PostBox.MostFiles)}.");
            var piece = Convert.FromBase64String(r["data"]!.GetValue<string>());
            all.Write(piece);
            if (all.Length >= size) return all.ToArray();
            if (piece.Length == 0) throw new RefusedException("That file could not be read to its end.");
            // The same file as at the first piece, or none at all.
            ask = new JsonObject { ["path"] = path, ["from"] = all.Length, ["count"] = LiveFiles.Chunk, ["size"] = size, ["written"] = r["written"]!.GetValue<string>() };
        }
    }

    public async Task<string?> FateAsync(string id)
    {
        // The helper is started again within seconds, and first puts back what was cut off.
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(1500);
            try { return (await Pipe.AskAsync(paths.Pipe("hands"), "fate", new JsonObject { ["plan"] = id }, TimeSpan.FromSeconds(10), Absent, CancellationToken.None))?["fate"]?.GetValue<string>(); }
            catch (PipeException) { /* Not back yet. */ }
        }
        return null;
    }

    public async Task<string> UndoAsync(string id, CancellationToken stop)
    {
        if (id.StartsWith("own-", StringComparison.Ordinal)) return own!.Undo(id);
        var r = await Pipe.AskAsync(paths.Pipe("hands"), "undo", new JsonObject { ["plan"] = id }, TimeSpan.FromMinutes(10), Absent, CancellationToken.None);
        var left = r!["left"]!.AsArray().Select(l => l!.GetValue<string>()).ToList();
        return left.Count == 0 ? "Undone." : $"Partly undone. This stays: {string.Join(" ", left)}";
    }

    private async Task<Seen> OwnAsync(string tool, CancellationToken stop)
    {
        var s = await telemetry.ReadAsync(stop);
        var t = new StringBuilder();
        var c = CultureInfo.InvariantCulture;
        if (tool == "night_status")
        {
            if (s.Night is not { } v) return s.NightProblem is { } why ? new Seen($"The Night worker: {why}", [], "not known") : new Seen("There is no Night worker on this PC any more. Its work is over, or it was not started for more than a day.", [], "no worker");
            if (v.Problem is not null) return new Seen($"The Night worker: {v.Problem}", [], "not known");
            t.Append(c, $"Night worker: {v.Note ?? "no word"}.");
            if (v.BeatAt is { } beat) t.Append(c, $" Its last sign of life was {(s.At - beat).TotalSeconds:F0} seconds ago.");
            if (v.Job is not null) t.Append(c, $"\nJob: {v.Job}.");
            if (v.Model is not null) t.Append(c, $"\nModel: {v.Model}.");
            if (v is { Done: { } done, Total: { } total and > 0 }) t.Append(c, $"\nDone: {done} of {total} ({100.0 * done / total:F0} percent).");
            return new Seen(t.ToString(), [], v.Note ?? "no word");
        }
        if (s.Gpu is { } g) t.Append(c, $"Graphics card {g.Name}: {g.TempC:F0} degrees C (up to 83 is fine), {g.UsedMiB / 1024:F1} of {g.TotalMiB / 1024:F1} GB memory used, {g.BusyPercent:F0} percent busy.\n");
        else t.Append(c, $"Graphics card: {s.GpuProblem}\n");
        if (s.CpuPercent is { } cpu) t.Append(c, $"Processor: {cpu:F0} percent busy.\n");
        if (s is { MemoryTotalBytes: { } all, MemoryFreeBytes: { } free }) t.Append(c, $"Memory: {free / 1073741824.0:F1} GB free of {all / 1073741824.0:F1} GB.\n");
        foreach (var d in s.Disks.Where(d => d.TotalBytes > 1e9)) t.Append(c, $"Disk {d.Name}: {d.FreeBytes / 1e9:F0} GB free of {d.TotalBytes / 1e9:F0} GB.\n");
        t.Append(c, $"The PC is on for {TimeSpan.FromSeconds(s.UpSeconds) switch { { TotalDays: >= 1 } x => $"{x.Days} days and {x.Hours} hours", var x => $"{(int)x.TotalHours} hours and {x.Minutes} minutes" }}.");
        return new Seen(t.ToString(), [], "read");
    }
}

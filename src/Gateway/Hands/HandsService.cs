using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>
/// The part that works in the owner's own session with his normal rights, never as administrator.
/// It takes asks from the gateway only, and checks every one against the book and the folder rules again, as if the gateway could be wrong.
/// </summary>
public sealed class HandsService(AppPaths paths, TimeProvider time, ILogger<HandsService> logger, IPcEyes? pc = null) : BackgroundService
{
    public IReadOnlyList<string> MayConnect { get; init; } = [ServiceSid.Of(GatewayHost.ServiceName)];
    /// <summary>The program that reads a PDF in a process of its own. Null: it is read here.</summary>
    public string? Reader { get; init; }

    private FileEyes _files = null!;
    private FileHands _hands = null!;
    private PathRules _rules = null!;
    /// <summary>Where given-way versions and deleted things are kept. In the owner's own private folder, which is closed to the AI.</summary>
    public string Store { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcRemote", "undo");
    public IOpener? Opener { get; init; }
    public IClosedBox? Box { get; init; }
    /// <summary>Wakes DeepSeek for a hard question.</summary>
    public DeepKeeper? Deep { get; init; }
    /// <summary>Deeds that were shown to the owner and wait for his yes. Each can be done once.</summary>
    private readonly Dictionary<string, (Func<CancellationToken, Task<JsonObject>> Do, DateTimeOffset Until)> _deeds = [];

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _rules = PathRules.Load(paths);
        _hands = new FileHands(_rules, Store, time);
        foreach (var (what, left) in _hands.Mend()) logger.LogWarning("A change was cut off and was put back: {What}. Not put back: {Left}", what, left.Count == 0 ? "nothing" : string.Join(" ", left));
        if (Opener is { } o)
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    try { _hands.TidyUp(o.Recycle); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { logger.LogWarning(e, "Old kept files could not be tidied up."); }
                    await Task.Delay(TimeSpan.FromHours(24), stoppingToken);
                }
            }, stoppingToken);
        _files = new FileEyes(_rules, Reader is null ? null : ReadApartAsync, time);
        return Pipe.ServeAsync(paths.Pipe("hands"), MayConnect, AnswerAsync, logger, stoppingToken);
    }

    /// <summary>For the uninstaller: takes the closed box out of Windows, and never throws away a file of the owner that is still kept here.</summary>
    public static int Leave()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10)) ClosedBox.Forget();
        var ours = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcRemote");
        if (!Directory.Exists(ours)) return 0;
        // The copied engine is only a copy. The models themselves belong to Atomic Chat and are not touched.
        if (Directory.Exists(Path.Combine(ours, "think"))) Directory.Delete(Path.Combine(ours, "think"), recursive: true);
        var kept = Directory.Exists(Path.Combine(ours, "undo")) ? Directory.EnumerateFiles(Path.Combine(ours, "undo"), "*", SearchOption.AllDirectories).Count(f => Path.GetFileName(f) != "journal.json") : 0;
        if (kept == 0) { Directory.Delete(ours, recursive: true); return 0; }
        Console.WriteLine($"{(kept == 1 ? "1 file" : $"{kept} files")} that the AI deleted, replaced or took back for you {(kept == 1 ? "is" : "are")} still kept in {Path.Combine(ours, "undo")}. Look there if you miss something. Delete that folder when you do not need them.");
        return 0;
    }

    private async Task<JsonNode?> AnswerAsync(string verb, JsonObject body, CancellationToken stop)
    {
        if (verb == "here") return new JsonObject { ["session"] = Environment.UserName };
        if (verb.StartsWith("deep-", StringComparison.Ordinal)) return await (Deep ?? throw new PipeException("The part that wakes DeepSeek is not installed.")).AskAsync(verb, body, stop);
        try
        {
            switch (verb)
            {
                case "plan": return await PrepareAsync(ToolBook.Check(body["tool"]?.GetValue<string>(), body["args"] as JsonObject), stop);
                // Once begun it is carried through, also if the gateway goes away in the middle.
                case "carry-out": return await CarryOutAsync(body["plan"]?.GetValue<string>() ?? "");
                case "fate": return new JsonObject { ["fate"] = _hands.FateOf(body["plan"]?.GetValue<string>() ?? "") };
                case "undo":
                {
                    var (undone, left) = _hands.Undo(body["plan"]?.GetValue<string>() ?? "");
                    return new JsonObject { ["undone"] = undone, ["left"] = new JsonArray([.. left.Select(l => (JsonNode)l)]) };
                }
                case "piece": return Piece(body);
                case "exact":
                {
                    var (hits, whole) = _files.Exact(body["name"]?.GetValue<string>() ?? "", body["folder"]?.GetValue<string>(), stop);
                    return new JsonObject { ["whole"] = whole, ["hits"] = new JsonArray([.. hits.Select(h => (JsonNode)new JsonObject { ["path"] = h.Path, ["folder"] = h.Folder })]) };
                }
                case "numbered":
                {
                    var (hits, whole) = _files.Numbered(body["name"]?.GetValue<string>() ?? "", body["folder"]?.GetValue<string>(), stop);
                    return new JsonObject { ["whole"] = whole, ["hits"] = new JsonArray([.. hits.Select(h => (JsonNode)h)]) };
                }
                case "like":
                {
                    var (hits, whole) = _files.Like(body["name"]?.GetValue<string>() ?? "", stop);
                    return new JsonObject { ["whole"] = whole, ["hits"] = new JsonArray([.. hits.Select(h => (JsonNode)h)]) };
                }
                case "do": break;
                default: throw new RefusedException("The helper does not know that.");
            }
            var call = ToolBook.Check(body["tool"]?.GetValue<string>(), body["args"] as JsonObject);
            // What changes something needs a plan that the owner could see.
            if (call.Tool.Where != "hands" || call.Tool.Level > 0) throw new RefusedException("That is not done here.");
            var seen = await DoAsync(call, body["first"]?.GetValue<int>() ?? 1, Math.Clamp(body["room"]?.GetValue<int>() ?? 2400, 500, 40_000), stop);
            return new JsonObject { ["text"] = seen.Text, ["items"] = new JsonArray([.. seen.Items.Select(i => (JsonNode)i)]), ["brief"] = seen.Brief };
        }
        catch (RefusedException e) { throw new PipeException(e.Message); }
        catch (Exception e) when (e is UnauthorizedAccessException) { throw new PipeException("Windows does not let you do that."); }
        catch (IOException e) { throw new PipeException("Windows could not do it: " + e.Message); }
    }

    /// <summary>The same rules as for reading: what is closed to the AI, it cannot hand over either.</summary>
    private Seen Give(string file)
    {
        var p = _rules.Look(file);
        if (Directory.Exists(p)) throw new RefusedException("That is a folder. Only files are handed over here. He can take whole folders himself on the page Files.");
        using var f = _rules.Open(p);
        var size = f.Length < 1_000_000 ? $"{Math.Max(1, f.Length / 1000)} KB" : $"{(f.Length / 1e6).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)} MB";
        return new Seen($"Handed over: {Path.GetFileName(p)}, {size}. A button for it stands in the chat now. He taps it to save the file on his phone.", [p], size);
    }

    /// <summary>A piece of a file that was handed over. The rules are asked again for every piece.</summary>
    private JsonObject Piece(JsonObject body)
    {
        var p = _rules.Look(body["path"]?.GetValue<string>() ?? "");
        if (!File.Exists(p)) throw new RefusedException("That file is not there any more.");
        using var f = _rules.Open(p);
        var written = File.GetLastWriteTimeUtc(p).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (body["written"]?.GetValue<string>() is { } then && (then != written || body["size"]?.GetValue<long>() != f.Length)) throw new RefusedException("That file changed on the PC while it was being sent. Start it again.");
        var (from, count) = (body["from"]?.GetValue<long>() ?? 0, Math.Clamp(body["count"]?.GetValue<int>() ?? 0, 0, LiveFiles.Chunk));
        if (from < 0) throw new RefusedException("Something is wrong in that request.");
        var room = new byte[(int)Math.Min(count, Math.Max(0, f.Length - from))];
        f.Position = Math.Min(from, f.Length);
        f.ReadExactly(room);
        return new JsonObject { ["name"] = Path.GetFileName(p), ["size"] = f.Length, ["written"] = written, ["data"] = Convert.ToBase64String(room) };
    }

    private async Task<JsonObject> PrepareAsync(ToolCall call, CancellationToken stop)
    {
        if (call.Tool.Where != "hands" || call.Tool.Level is < 1 or > 2) throw new RefusedException("That is not done here.");
        switch (call.Tool.Name)
        {
            case "open_item":
            {
                var p = _rules.Look(call.Text("item")!);
                if (!Directory.Exists(p) && !File.Exists(p)) throw new RefusedException("That does not exist.");
                if (File.Exists(p) && !Openable.Contains(Path.GetExtension(p))) throw new RefusedException($"Files of the kind {Path.GetExtension(p)} are not opened, because opening some kinds runs a program.");
                return Later([$"Open {p} on the PC's screen"], _ =>
                {
                    if (_rules.WhyClosed(_rules.Resolve(p)) is { } why) throw new RefusedException(why);
                    OnWindows.Open(p);
                    return Told($"Done. {p} was opened on the PC's screen.");
                });
            }
            case "open_program":
            {
                var (name, path) = Programs.Pick(OnWindows.StartMenu(), call.Text("name")!);
                return Later([$"Open the program {name} on the PC's screen"], _ => { OnWindows.Open(path); return Told($"Done. {name} was opened on the PC's screen."); });
            }
            case "close_program":
            {
                var open = Programs.Closable(OnWindows.OpenPrograms(), call.Text("name")!);
                return Later([$"Close {open.Name} ({open.Windows} windows), as if its X was clicked. If it asks whether to save, it stays open"], async _ => (await OnWindows.CloseAsync(open.Id)) switch
                {
                    true => await Told($"Done. {open.Name} is closed."),
                    false => await Told($"{open.Name} did not close. It probably asks something on the PC's screen, for example whether to save. It was not forced."),
                });
            }
            case "click_control":
            {
                var c = call.Text("control")!;
                return Later([await OnScreen.ToClickAsync(c)], async _ => await Told(await OnScreen.ClickAsync(c)));
            }
            case "type_text":
            {
                var (c, text) = (call.Text("control")!, call.Text("text")!);
                return Later([await OnScreen.ToTypeAsync(c, text), text], async _ => await Told(await OnScreen.TypeAsync(c, text)));
            }
            case "press_key":
            {
                var (line, press) = await OnScreen.KeyAsync(call.Text("window")!, call.Text("key")!);
                return Later([line], async _ => await Told(await press()));
            }
            case "take_picture":
            {
                var (line, take) = await Task.Run(() => OnScreen.Picture(call.Text("window")), stop);
                return Later([line], async _ =>
                {
                    var o = await Told("The owner sees the picture on his phone now. You cannot see it, so do not say what is on it.");
                    o["picture"] = Convert.ToBase64String(await Task.Run(take, CancellationToken.None));
                    return o;
                });
            }
            case "run_script": return await PrepareScriptAsync(call, stop);
            default:
                var plan = _hands.Prepare(call);
                return new JsonObject { ["plan"] = plan.Id, ["lines"] = new JsonArray([.. plan.Lines.Select(l => (JsonNode)l)]) };
        }
    }

    public IScreen? Screen { get; init; }
    private IScreen OnScreen => Screen ?? throw new RefusedException("That only works on Windows.");
    private IOpener OnWindows => Opener ?? throw new RefusedException("That only works on Windows.");
    private static Task<JsonObject> Told(string text, string brief = "done", string? undo = null) => Task.FromResult(new JsonObject { ["text"] = text, ["brief"] = brief, ["undo"] = undo });

    private JsonObject Later(IReadOnlyList<string> lines, Func<CancellationToken, Task<JsonObject>> deed)
    {
        var id = "deed-" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));
        lock (_deeds)
        {
            foreach (var old in _deeds.Where(o => o.Value.Until < time.GetUtcNow()).Select(o => o.Key).ToList()) _deeds.Remove(old);
            _deeds[id] = (deed, time.GetUtcNow() + FileHands.PlanLife);
        }
        return new JsonObject { ["plan"] = id, ["lines"] = new JsonArray([.. lines.Select(l => (JsonNode)l)]) };
    }

    private static readonly HashSet<string> Openable = new(StringComparer.OrdinalIgnoreCase) { ".txt", ".md", ".csv", ".log", ".pdf", ".docx", ".xlsx", ".pptx", ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".mp3", ".mp4", ".m4a", ".wav", ".mov" };

    private async Task<JsonObject> CarryOutAsync(string id)
    {
        if (id.StartsWith("deed-", StringComparison.Ordinal))
        {
            (Func<CancellationToken, Task<JsonObject>> Do, DateTimeOffset Until) deed;
            lock (_deeds) if (!_deeds.Remove(id, out deed) || deed.Until < time.GetUtcNow()) throw new RefusedException("That plan is not known any more. Ask again.");
            return await deed.Do(CancellationToken.None);
        }
        var j = await Task.Run(() => _hands.CarryOut(id));
        return await Told($"Done:\n{string.Join('\n', j.Lines.Take(40).Select(l => l.Length > 300 ? l[..300] + "…" : l))}", undo: j.Id);
    }

    private const int MostFiles = 50;
    private static readonly TimeSpan ScriptLimit = TimeSpan.FromMinutes(3);
    // PowerShell's own parser reads the script as text. Nothing of it runs here.
    private const string Parser = """
        $mistakes = $null; $words = $null
        [void][Management.Automation.Language.Parser]::ParseInput([IO.File]::ReadAllText([IO.Path]::Combine([Environment]::CurrentDirectory, 'in\script.txt')), [ref]$words, [ref]$mistakes)
        $mistakes | Select-Object -First 5 | ForEach-Object { "Line $($_.Extent.StartLineNumber): $($_.Message)" }
        """;

    private async Task<JsonObject> PrepareScriptAsync(ToolCall call, CancellationToken stop)
    {
        if (Box is null) throw new RefusedException("Scripts only run on Windows.");
        var script = call.Text("script")!;
        var said = call.Args["files"] switch { null => [], JsonArray a => a.Select(i => i!.GetValue<string>()).ToList(), var one => new List<string> { one.GetValue<string>() } };
        if (said.Count > MostFiles) throw new RefusedException($"The most is {MostFiles} files at once.");
        var files = said.Select(_rules.Look).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var f in files) if (!File.Exists(f)) throw new RefusedException($"\"{PathRules.Cut(f)}\" is not a file.");
        if (files.Sum(f => new FileInfo(f).Length) > 200_000_000) throw new RefusedException("Those files are too large for a script.");
        if (files.GroupBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new RefusedException($"Two of the files are called {twice.Key}. Use one of them at a time.");
        // A mistake is told to the AI, which can mend it, before the owner is asked anything.
        var mistakes = await InBoxAsync(async folder => { await File.WriteAllTextAsync(Path.Combine(folder, "in", "script.txt"), script, new UTF8Encoding(true), stop); return await Box.RunAsync(folder, Parser, TimeSpan.FromMinutes(1), stop); });
        if (mistakes.Code != 0) throw new RefusedException($"The closed box does not work on this PC just now. {Tail(mistakes.Err, 300)}");
        if (mistakes.Out.Trim() is { Length: > 0 } wrong) throw new RefusedException($"The script has mistakes and was not run. {wrong}");
        return Later([$"Run a script in the closed box: {call.Text("about")}", "It has no network and cannot see or change your files." + (files.Count > 0 ? $" It gets copies of:\n{string.Join('\n', files)}" : ""), $"The script:\n{script}"], stopped => RunScriptAsync(script, files, stopped));
    }

    private static string Tail(string s, int most) => s.Length <= most ? s.Trim() : "…" + s[^most..].Trim();

    private async Task<Ran> InBoxAsync(Func<string, Task<Ran>> work)
    {
        var folder = Path.Combine(Path.GetDirectoryName(Store)!, "box", Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)));
        Directory.CreateDirectory(Path.Combine(folder, "in"));
        try { return await work(folder); }
        finally
        {
            // Only our own copies are in there.
            try { Directory.Delete(folder, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { logger.LogWarning(e, "A used box could not be removed."); }
        }
    }

    private async Task<JsonObject> RunScriptAsync(string script, List<string> files, CancellationToken stop)
    {
        var made = new List<(string Name, byte[] Content)>();
        var ran = await InBoxAsync(async folder =>
        {
            foreach (var f in files) { using var from = _rules.Open(f); using var to = File.Create(Path.Combine(folder, "in", Path.GetFileName(f))); await from.CopyToAsync(to, stop); }
            var r = await Box!.RunAsync(folder, script, ScriptLimit, stop);
            var results = new DirectoryInfo(Path.Combine(folder, "out"));
            if (results.Exists)
                foreach (var f in results.EnumerateFiles().Where(f => f.LinkTarget is null && f.Length < 50_000_000).OrderBy(f => f.Name, StringComparer.Ordinal).Take(MostFiles)) made.Add((f.Name, await File.ReadAllBytesAsync(f.FullName, stop)));
            return r;
        });
        var text = new StringBuilder(ran.Code switch { 0 => "The script ran.", null => "The script was stopped: it took too long, or wrote or used too much.", var c => $"The script ended with the error code {c}." });
        text.Append(ran.Out.Trim().Length > 0 ? $"\nIt wrote:\n{(ran.Out.Length > 6000 ? ran.Out[..6000] + "\n… (cut)" : ran.Out.Trim())}" : "\nIt wrote nothing.");
        if (ran.Err.Trim().Length > 0) text.Append($"\nIt complained:\n{Tail(ran.Err, 1200)}");
        string? undo = null;
        if (made.Count > 0)
        {
            var (kept, left) = _hands.Adopt(made);
            if (kept is not null) { undo = kept.Id; text.Append($"\nNew files:\n{string.Join('\n', kept.Done.Where(d => d.Op == "new").Select(d => d.To))}"); }
            if (left.Count > 0) text.Append($"\nNot kept: {string.Join(", ", left)}");
        }
        return await Told(text.ToString(), ran.Code == 0 ? made.Count > 0 ? $"{made.Count} new files" : "it ran" : "it did not go well", undo);
    }

    private async Task<Seen> DoAsync(ToolCall c, int first, int room, CancellationToken stop) => c.Tool.Name switch
    {
        "list_folder" => await Task.Run(() => _files.List(c.Text("folder")!, first, room), stop),
        "find_files" => await Task.Run(() => _files.Find(c.Text("words")!, c.Text("folder"), first, room, stop), stop),
        "find_text" => await _files.FindTextAsync(c.Text("words")!, c.Text("folder"), first, room, stop),
        "give_file" => Give(c.Text("file")!),
        "read_file" => await _files.ReadAsync(c.Text("file")!, c.Number("part") ?? 1, room, stop),
        "read_window" => await OnScreen.ReadAsync(c.Text("window")!, first, room, stop),
        _ when pc is null => throw new RefusedException("That only works on Windows."),
        "list_programs" => await pc.ProgramsAsync(c.Text("sort"), room, stop),
        "list_windows" => pc.Windows(room),
        "recent_errors" => await Task.Run(() => pc.Errors(c.Number("hours") ?? 24, room), stop),
        "list_services" => await Task.Run(() => pc.Services(c.Text("words"), room), stop),
        _ => throw new RefusedException("The helper cannot do that."),
    };

    /// <summary>PDF files come from strangers and are complicated. They are read by a process of their own, with little memory and little time, which ends in any case.</summary>
    private async Task<string> ReadApartAsync(string file, CancellationToken stop)
    {
        var info = new ProcessStartInfo(Reader!, [.. ReaderArguments, "read-document", file])
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
            Environment = { ["DOTNET_GCHeapHardLimit"] = "0x40000000" },
        };
        using var p = Process.Start(info) ?? throw new RefusedException("The reader for PDF files did not start.");
        ChildGuard.Tie(p);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            var text = p.StandardOutput.ReadToEndAsync(limit.Token);
            var noise = p.StandardError.ReadToEndAsync(limit.Token);
            await p.WaitForExitAsync(limit.Token);
            await noise;
            return p.ExitCode switch { 0 => await text, 3 => throw new RefusedException((await text).Trim()), _ => throw new RefusedException("This PDF could not be read. It is damaged or far too complicated.") };
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* It just ended. */ }
            stop.ThrowIfCancellationRequested();
            throw new RefusedException("Reading this PDF took too long, so it was stopped.");
        }
    }

    public IReadOnlyList<string> ReaderArguments { get; init; } = [];

    /// <summary>The other side of <see cref="ReadApartAsync"/>. It checks the path itself.</summary>
    public static int ReadDocument(AppPaths paths, string file)
    {
        using var output = Console.OpenStandardOutput();
        void Say(string text) => output.Write(Encoding.UTF8.GetBytes(text));
        try
        {
            var rules = PathRules.Load(paths);
            using var s = rules.Open(rules.Look(file));
            Say(Documents.Read(s, Path.GetFileName(file)));
            return 0;
        }
        catch (RefusedException e) { Say(e.Message); return 3; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("The file could not be opened."); return 3; }
    }
}

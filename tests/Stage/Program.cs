using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using PcRemote.Core;
using PcRemote.Gateway;

if (args.FirstOrDefault() == "prompts")
{
    Console.WriteLine(JsonSerializer.Serialize(new Dictionary<string, object> { ["router"] = AgentPrompts.Router, ["talk"] = Talker.Fixed, ["box"] = ToolBook.Boxes.Keys.ToDictionary(b => b, b => AgentPrompts.Box(b)), ["shape"] = ToolBook.Boxes.Keys.ToDictionary(b => b, b => ToolBook.Shape(ToolBook.All.Where(t => t.In(b)), "answer")) }));
    return 0;
}
if (args.FirstOrDefault() == "-m") return await FakeLlama.RunAsync(args);
if (args.FirstOrDefault() == "--ears") return FakeEars.Run(args[1]);
if (args.FirstOrDefault() == "--pack") return await FakeMaya.RunAsync(args);
if (args.FirstOrDefault()?.StartsWith("--query-gpu=index,uuid", StringComparison.Ordinal) == true) return FakeMaya.Card();

// The real gateway on a stage: a throwaway folder, a pretend machine and a clock that can be moved. Never part of the product.
var root = args[0];
var paths = AppPaths.Under(root);
Directory.CreateDirectory(paths.Data);
Directory.CreateDirectory(paths.Inbox);
Directory.CreateDirectory(paths.BrainLog);
if (args[1] == "part")
{
    // One part as a process of its own, as on the PC. The long run ends them one by one, without a warning.
    if (args[2] == "gateway") { await GatewayHost.Build(GatewayConfig.Load(paths.Config), paths, new StageClock(root), new StageMachine(root), b => b.Services.AddSingleton<IPostman>(new StagePostman(root))).RunAsync(); return 0; }
    var h = Host.CreateApplicationBuilder();
    h.Logging.SetMinimumLevel(LogLevel.Warning);
    h.Services.AddSingleton<TimeProvider>(new StageClock(root)).AddSingleton<IHostedService>(p => args[2] switch { "brain" => Brain(p), "hands" => Hands(p), _ => Admin(p) });
    await h.Build().RunAsync();
    return 0;
}
if (args[1] != "run")
    return args[1] switch
    {
        "watch" => Watching.Run(args[2], args[3], int.Parse(args[4], CultureInfo.InvariantCulture)),
        "allow-admin" => AtThePc.AllowAdmin(paths), "deny-admin" => AtThePc.DenyAdmin(paths), "new-code" => AtThePc.NewCode(paths), "forget-phone" => AtThePc.ForgetPhone(paths), "open-door" => AtThePc.OpenDoor(paths),
        "new-log" => AtThePc.NewLog(paths), "check" => AtThePc.Check(paths), "read-document" => HandsService.ReadDocument(paths, args[2]), "try-brain" => await TryBrain.RunAsync(paths, args[2]), _ => AtThePc.Help(),
    };
var clock = new StageClock(root);
var app = GatewayHost.Build(GatewayConfig.Load(paths.Config), paths, clock, new StageMachine(root), b =>
    b.Services.AddSingleton<IPostman>(new StagePostman(root)).AddSingleton<IHostedService>(Brain).AddSingleton<IHostedService>(Admin).AddSingleton<IHostedService>(Hands));
await app.RunAsync();
return 0;

IHostedService Brain(IServiceProvider p) => new BrainService(paths, new StageMachine(root), new StageClock(root), p.GetRequiredService<ILogger<BrainService>>());
IHostedService Admin(IServiceProvider p) => new AdminService(paths, new StageClock(root), p.GetRequiredService<ILogger<AdminService>>(), new StageAdmin(root)) { Live = new FakeLauncher(paths, root, p.GetRequiredService<ILogger<AdminService>>()), Alert = text => File.AppendAllTextAsync(Path.Combine(root, "alerts.txt"), text + "\n") };
IHostedService Hands(IServiceProvider p) => new HandsService(paths, new StageClock(root), p.GetRequiredService<ILogger<HandsService>>(), new StagePcEyes(root)) { Store = Path.Combine(root, "undo"), Opener = new StageOpener(root), Box = new StageBox(), Screen = new StageScreen(root), Deep = Deep(p), Reader = Environment.ProcessPath, ReaderArguments = Environment.ProcessPath!.Contains("dotnet") ? [typeof(StageClock).Assembly.Location, root] : [root] };

// With the real engine code of Atomic Chat, where a test asks for it. think.json: { "program": "node", "arguments": [] }
DeepKeeper? Deep(IServiceProvider p)
{
    var file = Path.Combine(root, "think.json");
    if (!File.Exists(file)) return null;
    var how = JsonDocument.Parse(File.ReadAllText(file)).RootElement;
    return new DeepKeeper(paths, how.GetProperty("program").GetString()!, [.. how.GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!)], new StageClock(root), p.GetRequiredService<ILogger<DeepKeeper>>());
}

/// <summary>Follows one file without a pause: with our helper's own code, or by plainly opening it again and again.</summary>
internal static class Watching
{
    public static int Run(string how, string file, int seconds)
    {
        int whole = 0, problems = 0;
        var watch = new HeartbeatWatch(file);
        var until = Environment.TickCount64 + seconds * 1000L;
        while (Environment.TickCount64 < until)
        {
            if (how == "helper") { if (watch.Look(DateTimeOffset.UtcNow).Note == "working") whole++; else problems++; continue; }
            try { File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete).Dispose(); whole++; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problems++; }
        }
        Console.WriteLine($$"""{"whole":{{whole}},"problems":{{problems}}}""");
        return 0;
    }
}

internal sealed class StageClock(string root) : TimeProvider
{
    private double _ahead;
    public override DateTimeOffset GetUtcNow()
    {
        // The test writes this file at the same time. While it is empty for a moment, the clock stays as it was.
        var file = Path.Combine(root, "minutes-ahead");
        try { if (File.Exists(file) && double.TryParse(File.ReadAllText(file), NumberStyles.Float, CultureInfo.InvariantCulture, out var m)) _ahead = m; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Not there, or just being written. */ }
        return base.GetUtcNow().AddMinutes(_ahead);
    }
}

internal sealed class StageMachine(string root) : IMachine
{
    private JsonElement Read()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "machine.json")));
        return doc.RootElement.Clone();
    }
    public Task<double?> CpuAsync(CancellationToken cancel) => Task.FromResult<double?>(Read().GetProperty("cpu").GetDouble());
    public (long Total, long Free)? Memory() => (Read().GetProperty("memoryTotal").GetInt64(), Read().GetProperty("memoryFree").GetInt64());
    public Task<(GpuStatus? Gpu, string? Problem)> GpuAsync(CancellationToken cancel)
    {
        var line = Read().GetProperty("gpu").GetString();
        return Task.FromResult<(GpuStatus?, string?)>(line is null ? (null, "The graphics card did not answer.") : (Machine.ParseGpu(line), null));
    }
}

/// <summary>Writes down what would have been opened.</summary>
internal sealed class StageOpener(string root) : IOpener
{
    public void Open(string path) => File.AppendAllText(Path.Combine(root, "opened.txt"), path + "\n");
    public void Recycle(string path) => File.Delete(path);
    public IReadOnlyList<(string Name, string Path)> StartMenu() => [("Google Chrome", "chrome.lnk"), ("Windows PowerShell", "ps.lnk"), ("Word", "word.lnk"), ("WordPad", "wordpad.lnk"), ("Notes A", "a.lnk"), ("Notes B", "b.lnk")];
    public IReadOnlyList<OpenProgram> OpenPrograms() => [new(1, "chrome", "Inbox - Zoho Mail - Google Chrome", 2), new(2, "WINWORD", "offer.docx - Word", 1), new(3, "WindowsTerminal", "node worker.mjs", 1)];
    public Task<bool> CloseAsync(int id) { File.AppendAllText(Path.Combine(root, "opened.txt"), $"close {id}\n"); return Task.FromResult(id != 2); }
}

/// <summary>Writes down what would have been done with administrator rights.</summary>
internal sealed class StageAdmin(string root) : IAdminRunner
{
    public Task<Ran> PowerShellAsync(string script, string[] arguments, TimeSpan limit)
    {
        if (script == AdminRules.Reader) return Task.FromResult(new Ran(0, """{"mistakes":[],"commands":[{"name":"Get-Date","text":"Get-Date"}],"calls":[],"strings":[],"using":0}""", ""));
        File.AppendAllText(Path.Combine(root, "admin.txt"), $"{script.ReplaceLineEndings(" ").Trim()} [{string.Join(' ', arguments)}]\n");
        return Task.FromResult(new Ran(0, "Running", ""));
    }
    public string? Service(string name) => name == "Spooler" ? "running" : null;
}

/// <summary>A pretend window with a field and two buttons.</summary>
internal sealed class StageScreen(string root) : IScreen
{
    private void Note(string line) => File.AppendAllText(Path.Combine(root, "screen.txt"), line + "\n");
    public Task<Seen> ReadAsync(string window, int first, int room, CancellationToken stop) => window.Contains("bank", StringComparison.OrdinalIgnoreCase) ? throw new RefusedException("That window is closed to the AI, because \"bank\" looks like money, a sign-in or something secret.")
        : Task.FromResult(new Seen($"Window \"{window}\" (WINWORD):\n   Save changes?\n{first}. field \"Name\"\n{first + 1}. button \"Save\"\n{first + 2}. button \"Cancel\"", ["control:a:0", "control:a:1", "control:a:2"], "3 controls"));
    private static Task<string> Line(string control, string what) => control.StartsWith("control:", StringComparison.Ordinal) ? Task.FromResult($"{what} the button \"{control}\" in the window \"offer - Word\" (WINWORD)") : throw new RefusedException("That is not a control of a window. Use read_window first, then one of its numbers.");
    public Task<string> ToClickAsync(string control) => Line(control, "Click");
    public Task<string> ToTypeAsync(string control, string text) => Line(control, "Put this text into");
    public Task<string> ClickAsync(string control) { Note("click " + control); return Task.FromResult("Clicked. Read the window again to see what happened."); }
    public Task<string> TypeAsync(string control, string text) { Note($"type {control} {text}"); return Task.FromResult("Typed."); }
    public Task<(string Line, Func<Task<string>> Do)> KeyAsync(string window, string key) => Task.FromResult<(string, Func<Task<string>>)>(($"Press {key} in the window \"{window}\"", () => { Note("key " + key); return Task.FromResult("Pressed."); }));
    public (string Line, Func<byte[]> Take) Picture(string? window) => ("Take a picture of the whole screen and show it to you", () => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
}

/// <summary>Understands a few made-up scripts.</summary>
internal sealed class StageBox : IClosedBox
{
    public async Task<Ran> RunAsync(string folder, string script, TimeSpan limit, CancellationToken stop)
    {
        Directory.CreateDirectory(Path.Combine(folder, "out"));
        if (script.Contains("ParseInput", StringComparison.Ordinal)) return new Ran(0, (await File.ReadAllTextAsync(Path.Combine(folder, "in", "script.txt"), stop)).Contains("MISTAKE", StringComparison.Ordinal) ? "Line 1: Missing closing brace." : "", "");
        if (script.Contains("FAIL", StringComparison.Ordinal)) return new Ran(1, "", "It went wrong.");
        await File.WriteAllTextAsync(Path.Combine(folder, "out", "result.csv"), "a,b\n1,2\n", stop);
        await File.WriteAllTextAsync(Path.Combine(folder, "out", "evil.exe"), "x", stop);
        return new Ran(0, $"Files: {string.Join(", ", Directory.GetFiles(Path.Combine(folder, "in")).Select(Path.GetFileName).Order())}", "");
    }
}

/// <summary>A pretend PC with a few programs and windows.</summary>
internal sealed class StagePcEyes(string root) : IPcEyes
{
    private Seen Of(string what, string otherwise)
    {
        var file = Path.Combine(root, what + ".txt");
        return new Seen(File.Exists(file) ? File.ReadAllText(file) : otherwise, [], "read");
    }
    public Task<Seen> ProgramsAsync(string? sort, int room, CancellationToken stop) => Task.FromResult(Of("programs", "212 programs run. The biggest first, by memory.\n- chrome (31 times): 4210 MB, 6.2% processor\n- node (3 times): 1890 MB, 11.0% processor\n- Code (12 times): 1500 MB, 0.8% processor"));
    public Seen Windows(int room) => Of("windows", "3 windows are open, the front one first.\n- Inbox - Zoho Mail - Google Chrome (chrome)\n- offer-binaan-jaya.docx - Word (WINWORD, minimized)\n- Task Manager (Taskmgr)");
    public Seen Errors(int hours, int room) => Of("errors", $"2 errors in the last {hours} hours, newest first. Many errors in this log are harmless.\n- 22 Dec 03:14: disk (7): The device has a bad block.\n- 21 Dec 22:01: Service Control Manager (7000): The Zoho sync service failed to start.");
    public Seen Services(string? words, int room) => Of("services", "1 services:\n- PostgreSQL 16 (postgresql-x64-16): Running, starts Automatic");
}

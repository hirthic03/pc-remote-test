using System.Diagnostics;
using System.Text.Json;
using PcRemote.Core;
using PcRemote.Eyes;

// A very small helper that runs in the owner's own session.
// It reads the Night worker's heartbeat file and asks Tailscale which devices exist,
// then writes a short copy of both where the gateway can see it.
// It never writes to the Night folders, never costs the worker a write (see HeartbeatWatch), never starts or stops anything there, and takes no orders from the network.
// It keeps normal priority on purpose: a read that has begun must end at once, even while the processor is full.

var heartbeat = Value("--heartbeat");
var inbox = Value("--inbox");
var tailscale = Value("--tailscale");
var once = args.Contains("--once");
if (heartbeat is null || inbox is null) return 2;

using var single = new Mutex(initiallyOwned: true, "Local\\PcRemote.Eyes", out var first);
if (!first && !once) return 0;

var paths = new AppPaths("", "", inbox);
Process? working = null;
var gate = new Lock();
if (Value("--hands") is { } hands && !once)
{
    new Thread(() => KeepHands(hands)) { IsBackground = true }.Start();
    Tray.Start(() => File.Exists(paths.HandsStopped), stop =>
    {
        try { if (stop) File.WriteAllText(paths.HandsStopped, ""); else File.Delete(paths.HandsStopped); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The icon goes on saying what is true. The hands are ended all the same. */ }
        // A change that is cut off here is put back by the hands when they start again.
        if (stop) lock (gate) try { working?.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* It has ended already. */ }
    }, paths.LiveSign);
}
var nextNetwork = DateTimeOffset.MinValue;
var watch = new HeartbeatWatch(heartbeat);
while (true)
{
    var now = DateTimeOffset.UtcNow;
    Drop(paths.NightInbox, JsonSerializer.SerializeToUtf8Bytes(watch.Look(now), CoreJson.Default.NightStatus));
    if (now >= nextNetwork)
    {
        nextNetwork = now.AddMinutes(1);
        if (ReadTailnet(now) is { } note) Drop(paths.TailnetInbox, JsonSerializer.SerializeToUtf8Bytes(note, CoreJson.Default.TailnetNote));
    }
    if (once) return 0;
    // Every ten seconds, or sooner when the worker or its owner wrote something.
    for (var i = 0; i < 5; i++) { Thread.Sleep(TimeSpan.FromSeconds(2)); if (watch.News()) break; }
}

// The part that does the AI's work in this session runs as a process of its own, without a window. If it ends, it is started again, slower each time.
void KeepHands(string exe)
{
    for (var wait = 5; ; wait = Math.Min(wait * 2, 300))
    {
        while (File.Exists(paths.HandsStopped)) { wait = 5; Thread.Sleep(500); }
        var began = Environment.TickCount64;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, ["hands", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)]) { UseShellExecute = false, CreateNoWindow = true });
            lock (gate) working = p;
            // It may have been stopped in this very moment.
            if (File.Exists(paths.HandsStopped)) p?.Kill(entireProcessTree: true);
            p?.WaitForExit();
            lock (gate) working = null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* Tried again below. */ }
        if (File.Exists(paths.HandsStopped)) continue;
        if (Environment.TickCount64 - began > 600_000) wait = 5;
        Thread.Sleep(TimeSpan.FromSeconds(wait));
    }
}

TailnetNote? ReadTailnet(DateTimeOffset now)
{
    if (tailscale is null || !File.Exists(tailscale)) return null;
    try
    {
        using var process = Process.Start(new ProcessStartInfo(tailscale, ["status", "--json"])
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        })!;
        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(10_000))
        {
            process.Kill();
            return null;
        }
        return process.ExitCode == 0 ? TailnetNote.Parse(output.GetAwaiter().GetResult(), now) : null;
    }
    catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
}

static void Drop(string path, byte[] content)
{
    // Not forced to the disk: it is a passing note, and the disk is busy enough.
    try { AtomicFile.Write(path, content, durable: false); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The next round tries again. */ }
}

string? Value(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

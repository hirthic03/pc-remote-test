using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>
/// Wakes the owner's DeepSeek when a hard question comes, and lets go of the graphics card afterwards. It runs in his own session, because his models lie in his own folder.
/// The small program "think.mjs" does it with the open engine code of Atomic Chat. The app itself need not be open, and is never steered.
/// DeepSeek stays awake only as long as the gateway says so. If nobody says so any more, or the Night worker needs the card, it is put to sleep here.
/// </summary>
public sealed class DeepKeeper(AppPaths paths, string program, IReadOnlyList<string> arguments, TimeProvider time, ILogger logger) : IDisposable
{
    private static readonly TimeSpan LookLasts = TimeSpan.FromMinutes(1), Unused = TimeSpan.FromMinutes(10);
    internal TimeSpan Beat { get; init; } = TimeSpan.FromSeconds(3);
    internal TimeSpan SleepLimit { get; init; } = TimeSpan.FromSeconds(20);
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Lock _gate = new();
    private Process? _p;
    private JsonObject _state = Asleep();
    private JsonObject? _look;
    private TaskCompletionSource<JsonObject>? _looking;
    private DateTimeOffset _lookedAt, _until, _asked;
    private string _errors = "";
    /// <summary>The number of the newest order. A state that does not know it yet is older than the order.</summary>
    private int _order;
    /// <summary>Why it was sent to sleep, if not for want of work.</summary>
    private string? _whyAsleep;
    private Task _watch = Task.CompletedTask;
    private readonly CancellationTokenSource _end = new();

    private static JsonObject Asleep(string? why = null) => new() { ["state"] = "asleep", ["why"] = why };
    private string Now { get { lock (_gate) return _state["state"]!.GetValue<string>(); } }

    /// <summary>For the installer's package: the program and its Node lie beside this one. Null when they are not there.</summary>
    public static DeepKeeper? Beside(AppPaths paths, TimeProvider time, ILogger logger)
    {
        var (node, script) = (Path.Combine(AppContext.BaseDirectory, "think", "node.exe"), Path.Combine(AppContext.BaseDirectory, "think", "think.mjs"));
        var own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcRemote", "think");
        return File.Exists(node) && File.Exists(script) ? new DeepKeeper(paths, node, [script, "--own", own], time, logger) : null;
    }

    public async Task<JsonObject> AskAsync(string verb, JsonObject body, CancellationToken stop)
    {
        var want = body["want"]?.GetValue<string>() ?? "DeepSeek";
        lock (_gate)
        {
            _asked = time.GetUtcNow();
            if (body["keep"]?.GetValue<int>() is { } keep and > 0) _until = _asked + TimeSpan.FromSeconds(Math.Min(keep, 3600));
        }
        switch (verb)
        {
            case "deep-look": return await LookAsync(want, stop);
            case "deep-state": return Copy();
            case "deep-wake":
                if (NightGuard.Why(paths, time.GetUtcNow()) is { } taken) throw new PipeException(taken);
                await _one.WaitAsync(stop);
                try
                {
                    if (Now is "waking" or "awake") return Copy();
                    Begin();
                    int n;
                    lock (_gate) { n = ++_order; _whyAsleep = null; _state = new JsonObject { ["state"] = "waking" }; }
                    Tell(new JsonObject { ["do"] = "wake", ["want"] = want, ["n"] = n });
                    return Copy();
                }
                finally { _one.Release(); }
            case "deep-sleep": await SleepAsync(null); return Copy();
            default: throw new PipeException("The helper does not know that.");
        }
    }

    private JsonObject Copy() { lock (_gate) return (JsonObject)_state.DeepClone(); }

    private async Task<JsonObject> LookAsync(string want, CancellationToken stop)
    {
        Task<JsonObject> found;
        await _one.WaitAsync(stop);
        try
        {
            lock (_gate) if (_look is not null && time.GetUtcNow() - _lookedAt < LookLasts || Now is "waking" or "awake") return Seen();
            Begin();
            lock (_gate) { _looking = new(TaskCreationOptions.RunContinuationsAsynchronously); found = _looking.Task; }
            Tell(new JsonObject { ["do"] = "look", ["want"] = want });
            lock (_gate) _look = null;
            try { await found.WaitAsync(TimeSpan.FromSeconds(30), stop); }
            catch (TimeoutException) { throw new PipeException("Looking for DeepSeek on the PC took too long."); }
            return Seen();
        }
        finally { _one.Release(); }
    }
    private JsonObject Seen() { lock (_gate) { var s = (JsonObject)_state.DeepClone(); s["look"] = _look?.DeepClone(); return s; } }

    private void Begin()
    {
        if (_p is { HasExited: false }) return;
        _p?.Dispose();
        lock (_gate) (_state, _errors) = (Asleep(), "");
        var info = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        // The program needs nothing that others put there for Node.
        foreach (var k in new[] { "NODE_OPTIONS", "NODE_PATH", "NODE_EXTRA_CA_CERTS" }) info.Environment.Remove(k);
        try { _p = Process.Start(info)!; ChildGuard.Tie(_p); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { throw new PipeException("The program that wakes DeepSeek could not be started: " + e.Message, e); }
        var mine = _p;
        mine.OutputDataReceived += (_, e) => { if (e.Data is { Length: > 0 } line) Heard(mine, line); };
        mine.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 } line) lock (_gate) _errors = (_errors + "\n" + line) is { Length: > 2000 } l ? l[^2000..] : _errors + "\n" + line; };
        mine.BeginOutputReadLine();
        mine.BeginErrorReadLine();
        _ = mine.WaitForExitAsync().ContinueWith(_ =>
        {
            lock (_gate)
            {
                if (mine != _p) return;
                if (Now is "waking" or "awake") { logger.LogError("The program that wakes DeepSeek ended by itself: {Errors}", _errors); _state = new JsonObject { ["state"] = "failed", ["code"] = "ended", ["why"] = "The program that wakes DeepSeek ended by itself." }; }
                _looking?.TrySetResult(new JsonObject());
                _look ??= new JsonObject { ["code"] = "ended", ["why"] = "The program that looks for DeepSeek ended by itself." };
            }
        }, TaskScheduler.Default);
        if (_watch.IsCompleted) _watch = Task.Run(WatchAsync);
    }

    private void Heard(Process from, string line)
    {
        JsonObject? said;
        try { said = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { return; }
        lock (_gate)
        {
            if (from != _p || said is null) return;
            if (said["look"] is JsonObject look) { (_look, _lookedAt) = ((JsonObject)look.DeepClone(), time.GetUtcNow()); _looking?.TrySetResult(look); return; }
            if (said["state"] is null || said["n"]?.GetValue<int>() is { } n && n < _order) return;
            if (said["state"]!.GetValue<string>() == "asleep" && _whyAsleep is not null) said["why"] = _whyAsleep;
            _state = said;
        }
    }

    private void Tell(JsonObject order)
    {
        try { _p!.StandardInput.WriteLine(order.ToJsonString()); _p.StandardInput.Flush(); }
        catch (Exception e) when (e is IOException or InvalidOperationException) { throw new PipeException("The program that wakes DeepSeek ended by itself.", e); }
    }

    private async Task SleepAsync(string? why)
    {
        await _one.WaitAsync();
        try
        {
            if (_p is not { HasExited: false } p || Now is "asleep" or "failed") return;
            try
            {
                int n;
                lock (_gate) { n = ++_order; _whyAsleep = why; }
                Tell(new JsonObject { ["do"] = "sleep", ["n"] = n });
                var until = Environment.TickCount64 + (long)SleepLimit.TotalMilliseconds;
                while (Now is "waking" or "awake" && Environment.TickCount64 < until) await Task.Delay(50);
            }
            catch (PipeException) { /* It has ended. Below it is made sure. */ }
            // The card must be free now, so a program that does not listen is ended.
            if (Now is not "asleep") { logger.LogWarning("DeepSeek did not go to sleep, so its program was ended."); try { p.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* Ended already. */ } }
            lock (_gate) _state = Asleep(why);
        }
        finally { _one.Release(); }
    }

    private async Task WatchAsync()
    {
        while (!_end.IsCancellationRequested)
        {
            try { await Task.Delay(Beat, _end.Token); } catch (OperationCanceledException) { return; }
            var now = time.GetUtcNow();
            if (Now is "waking" or "awake")
            {
                if (NightGuard.Why(paths, now) is { } why) await SleepAsync(why);
                else if (now > _until) await SleepAsync(null);
            }
            else if (_p is { HasExited: false } && now - _asked > Unused)
            {
                await _one.WaitAsync();
                try { if (now - _asked > Unused && Now is not ("waking" or "awake")) { try { _p.StandardInput.Close(); if (!_p.WaitForExit(5000)) _p.Kill(entireProcessTree: true); } catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { /* It has ended. */ } } }
                finally { _one.Release(); }
            }
        }
    }

    public void Dispose()
    {
        _end.Cancel();
        try { if (_p is { HasExited: false }) { _p.StandardInput.Close(); if (!_p.WaitForExit(4000)) _p.Kill(entireProcessTree: true); } }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { /* It has ended. */ }
        _p?.Dispose();
        _end.Dispose();
        _one.Dispose();
    }
}

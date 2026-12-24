using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace PcRemote.Gateway;

public sealed record ModelSettings
{
    [JsonPropertyName("name")] public required string Name { get; init; }
    [JsonPropertyName("exe")] public required string Exe { get; init; }
    [JsonPropertyName("model")] public required string Model { get; init; }
    [JsonPropertyName("context")] public int Context { get; set; } = 16384;
    [JsonPropertyName("threads")] public int Threads { get; set; } = 4;
    /// <summary>True: use the graphics card. The program for the small brain is built without any support for it.</summary>
    [JsonPropertyName("card")] public bool Card { get; set; }
    [JsonPropertyName("needMiB")] public int NeedMiB { get; set; }
    [JsonPropertyName("extra")] public string[] Extra { get; set; } = [];
}

public sealed record BrainSettings
{
    [JsonPropertyName("small")] public ModelSettings? Small { get; init; }
    [JsonPropertyName("main")] public ModelSettings? Main { get; init; }
    [JsonPropertyName("ears")] public EarsSettings? Ears { get; init; }
}

public enum BrainState { Off, Starting, Ready, Broken }

/// <summary>One llama-server of our own: started when it is needed, watched, ended when it is not. It listens on this PC only and wants a key.</summary>
public sealed class ModelServer(ModelSettings settings, string folder, TimeProvider time, ILogger logger) : IDisposable
{
    public static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(4);
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
    private readonly Lock _gate = new();
    private readonly Queue<string> _said = new();
    private Process? _process;
    private int _run;
    private int _faults;
    private DateTimeOffset _faultAt;

    public string Name => settings.Name;
    public int Context => settings.Context;
    public BrainState State { get; private set; }
    public string? Problem { get; private set; }
    public int Port { get; private set; }
    public string Key { get; private set; } = "";
    public DateTimeOffset LastNeeded { get; private set; }

    /// <summary>Makes sure it is starting or running. Returns at once.</summary>
    public void Need()
    {
        lock (_gate)
        {
            LastNeeded = time.GetUtcNow();
            // Seen here at once, so that the next question does not run into a server that has just died.
            if (_process is { HasExited: true }) { End(); Fault("It ended by itself. " + LastWords()); }
            if (State is BrainState.Starting or BrainState.Ready) return;
            // After three faults in a row it rests for five minutes, so that a broken file cannot keep the PC busy.
            if (_faults >= 3 && time.GetUtcNow() - _faultAt < TimeSpan.FromMinutes(5)) return;
            Start();
        }
    }

    public void Stop(string? why = null)
    {
        lock (_gate)
        {
            _run++;
            End();
            State = BrainState.Off;
            Problem = why;
        }
    }

    private void Start()
    {
        var run = ++_run;
        if (!File.Exists(settings.Exe) || !File.Exists(settings.Model)) { Fault("Its program or model file is missing."); return; }
        Port = FreePort();
        Key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var info = new ProcessStartInfo(settings.Exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(settings.Exe)!,
        };
        string[] arguments = ["-m", settings.Model, "--host", "127.0.0.1", "--port", $"{Port}", "-c", $"{settings.Context}", "-np", "1", "-t", $"{settings.Threads}", "-tb", $"{settings.Threads}",
            "--threads-http", "2", "--no-slots", "--offline", "--cache-ram", "2048", "--ctx-checkpoints", "16", .. settings.Card ? (string[])[] : ["-ngl", "0"], .. settings.Extra];
        foreach (var a in arguments) info.ArgumentList.Add(a);
        // In the environment, not on the command line, where every program on the PC could read it.
        info.Environment["LLAMA_API_KEY"] = Key;
        try
        {
            var p = new Process { StartInfo = info, EnableRaisingEvents = true };
            lock (_said) _said.Clear();
            p.OutputDataReceived += (_, e) => Hear(e.Data);
            p.ErrorDataReceived += (_, e) => Hear(e.Data);
            p.Start();
            ChildGuard.Tie(p);
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException) { /* It then runs at normal priority. */ }
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _process = p;
            State = BrainState.Starting;
            Problem = null;
            _ = WatchAsync(run, p, Port);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Fault("It could not be started: " + e.Message); }
    }

    private async Task WatchAsync(int run, Process p, int port)
    {
        var until = DateTime.UtcNow + StartLimit;
        // Once it is ready it is asked again every ten seconds. It answers this at once even while it is thinking, so one that stays silent hangs.
        int rounds = 0, silent = 0;
        while (true)
        {
            var ready = State == BrainState.Ready;
            await Task.Delay(ready ? 2000 : 250);
            var ended = p.HasExited;
            var look = !ended && (!ready || ++rounds % 5 == 0);
            var healthy = look && await HealthyAsync(port);
            if (look && ready) silent = healthy ? 0 : silent + 1;
            lock (_gate)
            {
                if (run != _run) return;
                if (ended) { End(); Fault("It ended by itself. " + LastWords()); return; }
                if (silent >= 4) { End(); Fault("It did not answer any more, so it was ended."); return; }
                if (healthy && State == BrainState.Starting) { State = BrainState.Ready; _faults = 0; }
                else if (State == BrainState.Starting && DateTime.UtcNow > until) { End(); Fault("It did not get ready in time."); return; }
            }
        }
    }

    private static async Task<bool> HealthyAsync(int port)
    {
        try { return (await Http.GetAsync($"http://127.0.0.1:{port}/health")).IsSuccessStatusCode; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }

    private void Fault(string why)
    {
        _run++;
        _faults++;
        _faultAt = time.GetUtcNow();
        State = BrainState.Broken;
        Problem = why;
        logger.LogError("The model server {Name} has a problem: {Why}", settings.Name, why);
        try { lock (_said) File.WriteAllLines(Path.Combine(folder, (settings.Card ? "main" : "small") + "-last-fault.log"), _said); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The event log has the short version. */ }
    }

    private void End()
    {
        if (_process is not { } p) return;
        _process = null;
        try { if (!p.HasExited) { p.Kill(entireProcessTree: true); p.WaitForExit(5000); } }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* It is gone already. */ }
        p.Dispose();
    }

    private void Hear(string? line)
    {
        if (line is null) return;
        lock (_said)
        {
            _said.Enqueue(line.Length <= 400 ? line : line[..400]);
            while (_said.Count > 300) _said.Dequeue();
        }
    }

    private string LastWords()
    {
        lock (_said) return _said.LastOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase) || l.Contains("failed", StringComparison.OrdinalIgnoreCase)) ?? _said.LastOrDefault() ?? "";
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public void Dispose() => Stop();
}

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using PcRemote.Core;

namespace PcRemote.Gateway;

public sealed record GpuStatus(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("tempC")] double? TempC,
    [property: JsonPropertyName("busyPercent")] double? BusyPercent,
    [property: JsonPropertyName("usedMiB")] double? UsedMiB,
    [property: JsonPropertyName("totalMiB")] double? TotalMiB,
    [property: JsonPropertyName("watts")] double? Watts);

public sealed record DiskStatus(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("freeBytes")] long FreeBytes,
    [property: JsonPropertyName("totalBytes")] long TotalBytes);

public sealed record PcStatus
{
    [JsonPropertyName("at")] public required DateTimeOffset At { get; init; }
    [JsonPropertyName("upSeconds")] public required long UpSeconds { get; init; }
    [JsonPropertyName("cpuPercent")] public double? CpuPercent { get; init; }
    [JsonPropertyName("memoryTotalBytes")] public long? MemoryTotalBytes { get; init; }
    [JsonPropertyName("memoryFreeBytes")] public long? MemoryFreeBytes { get; init; }
    [JsonPropertyName("disks")] public required IReadOnlyList<DiskStatus> Disks { get; init; }
    [JsonPropertyName("gpu")] public GpuStatus? Gpu { get; init; }
    [JsonPropertyName("gpuProblem")] public string? GpuProblem { get; init; }
    [JsonPropertyName("night")] public NightStatus? Night { get; init; }
    [JsonPropertyName("nightProblem")] public string? NightProblem { get; init; }
    [JsonPropertyName("notices")] public IReadOnlyList<string> Notices { get; init; } = [];
}

public interface IMachine
{
    Task<double?> CpuAsync(CancellationToken cancel);
    (long Total, long Free)? Memory();
    Task<(GpuStatus? Gpu, string? Problem)> GpuAsync(CancellationToken cancel);
}

/// <summary>Collects the status page. It only measures while a signed-in phone is looking, at most once every four seconds.</summary>
public sealed class Telemetry(IMachine machine, AppPaths paths, TimeProvider time) : IDisposable
{
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(4);
    private readonly SemaphoreSlim _one = new(1, 1);
    private PcStatus? _last;

    public async Task<PcStatus> ReadAsync(CancellationToken stop)
    {
        await _one.WaitAsync(stop);
        try
        {
            var now = time.GetUtcNow();
            if (_last is { } last && now - last.At < Fresh && now >= last.At) return last;
            var (gpu, gpuProblem) = await machine.GpuAsync(stop);
            var cpu = await machine.CpuAsync(stop);
            var memory = machine.Memory();
            var (night, nightProblem) = ReadNight(now);
            return _last = new PcStatus
            {
                At = now,
                UpSeconds = Environment.TickCount64 / 1000,
                CpuPercent = cpu,
                MemoryTotalBytes = memory?.Total,
                MemoryFreeBytes = memory?.Free,
                Disks = Disks(),
                Gpu = gpu,
                GpuProblem = gpuProblem,
                Night = night,
                NightProblem = nightProblem,
                Notices = new Notices(paths, time).Read(),
            };
        }
        finally { _one.Release(); }
    }

    public void Dispose() => _one.Dispose();

    private (NightStatus?, string?) ReadNight(DateTimeOffset now)
    {
        try
        {
            if (AtomicFile.ReadOrNull(paths.NightInbox) is not { } bytes) return (null, "Not known yet. The helper starts when you sign in to Windows.");
            if (bytes.Length > NightStatus.MaxBytes || JsonSerializer.Deserialize(bytes, CoreJson.Default.NightStatus) is not { } status) return (null, "The Night note could not be read just now.");
            // The work is over. Then nothing is said about it, neither good nor bad.
            if (NightGuard.Gone(status, now)) return (null, null);
            // An old note says something about the helper, not about the worker. It must not look like a dead worker.
            return now - status.ReadAt > TimeSpan.FromMinutes(1)
                ? (null, "Not known: the helper in your Windows session is not running. Nothing is said here about the worker itself.")
                : (status, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return (null, "The Night note could not be read just now.");
        }
    }

    private static List<DiskStatus> Disks()
    {
        var list = new List<DiskStatus>();
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            try
            {
                if (drive.IsReady && drive.TotalSize > 0) list.Add(new DiskStatus(drive.Name, drive.AvailableFreeSpace, drive.TotalSize));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* That drive is left out. */ }
        }
        return list;
    }
}

public sealed partial class Machine : IMachine
{
    private const string Query = "name,temperature.gpu,utilization.gpu,memory.used,memory.total,power.draw";

    /// <summary>Two readings, a quarter of a second apart, so the number is about now and not about the hours since the last look.</summary>
    public async Task<double?> CpuAsync(CancellationToken cancel)
    {
        if (CpuTimes() is not { } b) return null;
        await Task.Delay(250, cancel);
        if (CpuTimes() is not { } now || now.All <= b.All || now.Idle < b.Idle) return null;
        var busy = 100.0 * (1 - (double)(now.Idle - b.Idle) / (now.All - b.All));
        return Math.Round(Math.Clamp(busy, 0, 100), 1);
    }

    // Windows counts idle time inside kernel time.
    private static (ulong Idle, ulong All)? CpuTimes() =>
        OperatingSystem.IsWindows() && GetSystemTimes(out var idle, out var kernel, out var user) ? (idle, kernel + user) : null;

    public (long Total, long Free)? Memory()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref m) ? ((long)m.TotalPhysical, (long)m.AvailablePhysical) : null;
    }

    public async Task<(GpuStatus? Gpu, string? Problem)> GpuAsync(CancellationToken cancel)
    {
        // A full path, so that no other program of the same name can be started in its place.
        var tool = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!OperatingSystem.IsWindows() || !File.Exists(tool)) return (null, "No NVIDIA tool was found.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(tool, [$"--query-gpu={Query}", "--format=csv,noheader,nounits", "--id=0"])
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            },
        };
        try
        {
            process.Start();
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            var output = await process.StandardOutput.ReadToEndAsync(limit.Token);
            await error;
            await process.WaitForExitAsync(limit.Token);
            return process.ExitCode == 0 && ParseGpu(output) is { } gpu ? (gpu, null) : (null, "The graphics card did not answer.");
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            cancel.ThrowIfCancellationRequested();
            return (null, "The graphics card took too long to answer.");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (null, "The NVIDIA tool could not be started.");
        }
    }

    internal static GpuStatus? ParseGpu(string output)
    {
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        var cells = line?.Split(',', StringSplitOptions.TrimEntries);
        if (cells is not { Length: 6 }) return null;
        return new GpuStatus(cells[0].Length <= 80 ? cells[0] : cells[0][..80], Num(cells[1]), Num(cells[2]), Num(cells[3]), Num(cells[4]), Num(cells[5]));

        static double? Num(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, AvailableExtended;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
}

namespace PcRemote.Core;

/// <summary>Follows the Night worker's heartbeat file without ever costing the worker anything.</summary>
/// <remarks>
/// How the worker writes it (its function writeJson, read on 22 December 2026): it writes a new file and swaps it in by renaming,
/// and if the swap is refused because someone is reading, it writes the file plainly instead.
/// Measured on Windows with a writer that never pauses: a swap can indeed be refused while we read, whatever way we read,
/// but the plain write never fails, because we share the file fully. So no heartbeat is lost and the work goes on.
/// Still, the file is only opened when the folder listing shows that there is something new in it.
/// </remarks>
public sealed class HeartbeatWatch(string path)
{
    private DateTime? _written;
    private NightStatus? _status;

    public NightStatus Look(DateTimeOffset now)
    {
        DateTime? written;
        try
        {
            written = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))!).EnumerateFiles(Path.GetFileName(path)).FirstOrDefault()?.LastWriteTimeUtc;
        }
        catch (DirectoryNotFoundException) { written = null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new NightStatus { ReadAt = now, Problem = "The folder of the heartbeat could not be read just now." };
        }
        if (written is null) return new NightStatus { ReadAt = now, Problem = NightStatus.NoFile };
        if (_status is null || _status.Problem is not null || written != _written) _status = Read(now);
        _written = written;
        return _status with { ReadAt = now };
    }

    private NightStatus Read(DateTimeOffset now)
    {
        for (var i = 0; ; i++)
        {
            var status = NightStatus.ReadHeartbeat(path, now);
            // Caught in the middle of a write: a moment later it is whole.
            if (status.Problem is null || i == 5) return status;
            Thread.Sleep(50);
        }
    }
}

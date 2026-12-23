using System.Text.Json;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>
/// Whether the Night worker needs the graphics card. It always comes first, and not knowing counts as "it needs it".
/// A worker that has done all its jobs needs no card, though its window is still open. As soon as its list of jobs is changed, it comes first again.
/// The worker is only there for a time. Once its sign of life is gone or a day old, there is no worker any more: nothing waits for it, and nothing is reported as a fault.
/// If it ever comes back, its next sign of life is enough, and it comes first again.
/// </summary>
internal static class NightGuard
{
    public static readonly TimeSpan Forgotten = TimeSpan.FromHours(24);
    private const string Unknown = "It is not known whether the Night worker needs the graphics card, so it is left alone.";

    public static NightStatus? Read(AppPaths paths)
    {
        // Caught in the very moment in which it is written anew: a blink later it is whole. A long thought must not end for that.
        for (var i = 0; ; i++)
        {
            try { return AtomicFile.ReadOrNull(paths.NightInbox) is { Length: <= NightStatus.MaxBytes } b ? JsonSerializer.Deserialize(b, CoreJson.Default.NightStatus) : null; }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { if (i == 4) return null; }
            Thread.Sleep(30);
        }
    }

    /// <summary>There is no worker any more. This holds also when the helper that looks for it is not running: without a sign-in there is no worker either.</summary>
    public static bool Gone(NightStatus? v, DateTimeOffset now) => v is not null && (v.Problem == NightStatus.NoFile || v.Problem is null && v.BeatAt is { } beat && v.ReadAt - beat > Forgotten && now >= v.ReadAt);

    /// <summary>Null when the card is not needed by the worker, else the reason why it is not ours.</summary>
    public static string? Why(AppPaths paths, DateTimeOffset now)
    {
        var v = Read(paths);
        if (Gone(v, now)) return null;
        if (v is null || now - v.ReadAt > TimeSpan.FromMinutes(1) || v.ReadAt - now > TimeSpan.FromMinutes(1)) return Unknown;
        if (v.Problem is not null || v.BeatAt is not { } beat) return Unknown;
        if (v.Note?.StartsWith("stopped", StringComparison.Ordinal) == true) return null;
        if (now - beat > TimeSpan.FromMinutes(10)) return null;
        if (v.Note?.StartsWith("no job waiting", StringComparison.Ordinal) != true) return "The Night worker is using the graphics card.";
        return v.JobsAt > beat ? "The Night worker got a new job and needs the graphics card." : null;
    }

    /// <summary>What a restart of the PC would interrupt. Null when nothing.</summary>
    public static string? Interrupted(AppPaths paths, DateTimeOffset now)
    {
        var v = Read(paths);
        if (Gone(v, now)) return null;
        if (v is null || now - v.ReadAt > TimeSpan.FromMinutes(1) || v.Problem is not null) return "It is not known whether the Night worker is busy.";
        return v.Note == "working" ? $"The Night worker is busy ({v.Done} of {v.Total}). It is interrupted by this." : null;
    }
}

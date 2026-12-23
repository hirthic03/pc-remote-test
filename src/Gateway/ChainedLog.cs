using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PcRemote.Core;

namespace PcRemote.Gateway;

public sealed record LogEntry(
    [property: JsonPropertyName("n")] long N,
    [property: JsonPropertyName("at")] string At,
    [property: JsonPropertyName("event")] string Event,
    [property: JsonPropertyName("detail")] string Detail,
    [property: JsonPropertyName("prev")] string Prev,
    [property: JsonPropertyName("hash")] string Hash);

/// <summary>What the phone is shown. Problem is null when the whole log holds together.</summary>
public sealed record LogView(
    [property: JsonPropertyName("entries")] IReadOnlyList<LogEntry> Entries,
    [property: JsonPropertyName("count")] long Count,
    [property: JsonPropertyName("head")] string Head,
    [property: JsonPropertyName("knownHash")] string? KnownHash,
    [property: JsonPropertyName("problem")] string? Problem);

public sealed class LogUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A log in which each line carries the fingerprint of the line before it.
/// Changing, removing or moving any earlier line breaks every fingerprint after it.
/// The phone remembers the newest fingerprint it saw, so even a log rewritten from the start is noticed.
/// </summary>
public sealed class ChainedLog
{
    public const string Start = "0000000000000000000000000000000000000000000000000000000000000000";
    private readonly string _folder;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private long _n;
    private string _head = Start;
    private long _length;

    public ChainedLog(string folder, TimeProvider time)
    {
        _time = time;
        Directory.CreateDirectory(folder);
        _folder = folder;
        try
        {
            using var held = Exclusive.Take(folder);
            using var stream = OpenToWrite();
            var cut = CutUnfinishedLine(stream);
            var (entries, problem) = Read(stream);
            if (problem is not null) throw new LogUnavailableException(problem);
            Remember(entries, stream.Length);
            if (cut) Append(stream, "repair", "the PC stopped in the middle of a line, and that unfinished line was removed");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new LogUnavailableException("The log cannot be opened.", e); }
    }

    public static string FileIn(string folder) => Path.Combine(folder, "log.jsonl");
    public (long N, string Hash) Head { get { lock (_gate) return (_n, _head); } }

    /// <summary>Writes a line to the disk before it returns. If it cannot, it throws, and the caller must not go on.</summary>
    public void Write(string what, string detail)
    {
        lock (_gate)
        {
            try
            {
                using var held = Exclusive.Take(_folder);
                using var stream = OpenToWrite();
                // The commands at the PC write here too. If the file grew, what we knew must still be in it, unchanged.
                if (stream.Length != _length)
                {
                    // Nobody else can be in the middle of a line now, because we hold the lock. So a line without its end was cut off, for example by a full disk.
                    var torn = CutUnfinishedLine(stream);
                    var (entries, problem) = Read(stream);
                    if (problem is not null) throw new LogUnavailableException(problem);
                    if (_n > 0 && (entries.Count < _n || entries[(int)_n - 1].Hash != _head)) throw new LogUnavailableException("The log was changed from outside.");
                    Remember(entries, stream.Length);
                    if (torn) Append(stream, "repair", "a line that was cut off was removed");
                }
                Append(stream, what, detail);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new LogUnavailableException("The log cannot be written.", e); }
        }
    }

    /// <summary>Checks the whole log again, from the disk, and shows its newest lines.</summary>
    public static LogView Look(string folder, int last, long? known)
    {
        try
        {
            using var stream = AtomicFile.Patiently(() => new FileStream(FileIn(folder), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            var (entries, problem) = Read(stream);
            return new LogView(entries.TakeLast(last).ToList(), entries.Count, entries.Count > 0 ? entries[^1].Hash : Start,
                known == 0 ? Start : known > 0 && known <= entries.Count ? entries[(int)known.Value - 1].Hash : null, problem);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new LogView([], 0, Start, known == 0 ? Start : null, "The log cannot be read."); }
    }

    // Without a buffer of its own: what does not fit on a full disk must not be written later, when the file is closed.
    private FileStream OpenToWrite() => AtomicFile.Patiently(() => new FileStream(FileIn(_folder), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, bufferSize: 0));

    private void Remember(List<LogEntry> entries, long length) =>
        (_n, _head, _length) = (entries.Count, entries.Count > 0 ? entries[^1].Hash : Start, length);

    private void Append(FileStream stream, string what, string detail)
    {
        var safe = Clean(detail);
        var at = _time.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        var n = _n + 1;
        var hash = Fingerprint(n, at, what, safe, _head);
        var before = stream.Length;
        stream.Position = before;
        try
        {
            stream.Write([.. JsonSerializer.SerializeToUtf8Bytes(new LogEntry(n, at, what, safe, _head, hash), GatewayJson.Default.LogEntry), (byte)'\n']);
            stream.Flush(flushToDisk: true);
        }
        catch
        {
            // Never leave half a line behind.
            stream.SetLength(before);
            throw;
        }
        (_n, _head, _length) = (n, hash, stream.Length);
    }

    /// <summary>
    /// A power cut can leave a line without its end. Such a line was never confirmed to anyone, so it is removed, and that is logged.
    /// Every finished line is left exactly as it is, right or wrong.
    /// </summary>
    private static bool CutUnfinishedLine(FileStream stream)
    {
        if (stream.Length == 0) return false;
        var bytes = new byte[stream.Length];
        stream.Position = 0;
        stream.ReadExactly(bytes);
        var end = Array.LastIndexOf(bytes, (byte)'\n') + 1;
        if (end == bytes.Length) return false;
        stream.SetLength(end);
        stream.Flush(flushToDisk: true);
        return true;
    }

    /// <summary>Reads every finished line and checks the chain. Stops at the first line that does not fit.</summary>
    private static (List<LogEntry> Entries, string? Problem) Read(FileStream stream)
    {
        stream.Position = 0;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var entries = new List<LogEntry>();
        var head = Start;
        var rest = bytes.AsSpan();
        while (rest.IndexOf((byte)'\n') is >= 0 and var end)
        {
            LogEntry? e;
            try { e = JsonSerializer.Deserialize(rest[..end], GatewayJson.Default.LogEntry); }
            catch (JsonException) { e = null; }
            if (e is null || e.N != entries.Count + 1 || e.Prev != head || e.Hash != Fingerprint(e.N, e.At ?? "", e.Event ?? "", e.Detail ?? "", e.Prev))
                return (entries, $"The log does not hold together after line {entries.Count}.");
            entries.Add(e);
            head = e.Hash;
            rest = rest[(end + 1)..];
        }
        return (entries, null);
    }

    /// <summary>Each part is written with its length first, so two different lines can never give the same input.</summary>
    internal static string Fingerprint(long n, string at, string what, string detail, string prev)
    {
        var buffer = new ArrayBufferWriter<byte>();
        foreach (var part in (ReadOnlySpan<string>)[n.ToString(CultureInfo.InvariantCulture), at, what, detail, prev])
        {
            var bytes = Encoding.UTF8.GetBytes(part);
            buffer.Write(Encoding.ASCII.GetBytes(bytes.Length.ToString(CultureInfo.InvariantCulture) + ":"));
            buffer.Write(bytes);
        }
        return Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));
    }

    private static string Clean(string text) => new(text.Where(c => !char.IsControl(c) && !char.IsSurrogate(c)).Take(300).ToArray());
}

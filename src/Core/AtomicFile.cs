namespace PcRemote.Core;

/// <summary>Reads and writes our own small files, which two of our own programs may use at the same moment.</summary>
public static class AtomicFile
{
    /// <summary>A reader sees either the old content or the new content, never half of it.</summary>
    /// <param name="durable">Wait until the disk has it. Needed for records that must survive a power cut, not for a status note.</param>
    public static void Write(string path, ReadOnlySpan<byte> content, bool durable = true)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var temp = Path.Combine(folder, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content);
                if (durable) stream.Flush(flushToDisk: true);
            }
            Patiently(() => { File.Move(temp, path, overwrite: true); return true; });
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>Returns null only when the file is not there. Anything else that goes wrong is thrown, never mistaken for "not there".</summary>
    public static byte[]? ReadOrNull(string path)
    {
        try
        {
            return Patiently(() =>
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                return bytes;
            });
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    /// <summary>Windows refuses for a moment while the other program is in the middle of the same file. A short wait settles it.</summary>
    public static T Patiently<T>(Func<T> work)
    {
        for (var i = 0; ; i++)
        {
            try { return work(); }
            catch (Exception e) when (i < 25 && e is (IOException or UnauthorizedAccessException) and not (FileNotFoundException or DirectoryNotFoundException))
            {
                Thread.Sleep(10);
            }
        }
    }
}

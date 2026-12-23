using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;

namespace PcRemote.Gateway;

/// <summary>What only Windows can do for the owner's own files.</summary>
public interface IFileHelp
{
    /// <summary>Runs with the rights of whoever is signed in, so that his cloud files and network drives are there too. When nobody is, with those of Windows.</summary>
    T AsOwner<T>(Func<T> work);
    /// <summary>Opens a file that its rights keep even from the owner. Null: this helper cannot do that.</summary>
    SafeFileHandle? OpenAnyway(string path);
    /// <summary>A snapshot of the drive of <paramref name="path"/>, in which also those files can be read that a program keeps locked. Null: none could be made.</summary>
    IFrozen? Freeze(string path);
    void Recycle(string path);
    string Home { get; }
}

/// <summary>A drive as it was at one moment. It is removed again when it is no longer needed.</summary>
public interface IFrozen : IDisposable { SafeFileHandle? Open(string path); }

/// <summary>
/// All files of the PC, for the owner himself. The rules for the AI do not hold here: nothing is closed to him. That is why it only runs after his face or finger opened the PC, and never for the AI.
/// Nothing of his is changed without his tap. A file that he sends never takes the place of another one.
/// </summary>
public sealed class LiveFiles : IDisposable
{
    private readonly IFileHelp help;
    private readonly string temporary;
    private readonly Timer _sweep;
    public LiveFiles(IFileHelp help, string temporary)
    {
        (this.help, this.temporary) = (help, temporary);
        SweepParts();
        _sweep = new Timer(_ => Sweep(TimeSpan.FromMinutes(30)), null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    public const int Chunk = 2 * 1024 * 1024, MostNames = 4000;
    private sealed class Opened { public required string Path, Name; public bool Mine; public long Size; public DateTime Written; public long Used = Environment.TickCount64; }
    private readonly Dictionary<string, Opened> _open = [];
    private readonly Dictionary<string, Packing> _packing = [];
    private readonly Lock _gate = new();
    private sealed class Packing { public long Done, Files; public int Left; public JsonObject? Kept; public string? Why; public string? File; public string Name = ""; public volatile bool Stop; }

    private static readonly string[] Known = ["Desktop", "Documents", "Downloads", "Pictures", "Videos", "Music"];

    public JsonNode? Answer(string verb, JsonObject body)
    {
        string Text(string name) => body[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw new PipeException("Something is missing in that request.");
        try
        {
            return verb switch
            {
                "places" => Places(),
                "list" => List(Full(Text("path")), body["find"] is JsonValue f && f.TryGetValue<string>(out var find) ? find.Trim() : ""),
                "search" => Search(Full(Text("path")), Text("find").Trim()),
                "open" => Open(Full(Text("path"))),
                "read" => Read(Text("id"), body["from"]!.GetValue<long>(), body["count"]!.GetValue<int>()),
                "pack" => Pack([.. (body["paths"] as JsonArray ?? []).Select(p => Full(p!.GetValue<string>()))]),
                "packed" => Packed(Text("id")),
                "forget" => Forget(Text("id")),
                "begin" => Begin(Full(Text("folder")), Text("name"), body["size"]!.GetValue<long>(), Text("mark")),
                "write" => Write(Text("id"), body["from"]!.GetValue<long>(), Convert.FromBase64String(Text("data"))),
                "end" => End(Text("id")),
                "folder" => Change(() => { var p = Free(Path.Combine(Full(Text("path")), Name(Text("name")))); help.AsOwner(() => Directory.CreateDirectory(p)); return p; }),
                "rename" => Change(() => Rename(Full(Text("path")), Name(Text("name")))),
                "recycle" => Change(() => { var p = Full(Text("path")); help.AsOwner(() => { help.Recycle(p); return true; }); return p; }),
                _ => throw new PipeException("The PC does not know that."),
            };
        }
        catch (PipeException) { throw; }
        catch (Exception e) { throw new PipeException(Say(e), e); }
    }

    /// <summary>Every fault of the disk in plain words.</summary>
    public static string Say(Exception e) => e switch
    {
        FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException => "That is not there any more.",
        UnauthorizedAccessException => "Windows does not let even its own account do that.",
        PathTooLongException => "That name is too long for Windows.",
        IOException io when (io.HResult & 0xFFFF) is 32 or 33 => "A program keeps that file locked, and Windows made no snapshot of the disk. Close the program, then it works.",
        IOException io when Api.DiskIsFull(io) => "The disk of the PC is full.",
        IOException io when (io.HResult & 0xFFFF) is 21 or 1167 => "That drive is not ready. Is it plugged in?",
        IOException io when (io.HResult & 0xFFFF) is >= 362 and <= 404 => "That file is only in the cloud, and the PC could not fetch it. Is it online?",
        IOException io => "Windows says: " + io.Message,
        FormatException or OverflowException or InvalidOperationException or NullReferenceException or ArgumentException => "Something is wrong in that request.",
        _ => "It did not work: " + e.Message,
    };

    private static string Full(string path)
    {
        if (path.Length is 0 or > 32_000 || path.Contains('\0', StringComparison.Ordinal) || !Path.IsPathFullyQualified(path)) throw new PipeException("That is no place on this PC.");
        return Path.GetFullPath(path);
    }
    private static string Name(string name)
    {
        var n = name.Trim();
        if (n.Length is 0 or > 240 || n is "." or ".." || n.IndexOfAny([.. Path.GetInvalidFileNameChars(), '/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0 || n.EndsWith('.') || Reserved(n)) throw new PipeException("Windows does not allow that name.");
        return n;
    }

    /// <summary>Phones allow signs in names that Windows does not. A file that he sends is not refused for that: the sign is replaced.</summary>
    internal static string Fit(string name)
    {
        var n = string.Concat(name.Select(c => c < ' ' || "\\/:*?\"<>|".Contains(c) ? '_' : c)).Trim().TrimEnd('.', ' ');
        if (n.Length == 0) n = "file from the phone";
        if (n.Length > 200) n = n[..(200 - Path.GetExtension(n).Length is > 100 and var keep ? keep : 200)] + (Path.GetExtension(n).Length < 100 ? Path.GetExtension(n) : "");
        return Reserved(n) ? "_" + n : n;
    }
    /// <summary>Names that mean a device in Windows since 1981.</summary>
    private static bool Reserved(string name) => name.Split('.')[0].Trim().ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or ['C', 'O', 'M', >= '0' and <= '9'] or ['L', 'P', 'T', >= '0' and <= '9'];

    private JsonObject Places()
    {
        var all = new JsonArray();
        void Add(string name, string path) { if (Directory.Exists(path)) all.Add(new JsonObject { ["name"] = name, ["path"] = path }); }
        help.AsOwner(() =>
        {
            foreach (var n in Known)
            {
                // Windows can keep these folders in OneDrive.
                var cloud = Path.Combine(help.Home, "OneDrive", n);
                Add(n, n is "Desktop" or "Documents" or "Pictures" && Directory.Exists(cloud) ? cloud : Path.Combine(help.Home, n));
            }
            Add("My folder", help.Home);
            foreach (var d in DriveInfo.GetDrives())
            {
                if (!d.IsReady || d.DriveType is DriveType.Ram or DriveType.NoRootDirectory or DriveType.Unknown) continue;
                all.Add(new JsonObject { ["name"] = d.VolumeLabel is { Length: > 0 } l && OperatingSystem.IsWindows() ? $"{l} ({d.Name.TrimEnd('\\')})" : d.Name, ["path"] = d.Name, ["free"] = d.AvailableFreeSpace, ["total"] = d.TotalSize, ["drive"] = true });
            }
            return true;
        });
        return new JsonObject { ["places"] = all };
    }

    /// <summary>First as the owner. What is closed even to him is opened with the rights of Windows.</summary>
    private T Either<T>(Func<T> work)
    {
        try { return help.AsOwner(work); }
        catch (UnauthorizedAccessException) { return work(); }
    }

    private static bool Ours(string name) => name.StartsWith('.') && name.EndsWith(PartEnd, StringComparison.Ordinal);
    private const string PartEnd = ".from-phone";

    private static JsonObject Describe(FileSystemInfo f)
    {
        var folder = (f.Attributes & FileAttributes.Directory) != 0;
        var one = new JsonObject { ["name"] = f.Name, ["path"] = f.FullName, ["folder"] = folder, ["at"] = f.LastWriteTimeUtc.ToString("O", CultureInfo.InvariantCulture) };
        if (!folder) one["size"] = ((FileInfo)f).Length;
        if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) one["hidden"] = true;
        // OneDrive shows files that are not on the disk. They are fetched when they are read.
        if (((int)f.Attributes & 0x00440000) != 0) one["cloud"] = true;
        return one;
    }

    public const int MostFound = 300;
    public TimeSpan SearchTime { get; init; } = TimeSpan.FromSeconds(25);

    /// <summary>Looks for a name in all folders below, the nearest ones first. It ends after a while and says so.</summary>
    private JsonObject Search(string path, string find)
    {
        if (find.Length < 2) throw new PipeException("Type at least two letters.");
        if (!Either(() => Directory.Exists(path))) throw new DirectoryNotFoundException();
        var (found, more, end) = (new List<JsonObject>(), false, Environment.TickCount64 + (long)SearchTime.TotalMilliseconds);
        var (folders, seen) = (new Queue<string>([path]), 0);
        while (folders.Count > 0 && !more)
        {
            var at = folders.Dequeue();
            try
            {
                Either(() =>
                {
                    foreach (var f in new DirectoryInfo(at).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
                    {
                        if ((++seen & 255) == 0 && Environment.TickCount64 > end || found.Count >= MostFound) { more = true; break; }
                        try
                        {
                            if (Ours(f.Name)) continue;
                            if (f.Name.Contains(find, StringComparison.OrdinalIgnoreCase)) found.Add(Describe(f));
                            if ((f.Attributes & FileAttributes.Directory) != 0 && f.LinkTarget is null) folders.Enqueue(f.FullName);
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* It went away in this moment. */ }
                    }
                    return true;
                });
            }
            // A folder that is closed even to Windows, or gone, must not end the search.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* On to the next one. */ }
        }
        return new JsonObject { ["path"] = path, ["parent"] = path, ["items"] = new JsonArray([.. found]), ["more"] = more };
    }

    private JsonObject List(string path, string find)
    {
        var (names, more) = Either(() =>
        {
            var found = new List<JsonObject>();
            var (over, signs) = (false, 0);
            foreach (var f in new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false }))
            {
                if (Ours(f.Name) || find.Length > 0 && !f.Name.Contains(find, StringComparison.OrdinalIgnoreCase)) continue;
                // An answer has a largest size. Very long names in other scripts count too.
                if (found.Count >= MostNames || (signs += f.FullName.Length + f.Name.Length) > 900_000) { over = true; break; }
                try { found.Add(Describe(f)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { found.Add(new JsonObject { ["name"] = f.Name, ["path"] = f.FullName, ["folder"] = false }); }
            }
            return (found, over);
        });
        return new JsonObject { ["path"] = path, ["parent"] = Path.GetDirectoryName(path.TrimEnd('\\', '/') is { Length: > 0 } t ? t : path), ["items"] = new JsonArray([.. names]), ["more"] = more };
    }

    private JsonObject Open(string path)
    {
        var (from, mine) = (path, false);
        FileInfo info;
        try { using var h = Get(path); info = new FileInfo(path); }
        catch (IOException e) when ((e.HResult & 0xFFFF) is 32 or 33)
        {
            // A program holds it so firmly that nobody may read along. A snapshot of the disk has it all the same.
            using var frozen = help.Freeze(path);
            if (frozen?.Open(path) is not { } still) throw;
            using (still)
            {
                Directory.CreateDirectory(temporary);
                from = Path.Combine(temporary, Guid.NewGuid().ToString("N"));
                try { using var source = new FileStream(still, FileAccess.Read, 1 << 20); using var copy = File.Create(from); source.CopyTo(copy, 1 << 20); }
                catch (IOException) { Delete(from); throw; }
            }
            (mine, info) = (true, new FileInfo(from));
        }
        return Keep(from, Path.GetFileName(path), mine, Either(() => info.Length), Either(() => info.LastWriteTimeUtc));
    }

    private JsonObject Keep(string path, string name, bool mine, long size, DateTime written)
    {
        var id = Guid.NewGuid().ToString("N");
        lock (_gate) _open[id] = new Opened { Path = path, Name = name, Mine = mine, Size = size, Written = written };
        // With the path and the time a download can go on even when this program was started anew meanwhile.
        return new JsonObject { ["id"] = id, ["name"] = name, ["size"] = size, ["path"] = mine ? null : path, ["written"] = written.Ticks.ToString(CultureInfo.InvariantCulture) };
    }

    private SafeFileHandle Get(string path)
    {
        if (Directory.Exists(path)) throw new PipeException("That is a folder.");
        SafeFileHandle Plain() => File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);
        try { return help.AsOwner(Plain); }
        catch (UnauthorizedAccessException)
        {
            try { return Plain(); }
            catch (UnauthorizedAccessException) { return help.OpenAnyway(path) ?? throw new UnauthorizedAccessException(); }
        }
    }

    public const string Unknown = "That download is not known any more. Start it again.";
    private JsonObject Read(string id, long from, int count)
    {
        Opened? f;
        lock (_gate) { if (!_open.TryGetValue(id, out f)) throw new PipeException(Unknown); f.Used = Environment.TickCount64; }
        if (from < 0 || count is <= 0 or > Chunk) throw new PipeException("Something is wrong in that request.");
        using var h = Get(f.Path);
        // Half of the old file and half of a new one would be worse than nothing.
        if (RandomAccess.GetLength(h) != f.Size || !f.Mine && Either(() => File.GetLastWriteTimeUtc(f.Path)) != f.Written) throw new PipeException("That file changed on the PC while it was being sent. Start it again.");
        var room = new byte[(int)Math.Min(count, Math.Max(0, f.Size - from))];
        var read = 0;
        while (read < room.Length && RandomAccess.Read(h, room.AsSpan(read), from + read) is > 0 and var n) read += n;
        if (read < room.Length) throw new PipeException("The file ended too early. Is its drive still there?");
        return new JsonObject { ["data"] = Convert.ToBase64String(room) };
    }

    private JsonObject Forget(string id)
    {
        lock (_gate)
        {
            if (_open.Remove(id, out var f) && f.Mine) Delete(f.Path);
            if (_packing.Remove(id, out var p)) { p.Stop = true; if (p.File is not null) Delete(p.File); if (p.Kept is not null) _open.Remove(p.Kept["id"]!.GetValue<string>()); }
            if (_coming.Remove(id, out var c)) { /* What came so far stays beside, so that it can go on after a break. */ _ = c; }
        }
        return [];
    }
    private static void Delete(string path) { try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* It lies in our own temporary folder, which is emptied at the next start. */ } }

    // ------------------------------------------------------------------ a folder, or several things, as one zip

    private JsonObject Pack(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) throw new PipeException("Nothing was chosen.");
        foreach (var p in paths) if (!Either(() => File.Exists(p) || Directory.Exists(p))) throw new FileNotFoundException();
        Directory.CreateDirectory(temporary);
        var (id, work) = (Guid.NewGuid().ToString("N"), new Packing { Name = (paths.Count == 1 ? Path.GetFileName(paths[0].TrimEnd('\\', '/')) is { Length: > 0 } n ? n : "drive" : "from my PC") + ".zip" });
        lock (_gate) _packing[id] = work;
        _ = Task.Run(() =>
        {
            var file = Path.Combine(temporary, id + ".zip");
            var left = new List<string>();
            var frozen = new Dictionary<string, IFrozen?>(StringComparer.OrdinalIgnoreCase);
            // Only the first locked file of a drive costs a snapshot. It is used for all others of that drive.
            SafeFileHandle Hold(string f)
            {
                try { return Get(f); }
                catch (IOException e) when ((e.HResult & 0xFFFF) is 32 or 33)
                {
                    var drive = Path.GetPathRoot(f) ?? "";
                    if (!frozen.TryGetValue(drive, out var z)) frozen[drive] = z = help.Freeze(f);
                    return z?.Open(f) ?? throw new IOException(e.Message, e.HResult);
                }
            }
            try
            {
                using (var zip = new ZipArchive(File.Create(file), ZipArchiveMode.Create))
                {
                    foreach (var p in paths)
                    {
                        var root = Path.GetDirectoryName(p.TrimEnd('\\', '/')) ?? p;
                        foreach (var (f, folder) in Walk(p, left))
                        {
                            if (work.Stop) throw new OperationCanceledException();
                            var inside = Path.GetRelativePath(root, f).Replace('\\', '/').Replace(":", "", StringComparison.Ordinal);
                            // An empty folder is part of it too.
                            if (folder) { zip.CreateEntry(inside + "/"); continue; }
                            try
                            {
                                using var h = Hold(f);
                                using var s = new FileStream(h, FileAccess.Read, 1 << 20);
                                // Pictures, films and archives do not get smaller, only slower.
                                var e = zip.CreateEntry(inside, Path.GetExtension(f).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".mp4" or ".mov" or ".zip" or ".7z" or ".rar" or ".gz" or ".mp3" or ".docx" or ".xlsx" or ".pptx" or ".pdf" or ".gguf" or ".safetensors" ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
                                try { e.LastWriteTime = Either(() => File.GetLastWriteTime(f)); } catch (Exception x) when (x is ArgumentOutOfRangeException or IOException or UnauthorizedAccessException) { /* Older than a zip can say, or gone. */ }
                                using var to = e.Open();
                                var room = new byte[1 << 20];
                                long got = 0, whole = RandomAccess.GetLength(h);
                                for (int n; got < whole && (n = s.Read(room, 0, (int)Math.Min(room.Length, whole - got))) > 0;) { if (work.Stop) throw new OperationCanceledException(); to.Write(room, 0, n); got += n; work.Done += n; }
                                // Half a file in the zip must not look like a whole one.
                                if (got < whole) left.Add($"{f}: it ended too early while it was read, so it is NOT whole in this zip.");
                                work.Files++;
                            }
                            catch (Exception e) when (e is IOException && !Api.DiskIsFull(e) || e is UnauthorizedAccessException or PipeException) { left.Add($"{f}: {Say(e)}"); }
                        }
                    }
                    // He must know what is not in it.
                    if (left.Count > 0) { using var w = new StreamWriter(zip.CreateEntry("NOT IN THIS ZIP.txt").Open()); w.WriteLine($"{left.Count} things could not be packed:"); foreach (var l in left) w.WriteLine(l); }
                }
                work.Left = left.Count;
                lock (_gate) { if (work.Stop) Delete(file); else work.File = file; }
            }
            catch (OperationCanceledException) { Delete(file); }
            catch (Exception e) { Delete(file); work.Why = Say(e); }
            finally { foreach (var z in frozen.Values) z?.Dispose(); }
        });
        return new JsonObject { ["id"] = id };
    }

    private IEnumerable<(string Path, bool Folder)> Walk(string at, List<string> left)
    {
        if (Either(() => File.Exists(at))) { yield return (at, false); yield break; }
        List<(string Path, bool Folder)> here;
        try { here = Either(() => new DirectoryInfo(at).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).Where(f => f.LinkTarget is null && !Ours(f.Name)).Select(f => (f.FullName, (f.Attributes & FileAttributes.Directory) != 0)).ToList()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left.Add($"{at}: {Say(e)}"); yield break; }
        if (here.Count == 0) yield return (at, true);
        foreach (var (p, folder) in here) if (!folder) yield return (p, false); else foreach (var f in Walk(p, left)) yield return f;
    }

    private JsonObject Packed(string id)
    {
        Packing? p;
        lock (_gate) if (!_packing.TryGetValue(id, out p)) throw new PipeException("That zip is not known any more. Start it again.");
        if (p.Why is not null) { Forget(id); throw new PipeException(p.Why); }
        if (p.File is null) return new JsonObject { ["done"] = p.Done, ["files"] = p.Files };
        // The answer can get lost on the way. Whoever asks again gets the same one.
        if (p.Kept is not null) return (JsonObject)p.Kept.DeepClone();
        var info = new FileInfo(p.File);
        var kept = Keep(p.File, p.Name, true, info.Length, info.LastWriteTimeUtc);
        kept["left"] = p.Left;
        p.Kept = (JsonObject)kept.DeepClone();
        return kept;
    }

    /// <summary>A finished zip can be very large. When nobody has fetched from it for a while, it goes.</summary>
    internal void Sweep(TimeSpan unused)
    {
        lock (_gate)
        {
            foreach (var (id, f) in _open.Where(x => x.Value.Mine && Environment.TickCount64 - x.Value.Used > unused.TotalMilliseconds).ToList()) { _open.Remove(id); Delete(f.Path); }
            foreach (var id in _packing.Where(x => x.Value.Kept is { } k && !_open.ContainsKey(k["id"]!.GetValue<string>())).Select(x => x.Key).ToList()) _packing.Remove(id);
            foreach (var id in _finished.Where(x => Environment.TickCount64 - x.Value.At > unused.TotalMilliseconds).Select(x => x.Key).ToList()) _finished.Remove(id);
        }
    }

    // ------------------------------------------------------------------ from the phone to the PC

    private readonly Dictionary<string, (string Part, string Folder, string Name, long Size)> _coming = [];

    /// <param name="mark">Made by the phone from the file itself. After a break the same file goes on where it stopped.</param>
    private JsonObject Begin(string folder, string name, long size, string mark)
    {
        name = Fit(name);
        if (size < 0 || mark.Length is < 8 or > 64 || !mark.All(char.IsAsciiLetterOrDigit)) throw new PipeException("Something is wrong in that request.");
        if (!Either(() => Directory.Exists(folder))) throw new DirectoryNotFoundException();
        var root = Path.GetPathRoot(folder);
        try { if (root is not null && new DriveInfo(root).AvailableFreeSpace < size + 200_000_000) throw new PipeException("There is not enough room on that drive of the PC."); } catch (ArgumentException) { /* A network place. Then it shows by itself. */ }
        var part = Path.Combine(folder, $".{mark}{PartEnd}");
        var have = Either(() => File.Exists(part) ? new FileInfo(part).Length : 0);
        if (have > size) { Either(() => { File.Delete(part); return true; }); have = 0; }
        var id = Guid.NewGuid().ToString("N");
        lock (_gate) { _coming[id] = (part, folder, name, size); try { Directory.CreateDirectory(temporary); File.AppendAllText(Path.Combine(temporary, "coming.txt"), part + "\n"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Then a broken upload is not tidied up by itself. */ } }
        return new JsonObject { ["id"] = id, ["have"] = have, ["name"] = name };
    }

    private JsonObject Write(string id, long from, byte[] data)
    {
        (string Part, string Folder, string Name, long Size) c;
        lock (_gate) if (!_coming.TryGetValue(id, out c)) throw new PipeException("That upload is not known any more. Start it again.");
        return Either(() =>
        {
            using var f = new FileStream(c.Part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
            // A piece that came twice is written twice to the same place. A gap can never arise.
            if (from < 0 || from > f.Length || from + data.Length > c.Size) throw new PipeException("A piece came at the wrong place. Start it again.");
            if (from == 0 && f.Length == 0) File.SetAttributes(c.Part, FileAttributes.Hidden);
            f.Position = from;
            f.Write(data);
            return new JsonObject { ["have"] = f.Length };
        });
    }

    private readonly Dictionary<string, (string Path, long At)> _finished = [];

    /// <summary>An upload that was given up lies hidden beside the place it was meant for. After three days it is removed.</summary>
    private void SweepParts()
    {
        var list = Path.Combine(temporary, "coming.txt");
        try
        {
            if (!File.Exists(list)) return;
            var stay = new List<string>();
            foreach (var part in File.ReadAllLines(list).Distinct())
            {
                // Only what this program has made itself, by its name.
                if (!Ours(Path.GetFileName(part)) || !File.Exists(part)) continue;
                if (File.GetLastWriteTimeUtc(part) > DateTime.UtcNow.AddDays(-3)) { stay.Add(part); continue; }
                File.SetAttributes(part, FileAttributes.Normal);
                Delete(part);
            }
            File.WriteAllLines(list, stay);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Next time. */ }
    }

    private JsonObject End(string id)
    {
        (string Part, string Folder, string Name, long Size) c;
        // The answer can get lost on the way. Then the phone asks once more, and must not get a second file or a false fault.
        lock (_gate) if (_finished.TryGetValue(id, out var done)) return new JsonObject { ["path"] = done.Path, ["name"] = Path.GetFileName(done.Path) };
        lock (_gate) if (!_coming.TryGetValue(id, out c)) throw new PipeException("That upload is not known any more. Start it again.");
        var to = Either(() =>
        {
            if (c.Size == 0 && !File.Exists(c.Part)) File.Create(c.Part).Dispose();
            if (new FileInfo(c.Part).Length != c.Size) throw new PipeException("The file did not come whole. Start it again.");
            File.SetAttributes(c.Part, FileAttributes.Normal);
            for (var tries = 0; ; tries++)
            {
                var free = Free(Path.Combine(c.Folder, c.Name));
                try { File.Move(c.Part, free, overwrite: false); return free; } catch (IOException) when (tries < 5 && File.Exists(free)) { /* Somebody took that name in this moment. */ }
            }
        });
        lock (_gate) { _coming.Remove(id); _finished[id] = (to, Environment.TickCount64); }
        return new JsonObject { ["path"] = to, ["name"] = Path.GetFileName(to) };
    }

    /// <summary>"offer (2).docx" when there is an "offer.docx" already.</summary>
    private static string Free(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var (folder, name, ending) = (Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path), Path.GetExtension(path));
        for (var i = 2; ; i++) if (Path.Combine(folder, $"{name} ({i.ToString(CultureInfo.InvariantCulture)}){ending}") is var next && !File.Exists(next) && !Directory.Exists(next)) return next;
    }

    private static JsonObject Change(Func<string> deed) => new() { ["path"] = deed() };

    private string Rename(string path, string name)
    {
        var to = Path.Combine(Path.GetDirectoryName(path) ?? throw new PipeException("A drive cannot be renamed here."), name);
        if (to == path) return path;
        return Either(() =>
        {
            // Only other capital letters: that is the same name for Windows.
            var same = string.Equals(to, path, StringComparison.OrdinalIgnoreCase);
            if (!same && (File.Exists(to) || Directory.Exists(to))) throw new PipeException("Something with that name is there already.");
            if (Directory.Exists(path)) Directory.Move(path, to); else File.Move(path, to, overwrite: false);
            return to;
        });
    }

    public void Dispose()
    {
        _sweep.Dispose();
        lock (_gate) { foreach (var p in _packing.Values) p.Stop = true; foreach (var f in _open.Values.Where(f => f.Mine)) Delete(f.Path); _open.Clear(); }
        (help as IDisposable)?.Dispose();
    }
}

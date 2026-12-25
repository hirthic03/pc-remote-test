using System.Globalization;
using System.Text;

namespace PcRemote.Gateway;

/// <param name="Text">What the model reads.</param>
/// <param name="Items">The real paths behind the numbers in the text, the first one belongs to the first number.</param>
/// <param name="Brief">What the owner reads, for example "12 items".</param>
public sealed record Seen(string Text, IReadOnlyList<string> Items, string Brief);

/// <summary>Looks at files and folders. Every path goes through the rules first, and nothing here can change anything.</summary>
public sealed partial class FileEyes(PathRules rules, Func<string, CancellationToken, Task<string>>? pdfReader, TimeProvider time)
{
    public static readonly TimeSpan SearchLimit = TimeSpan.FromSeconds(25);
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase) { "node_modules", "bin", "obj", "__pycache__", "venv", ".venv", "dist", "target", ".next", ".cache", "site-packages" };
    /// <summary>A OneDrive file that is not on this PC. Looking inside would download it.</summary>
    private const int OnlineOnly = 0x400000;
    private readonly LinkedList<(string Key, string Text)> _read = new();
    private readonly Lock _gate = new();

    private string Short(string path)
    {
        var root = rules.LookRoots.Where(r => PathRules.Below(path, r)).MaxBy(r => r.Length);
        return root is null || root.Length == path.Length ? path : path[root.Length..].TrimStart('\\', '/');
    }

    private string When(DateTime utc) => TimeZoneInfo.ConvertTime(new DateTimeOffset(utc, TimeSpan.Zero), time.LocalTimeZone).ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture);
    internal static string Size(long n) => n < 1000 ? $"{n} bytes" : n < 1_000_000 ? $"{n / 1000.0:F0} KB" : n < 1_000_000_000 ? string.Create(CultureInfo.InvariantCulture, $"{n / 1e6:F1} MB") : string.Create(CultureInfo.InvariantCulture, $"{n / 1e9:F1} GB");
    private string Row(int n, FileSystemInfo f, bool whole) => f is FileInfo file ? $"{n}. {(whole ? Short(f.FullName) : f.Name)} ({Size(file.Length)}, {When(f.LastWriteTimeUtc)})" : $"{n}. [folder] {(whole ? Short(f.FullName) : f.Name)} ({When(f.LastWriteTimeUtc)})";

    /// <summary>Only what may be looked at. A link is judged by where it leads, so it cannot open a closed place.</summary>
    private bool Open(FileSystemInfo f)
    {
        if (f.LinkTarget is null) return rules.WhyClosed(f.FullName) is null;
        try { return rules.WhyClosed(rules.Resolve(f.FullName)) is null; } catch (Exception e) when (e is RefusedException or IOException or UnauthorizedAccessException) { return false; }
    }

    public Seen List(string said, int first, int room)
    {
        var folder = rules.Look(said);
        if (File.Exists(folder)) throw new RefusedException($"\"{Short(folder)}\" is a file, not a folder. Use read_file.");
        if (!Directory.Exists(folder)) throw new RefusedException($"\"{PathRules.Cut(said)}\" does not exist.");
        var all = Guarded(() => new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System }).ToList());
        var open = all.Where(Open).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        var text = new StringBuilder($"Folder {folder}: {open.Count(f => f is DirectoryInfo)} folders and {open.Count(f => f is FileInfo)} files, newest first.\n");
        var items = new List<string>();
        foreach (var f in open)
        {
            var row = Row(first + items.Count, f, whole: false);
            if (text.Length + row.Length > room) break;
            text.Append(row).Append('\n');
            items.Add(f.FullName);
        }
        if (items.Count < open.Count) text.Append(CultureInfo.InvariantCulture, $"{open.Count - items.Count} older ones are not shown. Use find_files to look for a name.\n");
        if (all.Count > open.Count) text.Append(CultureInfo.InvariantCulture, $"{all.Count - open.Count} more are closed to the AI.\n");
        return new Seen(text.ToString().TrimEnd(), items, $"{open.Count} items");
    }

    private IEnumerable<string> Roots(string? folder)
    {
        if (!string.IsNullOrWhiteSpace(folder)) return [rules.Look(folder)];
        // Without a folder: the named places first, then everything else that may be looked at.
        return rules.Names.Values.Concat(rules.LookRoots).Where(Directory.Exists).Select(rules.Resolve).Where(p => rules.WhyClosed(p) is null).Distinct();
    }

    /// <summary>Walks through the folders, the wide ones first. Links are not followed, so nothing is met twice and no closed place is reached.</summary>
    private IEnumerable<FileSystemInfo> Walk(string? folder, CancellationToken stop)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in Roots(folder))
        {
            if (File.Exists(root)) { yield return new FileInfo(root); continue; }
            var next = new Queue<string>([root]);
            while (next.TryDequeue(out var at))
            {
                stop.ThrowIfCancellationRequested();
                if (!seen.Add(at)) continue;
                List<FileSystemInfo> here;
                try { here = [.. new DirectoryInfo(at).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System })]; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                foreach (var f in here)
                {
                    // Files kept in OneDrive carry the same mark as links, but lead nowhere else.
                    if (rules.WhyClosed(f.FullName) is not null || f.Attributes.HasFlag(FileAttributes.ReparsePoint) && f.LinkTarget is not null) continue;
                    if (f is DirectoryInfo && !Skip.Contains(f.Name)) next.Enqueue(f.FullName);
                    yield return f;
                }
            }
        }
    }

    /// <summary>Asked for all files on the PC, the small model wrote the folder "all", was told that there is none, and answered that no file speaks of Maju. A place that does not exist narrows nothing down.</summary>
    private (string? Folder, string Note) There(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || Everywhere().IsMatch(folder)) return (null, "");
        try { return Path.Exists(rules.Look(folder)) ? (folder, "") : (null, $"There is no folder {PathRules.Cut(folder)}. Everywhere: "); }
        catch (RefusedException e) when (e.NotThere) { return (null, $"There is no folder {PathRules.Cut(folder)}. Everywhere: "); }
    }
    [System.Text.RegularExpressions.GeneratedRegex(@"^[\s""'./\\*]*(?:(?:the|my|this|whole|entire|all|any|every)\s+)*(?:all|any|every|everywhere|everything|anywhere|pc|computer|laptop|folders?|files|files and folders|semua|komputer|root|none|null)?[\s""'./\\*]*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)] private static partial System.Text.RegularExpressions.Regex Everywhere();

    /// <summary>A search in one folder that finds nothing goes on everywhere: people often do not know where a thing lies, and neither does the model.</summary>
    public Seen Find(string words, string? folder, int first, int room, CancellationToken stop)
    {
        (folder, var note) = There(folder);
        if (note.Length > 0) return FindIn(words, null, first, room, stop) is var all && all.Items.Count > 0 ? all with { Text = note + all.Text } : all;
        var there = FindIn(words, folder, first, room, stop);
        if (there.Items.Count > 0 || string.IsNullOrWhiteSpace(folder)) return there;
        var elsewhere = FindIn(words, null, first, room, stop);
        return elsewhere.Items.Count == 0 ? elsewhere : elsewhere with { Text = $"Nothing in {PathRules.Cut(folder)}, but elsewhere: {elsewhere.Text}" };
    }

    /// <summary>
    /// First the words side by side, in the named folder and then everywhere. If no file has them like that, the files that hold most of them.
    /// The name of a file counts as a part of what is in it: a bill often does not say what it is called.
    /// </summary>
    public async Task<Seen> FindTextAsync(string words, string? folder, int first, int room, CancellationToken stop)
    {
        var need = string.Join(' ', words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim('"');
        if (need.Length < 2) throw new RefusedException("Name the words to look for, at least two letters.");
        var each = need.Split([' ', ',', '.', ';', ':', '?', '!', '"', '(', ')'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 1 && !Small.Contains(w)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        (folder, var where) = There(folder);
        var (hits, some, looked, whole) = await LookInsideAsync(need, each, folder, stop);
        if (hits.Count == 0 && !string.IsNullOrWhiteSpace(folder))
        {
            (hits, some, looked, whole) = await LookInsideAsync(need, each, null, stop);
            where = $"Nothing in {PathRules.Cut(folder)}, but elsewhere: ";
        }
        if (hits.Count == 0 && some.Count == 0) return new Seen($"No file holds \"{need}\". {looked} files were looked into.{Part(whole)} Scans, pictures and closed files cannot be searched.{Shut(need)}", [], "nothing found");
        var b = new StringBuilder(hits.Count > 0 ? $"{where}{hits.Count} files hold \"{need}\", newest first.{(whole ? "" : " There may be more.")}\n"
            : $"No file holds \"{need}\" just like that. These hold some of the words, the best first:\n");
        var items = new List<string>();
        foreach (var (f, line, count) in hits.Count > 0 ? hits : [.. some.OrderByDescending(h => h.Count).Take(12)])
        {
            var row = $"{Row(first + items.Count, f, whole: true)}\n   … {line} …";
            if (b.Length + row.Length > room) break;
            b.Append(row).Append('\n');
            items.Add(f.FullName);
        }
        return new Seen(b.ToString().TrimEnd(), items, hits.Count > 0 ? $"{hits.Count} files" : $"some of the words in {items.Count} files");
    }

    /// <summary>"It was not found" would not be the truth about a file that the AI may not even see.</summary>
    private static string Shut(string words) => PathRules.SoundsClosed(words) ? $" Files called like \"{PathRules.Cut(words)}\" are closed to the AI and never shown here, so nobody can tell from this whether there is one. Tell him that, and that he himself can reach such a file on the page Files. Do not say that there is none." : "";

    /// <summary>Everything that is called exactly so, with or without its ending. For a wish in which he names a thing himself: then no other one may be taken, however similar.</summary>
    /// <returns>Whole is false when the search took too long, so there may be more.</returns>
    public (IReadOnlyList<(string Path, bool Folder)> Hits, bool Whole) Exact(string name, string? folder, CancellationToken stop)
    {
        var leaf = name.Trim().Trim('"', '\'', '`').Trim();
        if (leaf.Length == 0 || leaf.IndexOfAny(['\\', '/', ':', '*', '?']) >= 0) return ([], true);
        bool Is(FileSystemInfo f) => f.Name.Equals(leaf, StringComparison.OrdinalIgnoreCase) || f is FileInfo && Path.GetFileNameWithoutExtension(f.Name).Equals(leaf, StringComparison.OrdinalIgnoreCase);
        var hits = new List<FileSystemInfo>();
        // What lies in the folder that he named is meant, and not something of the same name deep below it.
        if (!string.IsNullOrWhiteSpace(folder) && rules.Look(folder) is var at && Directory.Exists(at))
        {
            hits = [.. Guarded(() => new DirectoryInfo(at).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System }).Where(f => Is(f) && Open(f)).ToList())];
            if (hits.Count > 0) return (Best(hits), true);
        }
        var whole = Within(limit => { foreach (var f in Walk(folder, limit)) if (Is(f)) hits.Add(f); }, stop);
        return (Best(hits), whole);

        // "report.txt" is that file, even if a folder is called "report".
        IReadOnlyList<(string, bool)> Best(List<FileSystemInfo> all)
        {
            var one = all.DistinctBy(f => f.FullName).ToList();
            var same = one.Where(f => f.Name.Equals(leaf, StringComparison.OrdinalIgnoreCase)).ToList();
            return [.. (same.Count > 0 ? same : one).Take(20).Select(f => (f.FullName, f is DirectoryInfo))];
        }
    }

    /// <summary>Files whose name holds all of these words: "supplier message" is supplier message.txt, wherever it lies.</summary>
    public (IReadOnlyList<string> Hits, bool Whole) Like(string words, CancellationToken stop)
    {
        var need = words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3).ToArray();
        if (need.Length == 0) return ([], true);
        var hits = new List<string>();
        var whole = Within(limit => { foreach (var f in Walk(null, limit)) if (hits.Count < 50 && f is FileInfo && need.All(w => f.Name.Contains(w, StringComparison.OrdinalIgnoreCase))) hits.Add(f.FullName); }, stop);
        return ([.. hits.Distinct()], whole);
    }

    /// <summary>Everything whose name begins with that word and has a number behind it. For "the reports 1 to 15": code then takes exactly these fifteen, or none when it is not clear.</summary>
    public (IReadOnlyList<string> Hits, bool Whole) Numbered(string noun, string? folder, CancellationToken stop)
    {
        var word = noun.Trim();
        if (word.Length < 3 || !word.All(char.IsLetter)) return ([], true);
        var hits = new List<string>();
        var whole = Within(limit => { foreach (var f in Walk(folder, limit)) if (hits.Count <= 5000 && f.Name.StartsWith(word, StringComparison.OrdinalIgnoreCase) && f.Name.AsSpan(word.Length).IndexOfAnyInRange('0', '9') >= 0) hits.Add(f.FullName); }, stop);
        return ([.. hits.Distinct()], whole && hits.Count <= 5000);
    }

    private static readonly HashSet<string> Small = new(StringComparer.OrdinalIgnoreCase) { "the", "of", "for", "and", "an", "in", "on", "to", "is", "are", "was", "did", "does", "do", "what", "how", "much", "many", "when", "who", "which", "my", "our", "his", "with", "from", "at", "by", "dan", "yang", "di", "ke", "dari", "untuk", "dengan", "berapa", "bila", "siapa", "apa" };

    /// <summary>"The excel" and "the word file" say what kind of file it is. Hardly any is called so.</summary>
    private static readonly Dictionary<string, string[]> Kinds = new Func<Dictionary<string, string[]>>(() =>
    {
        var all = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (names, ends) in new[] { ("excel,spreadsheet,spreadsheets,workbook,workbooks", ".xlsx,.xlsm,.xls,.csv"), ("word", ".docx,.doc,.dotx"), ("powerpoint,presentation,presentations,slides,pembentangan", ".pptx,.ppt"), ("photo,photos,picture,pictures,image,images,gambar,foto", ".jpg,.jpeg,.png,.heic,.webp,.gif"), ("video,videos", ".mp4,.mov,.avi,.mkv,.webm") })
            foreach (var n in names.Split(',')) all[n] = ends.Split(',');
        return all;
    })();

    private Seen FindIn(string words, string? folder, int first, int room, CancellationToken stop)
    {
        // "*.pdf" and "offer*" are what people type. The stars say nothing that the words do not.
        var need = words.Replace('*', ' ').Split([' ', '"', ','], StringSplitOptions.RemoveEmptyEntries);
        if (need.Length == 0) throw new RefusedException("Name at least one word.");
        var ends = need.Length > 1 && need.All(w => w.Length is > 1 and < 7 && w[0] == '.');
        var found = new List<FileSystemInfo>();
        var some = new List<(FileSystemInfo File, int Count)>();
        var whole = Within(limit =>
        {
            foreach (var f in Walk(folder, limit))
            {
                // "todo" is also "to do.txt" and "to-do list.docx".
                var close = new string([.. f.Name.Where(char.IsLetterOrDigit)]);
                var count = need.Count(w => f.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || w.Length >= 4 && close.StartsWith(w.Replace("-", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase) || f is FileInfo && Kinds.TryGetValue(w, out var kinds) && kinds.Contains(f.Extension, StringComparer.OrdinalIgnoreCase));
                // ".pdf, .docx, .xlsx" means one of them.
                if (count == need.Length || ends && need.Any(w => f.Name.EndsWith(w, StringComparison.OrdinalIgnoreCase))) found.Add(f); else if (count * 2 >= need.Length) some.Add((f, count));
            }
        }, stop);
        var list = found.DistinctBy(f => f.FullName).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        if (list.Count == 0 && folder is null && some.Count > 0)
            return Rows([.. some.DistinctBy(f => f.File.FullName).OrderByDescending(f => f.Count).ThenByDescending(f => f.File.LastWriteTimeUtc).Take(12).Select(f => f.File)], new StringBuilder($"No name has all these words. {(some.Count > 12 ? $"{some.Count} have some of them, and these are only the first 12. Search with fewer words, or use list_folder, to see all" : "These have some of them")}, the best first:\n"), first, room, $"some of the words in {Math.Min(12, some.Count)} names");
        if (list.Count == 0) return new Seen($"Nothing has \"{string.Join(' ', need)}\" in its name{(folder is null ? "" : " there")}.{Part(whole)} Try fewer or other words, or find_text to look inside files.{(folder is null ? "" : " To see everything in that folder use list_folder.")}{Shut(string.Join(' ', need))}", [], "nothing found");
        var text = new StringBuilder($"{list.Count} found, newest first.{Part(whole)}\n");
        return Rows(list, text, first, room, $"{list.Count} found");
    }

    private Seen Rows(List<FileSystemInfo> list, StringBuilder text, int first, int room, string brief)
    {
        var items = new List<string>();
        foreach (var f in list)
        {
            var row = Row(first + items.Count, f, whole: true);
            if (text.Length + row.Length > room) break;
            text.Append(row).Append('\n');
            items.Add(f.FullName);
        }
        if (items.Count < list.Count) text.Append(CultureInfo.InvariantCulture, $"{list.Count - items.Count} older ones are not shown. Add a word to narrow it down.\n");
        return new Seen(text.ToString().TrimEnd(), items, brief);
    }

    private static string Part(bool whole) => whole ? "" : " The search took too long and was cut short, so there may be more. Name a folder to search less.";

    /// <summary>Runs a search until its time is up, and tells whether it came to its end.</summary>
    private static bool Within(Action<CancellationToken> search, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(SearchLimit);
        try { search(limit.Token); return true; }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return false; }
    }

    private sealed record Hit(FileInfo File, string Line, int Count);

    private async Task<(List<Hit> Hits, List<Hit> Some, int Looked, bool Whole)> LookInsideAsync(string need, string[] each, string? folder, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(SearchLimit);
        var (hits, some, looked, whole) = (new List<Hit>(), new List<Hit>(), 0, true);
        try
        {
            // The newest files first: if the time runs out, they are the ones that were looked at.
            var files = await Task.Run(() => Walk(folder, limit.Token).OfType<FileInfo>().Where(f => Documents.MayHoldText(f.Name) && f.Length is > 0 and < 15_000_000 && ((int)f.Attributes & OnlineOnly) == 0).OrderByDescending(f => f.LastWriteTimeUtc).ToList(), limit.Token);
            foreach (var f in files)
            {
                limit.Token.ThrowIfCancellationRequested();
                string text;
                try { text = await TextOf(f.FullName, keep: false, limit.Token); }
                catch (Exception e) when (e is RefusedException or IOException or UnauthorizedAccessException) { continue; }
                looked++;
                // A line break or two spaces inside the words must not hide them.
                var flat = Flat(text);
                if (flat.IndexOf(need, StringComparison.OrdinalIgnoreCase) is >= 0 and var at) hits.Add(new Hit(f, flat[Math.Max(0, at - 60)..Math.Min(flat.Length, at + need.Length + 90)], each.Length));
                else if (f.Name.Contains(need, StringComparison.OrdinalIgnoreCase)) hits.Add(new Hit(f, flat[..Math.Min(flat.Length, 150)], each.Length));
                else if (each.Count(w => f.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || flat.Contains(w, StringComparison.OrdinalIgnoreCase)) is > 0 and var count) some.Add(new Hit(f, Best(flat, each), count));
                if (hits.Count >= 25) { whole = false; break; }
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { whole = false; }
        return (hits, some, looked, whole);
    }

    /// <summary>The place in a text where most of the words stand close together.</summary>
    private static string Best(string flat, string[] each)
    {
        var (best, most) = (0, 0);
        foreach (var w in each)
            for (int at = flat.IndexOf(w, StringComparison.OrdinalIgnoreCase), n = 0; at >= 0 && n < 50; at = flat.IndexOf(w, at + 1, StringComparison.OrdinalIgnoreCase), n++)
            {
                var near = flat.AsSpan(at, Math.Min(150, flat.Length - at));
                var count = 0;
                foreach (var x in each) if (near.Contains(x, StringComparison.OrdinalIgnoreCase)) count++;
                if (count > most) (best, most) = (at, count);
            }
        return flat[Math.Max(0, best - 60)..Math.Min(flat.Length, best + 150)];
    }

    private static string Flat(string text)
    {
        var s = new StringBuilder(text.Length);
        foreach (var c in text) if (!char.IsWhiteSpace(c)) s.Append(c); else if (s.Length > 0 && s[^1] != ' ') s.Append(' ');
        return s.ToString();
    }

    public async Task<Seen> ReadAsync(string said, int part, int room, CancellationToken stop)
    {
        var file = rules.Look(said);
        if (Directory.Exists(file)) throw new RefusedException($"\"{Short(file)}\" is a folder. Use list_folder.");
        if (!File.Exists(file)) throw new RefusedException($"\"{PathRules.Cut(said)}\" does not exist. Use find_files to look for it.");
        var text = await TextOf(file, keep: true, stop);
        if (text.Trim().Length == 0) return new Seen($"{Short(file)} is empty.", [], "empty");
        var parts = Parts(text, Math.Max(400, room - 200));
        part = Math.Max(1, part);
        if (part > parts.Count) throw new RefusedException($"That file has only {parts.Count} parts.");
        var info = new FileInfo(file);
        return new Seen($"{Short(file)} ({Size(info.Length)}, {When(info.LastWriteTimeUtc)}){(parts.Count > 1 ? $", part {part} of {parts.Count}" : ", the whole file")}:\n{parts[part - 1]}{(part < parts.Count ? $"\n(Part {part + 1} goes on from here.)" : "")}", [], parts.Count > 1 ? $"part {part} of {parts.Count}" : "whole");
    }

    /// <summary>Cuts at the end of a line where it can, so that no line is torn apart.</summary>
    internal static List<string> Parts(string text, int size)
    {
        var parts = new List<string>();
        for (var at = 0; at < text.Length;)
        {
            var end = Math.Min(text.Length, at + size);
            if (end < text.Length && text.LastIndexOf('\n', end - 1, size / 2) is > 0 and var cut) end = cut + 1;
            else if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end--;
            parts.Add(text[at..end]);
            at = end;
        }
        return parts;
    }

    private async Task<string> TextOf(string file, bool keep, CancellationToken stop)
    {
        var info = new FileInfo(file);
        var key = $"{file}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        lock (_gate) if (_read.FirstOrDefault(r => r.Key == key) is { Key: not null } known) return known.Text;
        string text;
        if (pdfReader is not null && Path.GetExtension(file).Equals(".pdf", StringComparison.OrdinalIgnoreCase)) text = await pdfReader(file, stop);
        else { using var s = Guarded(() => rules.Open(file)); text = Documents.Read(s, info.Name); }
        if (keep) lock (_gate) { _read.AddFirst((key, text)); while (_read.Count > 4) _read.RemoveLast(); }
        return text;
    }

    private static T Guarded<T>(Func<T> work)
    {
        try { return work(); }
        catch (UnauthorizedAccessException) { throw new RefusedException("Windows does not let you open that."); }
        catch (FileNotFoundException) { throw new RefusedException("It is not there any more."); }
        catch (DirectoryNotFoundException) { throw new RefusedException("It is not there any more."); }
        catch (IOException) { throw new RefusedException("Another program holds it just now."); }
    }
}

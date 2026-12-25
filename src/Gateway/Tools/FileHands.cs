using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <param name="Op">folder: made a folder. new: put a new file. replace: put a new version over an old one. move: moved or renamed. trash: put into our own bin.</param>
/// <param name="From">Where it was.</param>
/// <param name="To">Where it is after the step.</param>
/// <param name="Print">Size and fingerprint of what we put there, or of the thing as it was planned, to notice whether somebody changed it meanwhile.</param>
public sealed record Change(string Op, string? From, string To, string? Print)
{
    [JsonIgnore] public byte[]? Content { get; init; }
    /// <summary>For a copy: which file is copied.</summary>
    public string? Source { get; init; }
}

/// <summary>A plan is what the owner sees and agrees to. Only a plan can be carried out, only as it stands, only once and only for a short time.</summary>
public sealed record Plan(string Id, string Tool, IReadOnlyList<string> Lines, IReadOnlyList<Change> Steps, DateTimeOffset Until);

public sealed record Journal(string Id, string Tool, DateTimeOffset At, string State, IReadOnlyList<Change> Done, IReadOnlyList<string> Lines);

/// <summary>
/// Changes files and folders, always so that it can be undone. Nothing is ever overwritten or erased: what gives way is kept in our own bin.
/// Every step is written down before it happens, so even a power cut in the middle leaves a way back.
/// </summary>
public sealed class FileHands(PathRules rules, string store, TimeProvider time)
{
    public static readonly TimeSpan PlanLife = TimeSpan.FromMinutes(15);
    public const int MostItems = 200;
    private const long MostCopied = 5L * 1000 * 1000 * 1000;
    private readonly Dictionary<string, Plan> _plans = [];
    private readonly Lock _gate = new();
    private static readonly StringComparison Same = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Only files that hold words. Programs and scripts are not written this way.</summary>
    private static readonly HashSet<string> Writable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".tsv", ".json", ".xml", ".html", ".css", ".js", ".ts", ".tsx", ".jsx", ".py", ".cs", ".java", ".go", ".rs", ".php", ".sql", ".yml", ".yaml", ".toml", ".ini", ".log", ".srt", ".docx", ".xlsx",
    };

    private string Bin(string id) => Path.Combine(store, id, "bin");
    private static string NewId(TimeProvider time) => time.GetUtcNow().ToString("yyyyMMdd-HHmmss-", System.Globalization.CultureInfo.InvariantCulture) + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));

    /// <summary>Works out exactly what would happen. Nothing is changed yet.</summary>
    public Plan Prepare(ToolCall c)
    {
        var id = NewId(time);
        var steps = new List<Change>();
        var lines = new List<string>();
        switch (c.Tool.Name)
        {
            case "make_folder":
            {
                var p = New(c.Text("folder")!);
                if (Path.Exists(p)) throw new RefusedException("That folder exists already.");
                foreach (var up in Missing(p)) { steps.Add(new Change("folder", null, up, null)); lines.Add($"Make the folder {up}"); }
                break;
            }
            case "write_file":
            {
                var p = New(c.Text("file")!);
                var text = c.Text("text")!;
                if (!Writable.Contains(Path.GetExtension(p))) throw new RefusedException(Path.GetExtension(p).Length == 0 ? "The file needs an ending, for example .txt or .docx." : $"Files of the kind {Path.GetExtension(p)} are not written by the AI. It writes text, Word and Excel files.");
                if (Directory.Exists(p)) throw new RefusedException("A folder has that name already.");
                var content = Path.GetExtension(p).ToLowerInvariant() switch { ".docx" => OfficeWriter.Word(text), ".xlsx" => OfficeWriter.Excel(text), _ => new UTF8Encoding(false).GetBytes(OperatingSystem.IsWindows() ? text.ReplaceLineEndings("\r\n") : text) };
                foreach (var up in Missing(Path.GetDirectoryName(p)!)) { steps.Add(new Change("folder", null, up, null)); lines.Add($"Make the folder {up}"); }
                Put(steps, lines, id, p, content, File.Exists(p) ? $"Replace {p} (the old version is kept)" : $"Write the new file {p}");
                lines.Add($"Content:\n{Short(text)}");
                break;
            }
            case "edit_file":
            {
                var p = Exists(c.Text("file")!, folders: false);
                var (find, replace) = (c.Text("find")!, c.Text("replace") ?? "");
                if (new FileInfo(p).Length > 20_000_000) throw new RefusedException("That file is too large to edit.");
                byte[] old; using (var s = rules.Open(p)) { old = new byte[s.Length]; s.ReadExactly(old); }
                var content = Path.GetExtension(p).ToLowerInvariant() switch
                {
                    ".docx" => OfficeWriter.EditWord(old, find, replace),
                    ".xlsx" or ".xlsm" => OfficeWriter.EditRow(old, Shown(p, old), find, replace),
                    ".pptx" or ".pdf" => throw new RefusedException("Only text, Word and Excel files can be edited. This kind can only be read."),
                    var e when !Writable.Contains(e) => throw new RefusedException($"Files of the kind {e} are not edited by the AI."),
                    _ => EditText(old, find, replace),
                };
                Put(steps, lines, id, p, content, $"Change {p} (the old version is kept)");
                lines.Add($"Take out:\n{Short(find)}");
                lines.Add(replace.Length == 0 ? "and put nothing in its place" : $"Put in its place:\n{Short(replace)}");
                break;
            }
            case "add_to_file":
            {
                var p = Exists(c.Text("file")!, folders: false);
                var (text, start) = (c.Text("text")!, c.Text("where") == "start");
                if (new FileInfo(p).Length > 20_000_000) throw new RefusedException("That file is too large to edit.");
                byte[] old; using (var s = rules.Open(p)) { old = new byte[s.Length]; s.ReadExactly(old); }
                var kind = Path.GetExtension(p).ToLowerInvariant();
                if (kind == ".xlsx" && start) throw new RefusedException("In an Excel file new rows go below the last one.");
                var content = kind switch
                {
                    ".docx" => OfficeWriter.AddToWord(old, text, start),
                    ".xlsx" => OfficeWriter.AddRows(old, text, c.Text("sheet")),
                    var e when !Writable.Contains(e) => throw new RefusedException($"Files of the kind {e} are not edited by the AI."),
                    _ => AddText(old, text, start),
                };
                Put(steps, lines, id, p, content, $"Change {p} (the old version is kept)");
                lines.Add($"Add at the {(start ? "beginning" : "end")}:\n{Short(text)}");
                break;
            }
            case "move_items" or "copy_items" or "delete_items":
            {
                var items = Items(c);
                string? target = null;
                var rename = false;
                if (c.Tool.Name != "delete_items")
                {
                    var said = c.Text("to")!;
                    target = Beside(items, said) ?? New(said);
                    // One thing to a place that does not exist: the last part is its new name. Several things: it is a new folder for all of them.
                    rename = items.Count == 1 && !Directory.Exists(target) && !said.TrimEnd().EndsWith('\\') && !said.TrimEnd().EndsWith('/') && (Path.HasExtension(target) || Directory.Exists(items[0]) || !Path.HasExtension(items[0]));
                    if (File.Exists(target)) throw new RefusedException($"{target} exists already. Nothing is ever written over it. Choose another name.");
                    foreach (var up in Missing(rename ? Path.GetDirectoryName(target)! : target)) { steps.Add(new Change("folder", null, up, null)); lines.Add($"Make the folder {up}"); }
                }
                var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long copied = 0;
                foreach (var p in items)
                {
                    if (target is null)
                    {
                        steps.Add(new Change("trash", p, Path.Combine(Bin(id), $"{steps.Count}", Path.GetFileName(p)), Print(p)));
                        lines.Add($"Delete {p}{Count(p)} (it can be brought back)");
                        continue;
                    }
                    if (PathRules.Below(target, p)) throw new RefusedException($"{p} cannot be put into itself.");
                    var to = rename ? target : Free(Path.Combine(target, Path.GetFileName(p)), taken, p);
                    if (to.Equals(p, StringComparison.Ordinal)) throw new RefusedException($"{Path.GetFileName(p)} is there already.");
                    taken.Add(to);
                    if (c.Tool.Name == "move_items") { steps.Add(new Change("move", p, to, Print(p))); lines.Add($"{(Path.GetDirectoryName(p)!.Equals(Path.GetDirectoryName(to), Same) ? "Rename" : "Move")} {p}{Count(p)}\nto {to}"); }
                    else
                    {
                        lines.Add($"Copy {p}{Count(p)}\nto {to}");
                        if (File.Exists(p)) { copied += new FileInfo(p).Length; steps.Add(new Change("new", null, to, Print(p)) { Source = p }); }
                        else foreach (var f in Tree(p))
                        {
                            var there = f == p ? to : Path.Combine(to, Path.GetRelativePath(p, f));
                            if (Directory.Exists(f)) steps.Add(new Change("folder", null, there, null));
                            else { copied += new FileInfo(f).Length; steps.Add(new Change("new", null, there, Print(f)) { Source = f }); }
                        }
                        if (copied > MostCopied || steps.Count > 5000) throw new RefusedException("That is too much to copy at once.");
                    }
                }
                break;
            }
            default: throw new RefusedException("The helper cannot do that.");
        }
        var plan = new Plan(id, c.Tool.Name, lines, steps, time.GetUtcNow() + PlanLife);
        lock (_gate)
        {
            foreach (var old in _plans.Values.Where(p => p.Until < time.GetUtcNow()).ToList()) _plans.Remove(old.Id);
            _plans[id] = plan;
        }
        return plan;
    }

    /// <summary>Takes in what a script has made: into a new folder of its own, with the same rules and the same way back.</summary>
    public (Journal? Kept, IReadOnlyList<string> Left) Adopt(IReadOnlyList<(string Name, byte[] Content)> files)
    {
        var id = NewId(time);
        var folder = Path.Combine(rules.Names.GetValueOrDefault("documents") ?? throw new RefusedException("There is no documents folder."), "PC Remote", TimeZoneInfo.ConvertTime(time.GetUtcNow(), time.LocalTimeZone).ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture));
        var (steps, lines, left) = (new List<Change>(), new List<string>(), new List<string>());
        foreach (var (name, content) in files)
        {
            var p = Path.Combine(folder, name);
            if (!(Writable.Contains(Path.GetExtension(name)) || Pictures.Contains(Path.GetExtension(name))) || rules.WhyNotChanged(p) is not null) { left.Add(name); continue; }
            steps.Add(new Change("new", null, p, null) { Content = content });
            lines.Add($"Keep the new file {p}");
        }
        if (steps.Count == 0) return (null, left);
        steps.InsertRange(0, Missing(folder).Select(f => new Change("folder", null, f, null)));
        lock (_gate) _plans[id] = new Plan(id, "run_script", lines, steps, time.GetUtcNow() + PlanLife);
        return (CarryOut(id), left);
    }

    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".svg", ".pdf" };

    private void Put(List<Change> steps, List<string> lines, string id, string p, byte[] content, string line)
    {
        if (File.Exists(p)) steps.Add(new Change("replace", Path.Combine(Bin(id), $"{steps.Count}", Path.GetFileName(p)), p, Print(p)) { Content = content });
        else steps.Add(new Change("new", null, p, null) { Content = content });
        lines.Add(line);
    }

    private static string Short(string s) => s.Length <= 1500 ? s : s[..1200] + $"\n… ({s.Length - 1500} letters more) …\n" + s[^300..];
    private static string Count(string p) => Directory.Exists(p) ? $" (a folder with {Directory.EnumerateFiles(p, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Take(10_001).Count()} files)" : "";

    /// <summary>A place for something new. The folder above may not exist yet, but everything must lie where the AI may change things.</summary>
    private string New(string said)
    {
        var text = said.Trim().Trim('"', '\'', '`').Trim();
        string p;
        try { p = rules.Alter(text, into: true); }
        catch (RefusedException) when (!Path.IsPathFullyQualified(text) && text.Split('\\', '/')[0].ToLowerInvariant() is var first && !rules.Names.ContainsKey(first) && rules.Names.TryGetValue("documents", out var documents))
        {
            // "Offers 2027" alone, and nothing there is called so: it goes into the documents.
            p = rules.Alter(Path.Combine(documents, text), into: true);
        }
        // The main folders are fixed, but things may be put into them.
        return Path.GetFileName(p).Length is 0 or > 200 ? throw new RefusedException("That name is not allowed.") : p;
    }

    /// <summary>A name alone, such as "shop ideas.txt", is a new name for the thing: it stays in its own folder. Null when a place was meant.</summary>
    private string? Beside(List<string> items, string said)
    {
        var name = said.Trim().Trim('"', '\'', '`').Trim();
        if (items.Count != 1 || name.Length == 0 || name.IndexOfAny(['\\', '/', ':']) >= 0 || name[0] == '~' || rules.Names.ContainsKey(name.ToLowerInvariant())) return null;
        if (Directory.Exists(items[0]))
        {
            // "Archive" may be a folder that is there already. Then it is meant.
            try { if (Directory.Exists(rules.Resolve(name))) return null; } catch (RefusedException) { /* There is none. */ }
        }
        else if (!Path.HasExtension(name)) return null;
        return New(Path.Combine(Path.GetDirectoryName(items[0])!, name));
    }

    private string Exists(string said, bool folders)
    {
        var p = rules.Alter(said);
        if (!File.Exists(p) && !(folders && Directory.Exists(p))) throw new RefusedException(Directory.Exists(p) ? "That is a folder." : $"\"{PathRules.Cut(said)}\" does not exist.");
        return p;
    }

    private List<string> Items(ToolCall c)
    {
        var said = c.Args["items"] is System.Text.Json.Nodes.JsonArray a ? a.Select(i => i!.GetValue<string>()).ToList() : [c.Text("items")!];
        if (said.Count > MostItems) throw new RefusedException($"The most is {MostItems} things at once.");
        // To copy something it is enough that it may be read.
        var items = said.Select(s => c.Tool.Name == "copy_items" ? rules.Look(s) : Exists(s, folders: true)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var p in items)
        {
            if (!Path.Exists(p)) throw new RefusedException($"\"{PathRules.Cut(p)}\" does not exist.");
            // Something closed or protected deep inside a folder would travel with it.
            if (Directory.Exists(p) && Tree(p).Select(f => c.Tool.Name == "copy_items" ? rules.WhyClosed(f) : rules.WhyNotChanged(f)).FirstOrDefault(w => w is not null) is { } why) throw new RefusedException($"The folder {Path.GetFileName(p)} holds something that is closed to the AI, so it stays as it is. {why}");
        }
        // A thing and the folder around it: the folder takes it along.
        return [.. items.Where(p => !items.Any(q => q != p && PathRules.Below(p, q)))];
    }

    private static List<string> Tree(string folder)
    {
        var all = new List<string> { folder };
        foreach (var f in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 }))
        {
            if (f.LinkTarget is not null) throw new RefusedException($"The folder holds a link ({f.Name}), so it is not touched.");
            all.Add(f.FullName);
            if (all.Count > 20_000) throw new RefusedException("The folder holds too many things.");
        }
        return all;
    }

    /// <summary>The folders that must be made first, from the top down.</summary>
    private static List<string> Missing(string folder)
    {
        var list = new List<string>();
        for (var at = folder; !Directory.Exists(at); at = Path.GetDirectoryName(at)!) { if (File.Exists(at)) throw new RefusedException($"{at} is a file, not a folder."); list.Insert(0, at); }
        return list;
    }

    /// <summary>"offer.docx", and if that name is taken "offer (2).docx".</summary>
    private static string Free(string wanted, HashSet<string> taken, string self)
    {
        for (var n = 1; ; n++)
        {
            var p = n == 1 ? wanted : Path.Combine(Path.GetDirectoryName(wanted)!, $"{(Directory.Exists(wanted) ? Path.GetFileName(wanted) : Path.GetFileNameWithoutExtension(wanted))} ({n}){(Directory.Exists(wanted) ? "" : Path.GetExtension(wanted))}");
            if (p.Equals(self, StringComparison.Ordinal) || !Path.Exists(p) && !taken.Contains(p)) return p;
        }
    }

    /// <summary>Changes when the thing changes. A file: size and time. A folder: the names, sizes and times of everything in it.</summary>
    private static string Print(string p)
    {
        if (File.Exists(p)) { var f = new FileInfo(p); return $"{f.Length} {f.LastWriteTimeUtc.Ticks}"; }
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var f in new DirectoryInfo(p).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).OrderBy(f => f.FullName, StringComparer.Ordinal)) h.AppendData(Encoding.UTF8.GetBytes($"{Path.GetRelativePath(p, f.FullName)} {f.Length} {f.LastWriteTimeUtc.Ticks}\n"));
        return Convert.ToHexStringLower(h.GetHashAndReset());
    }

    /// <summary>The words of a text file, with the mark at its beginning and the kind of its line ends. The file keeps both.</summary>
    private static (string Text, bool Mark, string Ends) Plainly(byte[] old)
    {
        var bom = old.AsSpan().StartsWith<byte>([0xEF, 0xBB, 0xBF]);
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bom ? old.AsSpan(3) : old); }
        catch (DecoderFallbackException) { throw new RefusedException("This file is written in an old way that cannot be edited safely."); }
        if (text.Contains('\0', StringComparison.Ordinal)) throw new RefusedException("This file is written in a way that cannot be edited safely.");
        return (text, bom, text.Contains("\r\n", StringComparison.Ordinal) || OperatingSystem.IsWindows() && !text.Contains('\n', StringComparison.Ordinal) ? "\r\n" : "\n");
    }

    private static byte[] AddText(byte[] old, string more, bool start)
    {
        var (text, bom, ends) = Plainly(old);
        more = more.ReplaceLineEndings("\n").Trim('\n').ReplaceLineEndings(ends);
        // The new words always get lines of their own, and what stood there stays exactly as it was.
        var whole = text.Length == 0 ? more + ends : start ? more + ends + text : text.EndsWith('\n') ? text + more + ends : text + ends + more;
        var bytes = new UTF8Encoding(false).GetBytes(whole);
        return bom ? [0xEF, 0xBB, 0xBF, .. bytes] : bytes;
    }

    /// <summary>An Excel file in the same words as the AI has read it.</summary>
    private static string Shown(string path, byte[] file) { using var s = new MemoryStream(file); return Documents.Read(s, Path.GetFileName(path)); }
    private static byte[] EditText(byte[] old, string find, string replace)
    {
        // The model sees and writes plain line ends. The file keeps its own.
        var (text, bom, ends) = Plainly(old);
        (find, replace) = (find.ReplaceLineEndings(ends), replace.ReplaceLineEndings(ends));
        var at = text.IndexOf(find, StringComparison.Ordinal);
        if (at < 0) throw new RefusedException("The words to take out do not stand in the file exactly like that. Read the file and copy them letter by letter.");
        if (text.IndexOf(find, at + 1, StringComparison.Ordinal) >= 0) throw new RefusedException("Those words stand in the file more than once. Take a longer piece, so that it is clear which one is meant.");
        var bytes = new UTF8Encoding(false).GetBytes(string.Concat(text.AsSpan(0, at), replace, text.AsSpan(at + find.Length)));
        return bom ? [0xEF, 0xBB, 0xBF, .. bytes] : bytes;
    }

    /// <summary>Carries out one plan, exactly as it was shown. If something has changed since, nothing more is done.</summary>
    public Journal CarryOut(string id)
    {
        Plan plan;
        lock (_gate)
        {
            if (!_plans.Remove(id, out plan!)) throw new RefusedException("That plan is not known any more. Ask again.");
            if (plan.Until < time.GetUtcNow()) throw new RefusedException("That plan is too old. Ask again.");
        }
        // First look at everything, so that a change meanwhile stops it before the first step.
        foreach (var s in plan.Steps) Fresh(s, plan.Steps);
        var done = new List<Change>();
        Directory.CreateDirectory(Bin(id));
        void Note(string state) => AtomicFile.Write(Path.Combine(store, id, "journal.json"), JsonSerializer.SerializeToUtf8Bytes(new Journal(id, plan.Tool, time.GetUtcNow(), state, done, plan.Lines), GatewayJson.Default.Journal));
        try
        {
            foreach (var s in plan.Steps)
            {
                // The rules are asked once more at the very moment: a folder may have become a link since the plan was made.
                foreach (var p in new[] { s.Op is "move" or "trash" ? s.From : null, s.Op == "trash" ? null : s.To }.OfType<string>())
                    if (!rules.Resolve(p).Equals(p, Same) || rules.WhyNotChanged(p) is not null) throw new RefusedException($"{p} is not where it was. The rest was not done.");
                done.Add(s);
                Note("doing");
                Step(s);
                if (s.Op is "new" or "replace") done[^1] = s with { Print = Print(s.To) };
            }
            // Windows said yes to every step. Looked at once more all the same: only what really stands on the disk is called done.
            for (var i = 0; i < done.Count; i++) if (!done.Skip(i + 1).Any(l => l.From == done[i].To || l.To == done[i].From) && !Stands(done[i])) throw new RefusedException($"{done[i].To} is not as it should be afterwards.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or RefusedException)
        {
            // The last step was written down but did not happen.
            if (done.Count > 0 && !Happened(done[^1])) done.RemoveAt(done.Count - 1);
            try { Note(done.Count == 0 ? "nothing" : "part"); } catch (Exception f) when (f is IOException or UnauthorizedAccessException) { /* The note from before the step is still there, and that is enough to go back. */ }
            var why = e is UnauthorizedAccessException ? "Windows does not allow it." : Api.DiskIsFull(e) ? "The disk is full." : e.Message;
            if (done.Count == 0) throw new RefusedException($"It did not work, and nothing was changed. {why}");
            // Half of a change is worse than none, so what was done is taken back at once.
            var left = Undo(id).Left;
            throw new RefusedException(left.Count == 0 ? $"It stopped after {done.Count} of {plan.Steps.Count} steps, and everything was put back. {why}" : $"It stopped after {done.Count} of {plan.Steps.Count} steps. {why} Not everything could be put back: {string.Join(" ", left)}");
        }
        Note("done");
        return new Journal(id, plan.Tool, time.GetUtcNow(), "done", done, plan.Lines);
    }

    /// <summary>After a power cut, or when this program was ended in the middle of a change: every change that was not finished is taken back. Called once, before anything new is done.</summary>
    /// <returns>What was cut off, and what could not be put back.</returns>
    public IReadOnlyList<(string What, IReadOnlyList<string> Left)> Mend()
    {
        var cut = new List<(string, IReadOnlyList<string>)>();
        if (!Directory.Exists(store)) return cut;
        foreach (var d in Directory.EnumerateDirectories(store).ToList())
        {
            try
            {
                if (AtomicFile.ReadOrNull(Path.Combine(d, "journal.json")) is not { } b || JsonSerializer.Deserialize(b, GatewayJson.Default.Journal) is not { State: "doing" } j) continue;
                cut.Add((string.Join(" / ", j.Lines.Take(3)), Undo(j.Id).Left));
            }
            // One damaged note must not keep the others from being mended.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or RefusedException) { cut.Add((Path.GetFileName(d), [e.Message])); }
        }
        return cut;
    }

    /// <summary>What became of a plan, for someone who did not hear the answer: done, back (nothing of it is left), part, or null when it was never begun.</summary>
    public string? FateOf(string id)
    {
        if (id.Length is < 10 or > 40 || !id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-')) return null;
        return AtomicFile.ReadOrNull(Path.Combine(store, id, "journal.json")) is { } b && JsonSerializer.Deserialize(b, GatewayJson.Default.Journal) is { } j ? j.State switch { "done" => "done", "undone" or "nothing" => "back", _ => "part" } : null;
    }

    private static bool Happened(Change s) => s.Op switch { "folder" => Directory.Exists(s.To), "replace" => File.Exists(s.From), _ => Path.Exists(s.To) };

    /// <summary>Is it on the disk now as it was planned?</summary>
    private static bool Stands(Change s) => s.Op switch
    {
        "folder" => Directory.Exists(s.To),
        "new" or "replace" => File.Exists(s.To) && (s.Content is null || File.ReadAllBytes(s.To).AsSpan().SequenceEqual(s.Content)) && (s.Source is null || new FileInfo(s.Source).Length == new FileInfo(s.To).Length),
        "move" or "trash" => Path.Exists(s.To) && (!Path.Exists(s.From) || string.Equals(s.From, s.To, StringComparison.OrdinalIgnoreCase)),
        _ => true,
    };

    private static void Fresh(Change s, IReadOnlyList<Change> all)
    {
        if (s.Op is "move" or "trash" && (!Path.Exists(s.From) || Print(s.From!) != s.Print)) throw new RefusedException($"{s.From} was changed in the meantime. Nothing was done. Ask again.");
        if (s.Op == "replace" && (!File.Exists(s.To) || Print(s.To) != s.Print)) throw new RefusedException($"{s.To} was changed in the meantime. Nothing was done. Ask again.");
        if (s.Source is not null && (!File.Exists(s.Source) || Print(s.Source) != s.Print)) throw new RefusedException($"{s.Source} was changed in the meantime. Nothing was done. Ask again.");
        if (s.Op is "new" or "move" or "folder" && Path.Exists(s.To) && !all.Any(o => o != s && o.Op == "move" && o.From == s.To)) throw new RefusedException($"{s.To} exists now. Nothing was done. Ask again.");
    }

    private void Step(Change s)
    {
        switch (s.Op)
        {
            case "folder": Directory.CreateDirectory(s.To); break;
            case "new" when s.Source is not null:
                // The rules look at the opened file, so a link put there in this moment gives nothing away.
                using (var from = rules.Open(s.Source)) Write(s.To, from.CopyTo);
                File.SetLastWriteTimeUtc(s.To, File.GetLastWriteTimeUtc(s.Source));
                break;
            case "new": Write(s.To, to => to.Write(s.Content!)); break;
            case "replace":
            {
                // The new version stands beside the old one before the old one gives way.
                var fresh = s.To + ".pcr-new";
                Write(fresh, to => to.Write(s.Content!));
                Directory.CreateDirectory(Path.GetDirectoryName(s.From!)!);
                try { File.Move(s.To, s.From!); File.Move(fresh, s.To); }
                catch { if (!File.Exists(s.To) && File.Exists(s.From)) File.Move(s.From!, s.To); File.Delete(fresh); throw; }
                break;
            }
            case "move": Shift(s.From!, s.To); break;
            case "trash": Directory.CreateDirectory(Path.GetDirectoryName(s.To)!); Shift(s.From!, s.To); break;
            default: throw new RefusedException("Unknown step.");
        }
    }

    /// <summary>A new file stands there whole, or not at all: a full disk must not leave half of one behind.</summary>
    private static void Write(string path, Action<FileStream> fill)
    {
        var to = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0);
        try { using (to) { fill(to); to.Flush(true); } }
        catch { File.Delete(path); throw; }
    }

    private static void Shift(string from, string to) { if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to, overwrite: false); }

    /// <summary>Goes back step by step, the last one first. What somebody changed since then is left alone and named.</summary>
    public (int Undone, IReadOnlyList<string> Left) Undo(string id)
    {
        if (id.Length is < 10 or > 40 || !id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-')) throw new RefusedException("There is nothing to undo.");
        var file = Path.Combine(store, id, "journal.json");
        if (AtomicFile.ReadOrNull(file) is not { } b || JsonSerializer.Deserialize(b, GatewayJson.Default.Journal) is not { } j) throw new RefusedException("There is nothing to undo any more.");
        if (j.State is "undone" or "nothing") throw new RefusedException("That was undone already.");
        var left = new List<string>();
        var rest = j.Done.ToList();
        var undone = 0;
        for (var i = j.Done.Count - 1; i >= 0; i--)
        {
            var s = j.Done[i];
            try
            {
                Back(s, id, i);
                undone++;
                rest.Remove(s);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or RefusedException) { left.Add($"{s.To}: {(e is RefusedException ? e.Message : "Windows does not allow it just now.")}"); }
            // If this cannot be written, the next try finds that this step was taken back already.
            try { AtomicFile.Write(file, JsonSerializer.SerializeToUtf8Bytes(j with { State = rest.Count == 0 ? "undone" : "partly undone", Done = [.. rest] }, GatewayJson.Default.Journal)); } catch (IOException) { }
        }
        // It was ended before its first step.
        if (j.Done.Count == 0) AtomicFile.Write(file, JsonSerializer.SerializeToUtf8Bytes(j with { State = "undone" }, GatewayJson.Default.Journal));
        return (undone, left);
    }

    private void Back(Change s, string id, int n)
    {
        string Aside() { var p = Path.Combine(store, id, "after", $"{n}", Path.GetFileName(s.To)); Directory.CreateDirectory(Path.GetDirectoryName(p)!); return p; }
        // Left over when the power went between writing a new version and putting it in its place.
        if (s.Op == "replace" && File.Exists(s.To + ".pcr-new")) File.Move(s.To + ".pcr-new", Aside() + ".pcr-new", overwrite: true);
        switch (s.Op)
        {
            // It was written down, but the program ended before it happened: there is nothing to take back.
            case var _ when !Happened(s) && (s.From is null || Path.Exists(s.From) || s.Op == "replace" && File.Exists(s.To)): return;
            case "folder":
                if (Directory.EnumerateFileSystemEntries(s.To).Any()) throw new RefusedException("The folder is not empty any more, so it stays.");
                Directory.Delete(s.To);
                break;
            case "new":
                if (s.Print is not null && Print(s.To) != s.Print && s.Source is null) throw new RefusedException("It was changed since then, so it stays.");
                File.Move(s.To, Aside());
                break;
            case "replace":
                if (!File.Exists(s.To)) { File.Move(s.From!, s.To); break; }
                if (Print(s.To) != s.Print) throw new RefusedException("It was changed since then, so the new version stays. The old one is kept as well.");
                File.Move(s.To, Aside());
                File.Move(s.From!, s.To);
                break;
            case "move" or "trash":
                if (Path.Exists(s.From)) throw new RefusedException($"Something else is at {s.From} now, so it stays where it is.");
                if (rules.WhyNotChanged(s.From!) is { } why) throw new RefusedException(why);
                Directory.CreateDirectory(Path.GetDirectoryName(s.From!)!);
                Shift(s.To, s.From!);
                break;
            default: throw new RefusedException("Unknown step.");
        }
    }

    /// <summary>After thirty days a kept thing goes to the Windows recycle bin, where the owner decides. We never erase anything of his.</summary>
    public void TidyUp(Action<string> toRecycleBin)
    {
        if (!Directory.Exists(store)) return;
        foreach (var d in new DirectoryInfo(store).EnumerateDirectories().Where(d => time.GetUtcNow() - d.LastWriteTimeUtc > TimeSpan.FromDays(30)).ToList())
        {
            foreach (var kept in d.EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.Name != "journal.json" || f.Directory!.FullName != d.FullName).ToList()) toRecycleBin(kept.FullName);
            if (!d.EnumerateFiles("*", SearchOption.AllDirectories).Any(f => f.Name != "journal.json")) d.Delete(recursive: true);
        }
    }
}

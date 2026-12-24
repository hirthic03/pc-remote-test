using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>Which folders the AI may look into and change. Written by the installer, and only an administrator can change it.</summary>
public sealed record FolderRules
{
    /// <summary>Short names the owner uses, such as "documents", and where they are.</summary>
    [JsonPropertyName("names")] public Dictionary<string, string> Names { get; set; } = [];
    [JsonPropertyName("look")] public string[] Look { get; set; } = [];
    [JsonPropertyName("change")] public string[] Change { get; set; } = [];
    /// <summary>May be read, but never changed, moved or deleted, whatever is asked.</summary>
    [JsonPropertyName("keep")] public string[] Keep { get; set; } = [];
    /// <summary>May not even be looked at.</summary>
    [JsonPropertyName("closed")] public string[] Closed { get; set; } = [];
}

/// <summary>A reason why something is not done, in words for the owner and the model.</summary>
public sealed class RefusedException(string message) : Exception(message)
{
    /// <summary>What was named is not there at all. Nothing is closed.</summary>
    public bool NotThere { get; init; }
}

/// <summary>
/// Decides about every path before it is touched. The question is always where a path really leads: links, short names and ".." are followed first.
/// What looks like a password, a key or a sealed file is closed here in code, so no setting can open it.
/// </summary>
public sealed partial class PathRules
{
    private static readonly StringComparison Same = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly HashSet<string> ClosedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppData", "Application Data", "Local Settings", "Cookies", "$Recycle.Bin", "System Volume Information", "Recovery", "ProgramData", "Windows",
        ".ssh", ".gnupg", ".aws", ".azure", ".kube", ".docker", ".codex", ".claude", ".config", ".git", ".ollama", ".gem", ".nuget", ".cargo", ".m2",
    };

    // Programs keep keys and passwords under names like these. The sealed files of the Night exams are here too, anything of the owner's employer, and the records of his app Night HQ, which has a lock of its own.
    [GeneratedRegex("""
        ^\.env($|[.\-_]) | \.(env|pem|key|pfx|p12|ppk|kdbx?|jks|keystore|rdp|ovpn|gpg|asc|agekey|psafe3|1pux|opvault|dat\.bak)$ | ^id_(rsa|dsa|ecdsa|ed25519) | ^\.(netrc|npmrc|pypirc|git-credentials|pgpass|htpasswd)$ | ^_netrc$
        | passw(or)?d | ^pwd | api[\-_ ]?key | secret(?!ar) | credential | (^|[^a-z])tokens?([^a-z]|$) | recovery[\-_ ]?(code|key|phrase) | seed[\-_ ]?phrase | (^|[^a-z])wallet([^a-z]|$) | bitlocker | ^ntuser\.
        | frozen | hold-?out | sealed[\-_ ]?(exam|set|paper|file|test) | split[\-_ ]?record | (^|[^a-z0-9])(acme1|acmx)([^a-z0-9]|$) | ^night[\ \-_]?hq($|[^a-z0-9])
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex ClosedName();
    /// <summary>Would a file with such a name be closed to the AI? "seed phrase" are two words and one name.</summary>
    public static bool SoundsClosed(string words) => NamesClosedFile(words) || ClosedName().IsMatch(words);
    /// <summary>Does the title of a window name a file that is closed to the AI?</summary>
    public static bool NamesClosedFile(string title) => title.Split(['\\', '/', '*', '|', '"', '[', ']', '(', ')', ' '], StringSplitOptions.RemoveEmptyEntries).Any(p => ClosedName().IsMatch(p));

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])($|\.)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();

    /// <summary>Folders of the Night and Buddy work are recognised by name too, so that a new one is safe from its first day.</summary>
    [GeneratedRegex("^(night|buddy)[-_]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeepName();

    private readonly FolderRules _rules;
    private readonly string[] _look, _change, _keep, _closed;

    public PathRules(FolderRules rules)
    {
        _rules = rules;
        // The roots themselves may be links too (OneDrive, a second drive), so they are followed once here.
        (_look, _change, _keep, _closed) = (Real(rules.Look), Real(rules.Change), Real(rules.Keep), Real(rules.Closed));
    }

    public static PathRules Load(AppPaths paths)
    {
        if (AtomicFile.ReadOrNull(paths.FolderRules) is not { } b) return new PathRules(new FolderRules());
        try { return new PathRules(JsonSerializer.Deserialize(b, GatewayJson.Default.FolderRules) ?? new FolderRules()); }
        catch (JsonException) { return new PathRules(new FolderRules()); }
    }

    public IReadOnlyList<string> LookRoots => _look;
    /// <summary>The places named by the owner, for searches without a folder.</summary>
    public IReadOnlyDictionary<string, string> Names => _rules.Names;

    private static string[] Real(string[] roots) => [.. roots.Where(Path.IsPathFullyQualified).Select(r => Follow(Path.GetFullPath(r))).Select(Trim)];
    private static string Trim(string p) => p.Length > 3 ? p.TrimEnd('\\', '/') : p;

    /// <summary>Finds what the owner or the model means: a full path, a short name ("documents"), or something below one of them.</summary>
    public string Resolve(string said)
    {
        var text = said.Trim().Trim('"', '\'', '`').Trim();
        if (text.Length == 0) throw new RefusedException("No file or folder was named.");
        if (text.Length > 1000 || text.Any(char.IsControl)) throw new RefusedException("That is not a path.");
        if (text.StartsWith("\\\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal)) throw new RefusedException("Places on other computers and devices are closed to the AI.");
        if (text.IndexOfAny(['*', '?', '<', '>', '|']) >= 0) throw new RefusedException("A path cannot hold any of * ? < > |. Search with find_files instead.");
        if (text == "~" || text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith("~\\", StringComparison.Ordinal)) text = _look.FirstOrDefault() + text[1..];
        if (!Path.IsPathFullyQualified(text))
        {
            // "Documents\offers" or just "offers.docx": the first part may be a short name, else it is looked for below the named places.
            var parts = text.Split('\\', '/');
            text = _rules.Names.TryGetValue(parts[0].ToLowerInvariant(), out var root) ? Path.Combine([root, .. parts[1..]])
                : _look.Select(r => Path.Combine(r, text)).Concat(_rules.Names.Values.Select(r => Path.Combine(r, text))).Select(p => OperatingSystem.IsWindows() ? p : InHisLetters(p)).FirstOrDefault(p => File.Exists(p) || Directory.Exists(p))
                ?? throw new RefusedException($"\"{Cut(said)}\" was not found. Use find_files to look for it.") { NotThere = true };
        }
        if (OperatingSystem.IsWindows())
        {
            // A second colon opens a hidden part of a file. A dot or space at the end is dropped by Windows, so the name would not be the one that was checked.
            if (text.IndexOf(':', 2) >= 0) throw new RefusedException("That is not a path.");
            if (text.Split('\\', '/').Any(p => p is not ("." or "..") && (p.EndsWith('.') || p.EndsWith(' ')) || DeviceName().IsMatch(p))) throw new RefusedException("That name is not allowed.");
        }
        return Trim(Follow(Path.GetFullPath(OperatingSystem.IsWindows() ? text : InHisLetters(text))));
    }

    /// <summary>Windows does not care for "Archive" or "archive". The tests run on a system that does, and must not be stricter than his PC.</summary>
    private static string InHisLetters(string path)
    {
        if (Path.Exists(path)) return path;
        var at = "/";
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(at, part);
            if (!Path.Exists(next)) try { next = Directory.EnumerateFileSystemEntries(at).FirstOrDefault(e => Path.GetFileName(e).Equals(part, StringComparison.OrdinalIgnoreCase)) ?? next; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Then it stays as it was written. */ }
            at = next;
        }
        return at;
    }

    /// <summary>Null when the AI may look at it, else the reason. The path must be a real one, see <see cref="Resolve"/>.</summary>
    public string? WhyClosed(string real)
    {
        if (!_look.Any(r => Below(real, r))) return $"\"{Cut(real)}\" is outside the folders the AI may look into.";
        if (_closed.Any(r => Below(real, r))) return "That folder is closed to the AI.";
        var root = _look.Where(r => Below(real, r)).MaxBy(r => r.Length)!;
        foreach (var part in real[root.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (ClosedFolders.Contains(part)) return $"The folder \"{part}\" is closed to the AI, because programs keep private things there.";
            if (ClosedName().IsMatch(part)) return $"\"{Cut(part)}\" is closed to the AI, because its name looks like something secret or sealed.";
        }
        return null;
    }

    /// <summary>Null when the AI may change it, else the reason.</summary>
    /// <param name="into">Something new is only put into it, so what is in it already stays untouched.</param>
    public string? WhyNotChanged(string real, bool into = false)
    {
        if (WhyClosed(real) is { } why) return why;
        var folders = (Directory.Exists(real) ? real : Path.GetDirectoryName(real) ?? real).Split('\\', '/');
        if (_keep.Any(r => Below(real, r)) || folders.Any(f => KeepName().IsMatch(f))) return "That belongs to the Night and Buddy work. The AI may read it but never change it.";
        // The other way round as well: moving or deleting a folder takes everything in it along.
        if (!into && _keep.Any(r => Below(r, real))) return "A folder inside it belongs to the Night and Buddy work, which the AI may never change.";
        if (!_change.Any(r => Below(real, r))) return $"\"{Cut(real)}\" is outside the folders the AI may change.";
        return !into && (_change.Any(r => real.Equals(r, Same)) || _rules.Names.Values.Any(n => real.Equals(Trim(n), Same))) ? "The main folders themselves stay where they are." : null;
    }

    public string Look(string said) { var p = Resolve(said); return WhyClosed(p) is { } why ? throw new RefusedException(why) : p; }
    public string Alter(string said, bool into = false) { var p = Resolve(said); return WhyNotChanged(p, into) is { } why ? throw new RefusedException(why) : p; }

    public static bool Below(string path, string root) =>
        path.StartsWith(root, Same) && (path.Length == root.Length || root.EndsWith('\\') || root.EndsWith('/') || path[root.Length] is '\\' or '/');

    /// <summary>Opens a file for reading, and checks once more where the opened file really is. Between the first check and this moment it could have been swapped.</summary>
    public FileStream Open(string real)
    {
        var s = new FileStream(real, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        try
        {
            if (RealNameOf(s.SafeFileHandle) is { } now && WhyClosed(now) is { } why) throw new RefusedException(why);
            return s;
        }
        catch { s.Dispose(); throw; }
    }

    private static string? RealNameOf(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows()) return new FileInfo($"/proc/self/fd/{handle.DangerousGetHandle()}").LinkTarget;
        var buffer = new char[4096];
        var n = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        if (n == 0 || n >= buffer.Length) throw new RefusedException("Windows does not say where that file really is.");
        var name = new string(buffer, 0, (int)n);
        return name.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + name[8..] : name.StartsWith(@"\\?\", StringComparison.Ordinal) ? name[4..] : name;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

    /// <summary>Walks the path from its root and follows every link and short name on the way. What does not exist yet is kept as it is.</summary>
    private static string Follow(string full)
    {
        for (var turns = 0; turns < 40; turns++)
        {
            var root = Path.GetPathRoot(full)!;
            var at = root;
            var parts = full[root.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            var again = false;
            for (var i = 0; i < parts.Length; i++)
            {
                var next = Path.Combine(at, parts[i]);
                FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
                if (info.LinkTarget is { } target)
                {
                    full = Path.GetFullPath(Path.Combine([Path.IsPathFullyQualified(target) ? target : Path.Combine(at, target), .. parts[(i + 1)..]]));
                    again = true;
                    break;
                }
                // PROGRA~1 and the like: the real name is the one that is checked.
                if (OperatingSystem.IsWindows() && parts[i].Contains('~', StringComparison.Ordinal) && info.Exists)
                    next = Path.Combine(at, new DirectoryInfo(at).EnumerateFileSystemInfos(parts[i]).FirstOrDefault()?.Name ?? parts[i]);
                at = next;
            }
            if (!again) return at;
        }
        throw new RefusedException("That path leads round in circles.");
    }

    internal static string Cut(string s) => s.Length <= 120 ? s : new StringBuilder(s, 0, 60, 130).Append('…').Append(s.AsSpan(s.Length - 59)).ToString();
}

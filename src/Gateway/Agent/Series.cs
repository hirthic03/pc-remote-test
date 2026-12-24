using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// "Minutes 7 December 2026" and "Minutes 14 December 2026", "Proposal v2" and "Proposal v3": the same paper once more, and the later one is what holds now.
/// The small model read the older minutes, found an answer there and was content. That the drawings were delayed stood in the newer ones.
/// </summary>
internal static partial class Series
{
    /// <summary>What such papers have in common, and which place this one has among them. Null when its name says neither a day nor a version.</summary>
    public static (string Key, long At)? Of(string path)
    {
        var leaf = path.TrimEnd('/', '\\').Split('/', '\\')[^1];
        var folder = path[..^leaf.Length];
        var (name, kind) = (Path.GetFileNameWithoutExtension(leaf), Path.GetExtension(leaf).ToLowerInvariant());
        var days = FactReader.Of(name.Replace('_', ' ')).Where(f => f.Whole is not null).ToList();
        if (days is [{ Whole: { } day } said] && Rest(name.Replace('_', ' ').Replace(said.Said, " ", StringComparison.Ordinal)) is { } common) return ($"{folder}{common}|day|{kind}", day.DayNumber);
        if (Month().Match(name) is { Success: true } m && Watch.Month(m.Groups["m"].Value) is { } month && Rest(name.Remove(m.Index, m.Length)) is { } monthly) return ($"{folder}{monthly}|month|{kind}", int.Parse(m.Groups["y"].Value, CultureInfo.InvariantCulture) * 12L + month);
        if (Version().Matches(name) is [var v] && Rest(name.Remove(v.Index, v.Length)) is { } versions) return ($"{folder}{versions}|version|{kind}", long.Parse(v.Groups["n"].Value, CultureInfo.InvariantCulture));
        return null;
    }

    /// <summary>The newest paper of the same kind among those that were found, when it is a newer one.</summary>
    /// <param name="question">When he names a day, a version or an older one, he means what he says.</param>
    public static string? Newer(string question, string read, IEnumerable<string> found)
    {
        if (Of(read) is not { } mine || Meant().IsMatch(question) || FactReader.Of(question).Any(f => f.Whole is { } d && mine.At == d.DayNumber) || Leaf(question, read)) return null;
        // "The bill of March": there are bills of April and May as well, and March is meant.
        if (Regex.Matches(question, @"\p{L}{3,}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)).Select(w => Watch.Month(w.Value)).OfType<int>().Any(m => Watch.Month(MonthOf(read)) == m)) return null;
        var best = found.Where(f => !f.Equals(read, StringComparison.OrdinalIgnoreCase)).Select(f => (Path: f, At: Of(f))).Where(f => f.At is { } a && a.Key.Equals(mine.Key, StringComparison.OrdinalIgnoreCase) && a.At > mine.At).OrderByDescending(f => f.At!.Value.At).FirstOrDefault();
        return best.Path;
    }

    private static bool Leaf(string question, string path) => question.Contains(Path.GetFileNameWithoutExtension(path.Split('/', '\\')[^1]), StringComparison.OrdinalIgnoreCase);
    private static string MonthOf(string path) => Regex.Matches(path.Split('/', '\\')[^1], @"\p{L}{3,}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)).Select(w => w.Value).FirstOrDefault(w => Watch.Month(w) is not null) ?? "";
    /// <summary>The words that are left. A name that was nothing but a day has no brothers that could be known by it.</summary>
    private static string? Rest(string name) => string.Join(' ', Words().Matches(name).Select(m => m.Value)).ToUpperInvariant() is { Length: > 2 } r && r.Any(char.IsLetter) ? r : null;

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"[\p{L}\p{M}\d]+")] private static partial Regex Words();
    [GeneratedRegex(@"(?<![\p{L}\d])(?<m>\p{L}{3,9})[ _-]?(?<y>20[1-4]\d)(?!\d)", How)] private static partial Regex Month();
    [GeneratedRegex(@"(?<![\p{L}\d])(?:v|ver|vers|version|versi|rev|revision|r)[ ._-]?(?<n>\d{1,3})(?![\d\p{L}])|\((?<n>\d{1,2})\)$", How)] private static partial Regex Version();
    [GeneratedRegex(@"\b(?:old|older|oldest|first|previous|earlier|original|before|all|every|each|both|version|ver|v\s?\d+|rev\s?\d+|compare\w*|change[ds]?|differ\w*|lama|asal|sebelum|semua|setiap|kedua-dua|versi)\b|பழைய|முந்தைய|அனைத்து", How)] private static partial Regex Meant();
}

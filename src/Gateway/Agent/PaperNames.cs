using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>By which of its words a text speaks of a paper: "Offer Maju Rev 2.docx" is spoken of with "Maju", and not with "offer" alone.</summary>
internal static partial class PaperNames
{
    /// <summary>The words that make this name different from the names of the others.</summary>
    public static IReadOnlyList<string> Own(string path, IEnumerable<string>? others = null)
    {
        var rest = string.Join(' ', (others ?? []).Where(o => !o.Equals(path, StringComparison.OrdinalIgnoreCase)).Select(Leaf));
        return [.. Word().Matches(Leaf(path)).Select(m => m.Value).Where(w => w.Length > 3 && !General().IsMatch(w) && !rest.Contains(w, StringComparison.OrdinalIgnoreCase))];
    }

    public static bool Speaks(string text, string path, IEnumerable<string>? others = null) => Own(path, others) is var own && (own.Count == 0 || own.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Papers that he named and of which the text to be written says nothing at all.</summary>
    public static IReadOnlyList<string> Silent(string text, IReadOnlyList<string> papers) => [.. papers.Where(p => !Speaks(text, p, papers))];

    private static string Leaf(string path) => Path.GetFileNameWithoutExtension(path.TrimEnd('/', '\\').Split('/', '\\')[^1]);
    [GeneratedRegex(@"[\p{L}\p{M}]+")] private static partial Regex Word();
    [GeneratedRegex(@"^(?:offers?|quotations?|quotes?|letters?|surat|tawaran|invoices?|bills?|files?|copy|final|draft|version|january|february|march|april|june|july|august|september|october|november|december|disember|januari|februari|ogos|oktober)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex General();
}

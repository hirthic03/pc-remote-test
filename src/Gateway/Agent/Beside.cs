using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>"Next to the 2026 one", "in the same folder as the old offer": what he names there says where the new thing belongs.</summary>
/// <param name="What">"the 2026 one"</param>
internal sealed partial record Beside(string What)
{
    public static Beside? Of(string order) => Next().Matches(order) is [var m] ? new(m.Groups["x"].Value.Trim(' ', ',', '.', '!', '?')) : null;

    /// <summary>What the other thing may be called, the likeliest first. Next to "Invoices 2027", "the 2026 one" is "Invoices 2026" or "2026".</summary>
    public IEnumerable<string> Names(string made)
    {
        var bare = Small().Replace(What, " ").Trim(' ', '"', '“', '”', '\'');
        bare = Spaces().Replace(bare, " ");
        if (bare.Length == 0) yield break;
        if (Year().IsMatch(bare) && Year().IsMatch(made)) yield return Year().Replace(made, bare);
        yield return bare;
    }

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(?:next\s+to|beside|alongside|(?:in|into)\s+the\s+same\s+(?:folder|place)\s+(?:as|like)|di\s+sebelah|bersebelahan(?:\s+dengan)?|di\s+tempat\s+yang\s+sama\s+dengan)\s+(?<x>[^,;?!\n]{2,80}?)(?=\s*(?:$|[,;?!\n]|\.(?:\s|$)|\s(?:and|then|with|dan|dengan|called|named)\b))", How)] private static partial Regex Next();
    [GeneratedRegex(@"\b(?:the|my|our|old|existing|other|one|ones|folder|file|directory|that|this|of|from|for|yang|folder|fail|itu|lama)\b", How)] private static partial Regex Small();
    [GeneratedRegex(@"\b(?:19|20)\d{2}\b")] private static partial Regex Year();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}

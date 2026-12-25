using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>He wants something written, and what is to be written stands in his files: "with the due date of the invoices", "each recipe and what it contains". A letter that the AI is to think up itself is something else.</summary>
internal static partial class Sourced
{
    public static bool Is(string order)
    {
        if ((Wishes.Of(order) & Wish.Write) == 0) return false;
        var free = Orders.Mask(order);
        foreach (var n in Watch.Names(order).Where(Path.HasExtension)) free = free.Replace(n, " ", StringComparison.OrdinalIgnoreCase);
        free = Place().Replace(free, " ");
        // "Pipe costs 88.40 and sand costs 45": then he has said himself what is to stand there.
        if (!Each().IsMatch(free) && FactReader.Of(free).Count(f => f.Amount is not null) >= 2) return false;
        return Source().IsMatch(free);
    }
    /// <summary>Out of each of them, and not out of one paper.</summary>
    public static bool OfEach(string order) => Each().IsMatch(Orders.Mask(order));

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(?:in|on|to|into|under|inside|onto|ke|di|dalam|pada)\s+(?:(?:my|the|a|an|new|same|folder)\s+)*(?:desktop|documents?|downloads?|pictures?|music|videos?|folder|pc|computer|laptop|(?:text|word|excel|csv|pdf)\s+file|file|list|table|sheet|spreadsheet)\b(?:[/\\][^\s,;]*)*(?:\s+folder)?", How)] private static partial Regex Place();
    private const string None = @"(?!(?:text|words?|title|name|headings?|headers?|headline|columns?|rows?|cells?|sheets?|numbers?|password|colou?rs?|font|size|logo|content|contents|following|line|lines|sentence|subject|same|file|folder|end|top|bottom|style|form|format|english|malay|tamil|morning|afternoon|evening|day|week|month|year)\b)";
    [GeneratedRegex(@"\b(?:from|of|in|out\s+of|using|based\s+on|according\s+to|with)\s+(?:(?:all|each|every|both|the|my|our|these|those|his|her|their)\s+)+" + None + @"\p{L}{3,}|\b(?:each|every|all|both)\s+(?:(?:of|the|my|our)\s+)*" + None + @"\p{L}{3,}|\b(?:everyone|everybody|everything|anyone|those)\s+(?:who|that|which|with|from|in)\b|\bwhat\b[^.;\n]{0,40}\b(?:says?|contains?|stands?|holds?)\b|\b(?:daripada|dari|bagi|setiap|semua)\s+(?!fail\b|folder\b)\p{L}{3,}", How)] private static partial Regex Source();
    [GeneratedRegex(@"\b(?:each|every|all|both|setiap|semua|kedua-dua)\b|அனைத்து|ஒவ்வொரு|எல்லா", How)] private static partial Regex Each();
}

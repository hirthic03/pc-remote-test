using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// Before the answer, the AI writes one line for itself: the facts that the question needs, and each step of a sum. Measured on 25 December 2026 with the 4B and nine questions that it had answered wrongly: with notes, six were right.
/// "Aina pays RM 120, and the letter adds RM 10 from January: 130" is a step that it cannot take while it is already writing the answer.
/// </summary>
internal static partial class Notes
{
    public const string Shape = "root ::= [A-Za-z] [^\\n\\x00]{8,620}";
    public const string Ask = """
        Before you answer him, write notes for yourself: one line in English, at most 70 words. Name each fact that his question needs and the paper it stands in, what one paper changes in another, and each step of a sum as a calculation with its result, such as 3 * 40 = 120. He may ask for more than one thing: note something for each part. What the PC has worked out is right, so take it over as it is. If something that he asks for stands nowhere in the results, note that. Write no answer yet.
        """;

    /// <summary>The notes with every sum in them worked out again, and the sums whose numbers have all been read.</summary>
    public static (string Text, IReadOnlyList<string> Sums) Right(string notes, Func<string, bool> grounded)
    {
        var sums = new List<string>();
        var wrong = new List<(int At, string Coin, string No, decimal Said, string Yes)>();
        foreach (var m in Equation().Matches(notes).Concat(Behind().Matches(notes)))
        {
            // "Due 2026-12-20 = in five days" is no sum.
            if (FactReader.Of(m.Groups["e"].Value.Trim()).Any(f => f.Kind == "date")) continue;
            var way = Clean(m.Groups["e"].Value);
            if (Calculator.Work(way) is not { } right || Tables.Of(m.Groups["r"].Value.TrimEnd('.', ',')) is not { } said) continue;
            // 33.33 for a third is right enough.
            var close = Math.Abs(Math.Abs(right) - Math.Abs(said)) <= Math.Max(0.006m, Math.Abs(right) * 0.0005m);
            if (!close) wrong.Add((m.Groups["r"].Index, Bare().Match(m.Groups["r"].Value) is { } b ? m.Groups["r"].Value[..b.Index] : "", Bare().Match(m.Groups["r"].Value).Value.TrimEnd('.', ','), said, Calculator.Number(Math.Round(right, 2, MidpointRounding.AwayFromZero))));
            if (grounded(way)) sums.Add(Calculator.Show(way, Math.Round(right, 2, MidpointRounding.AwayFromZero)));
        }
        // First behind the sums themselves, from the last to the first, so that the places stay right.
        foreach (var w in wrong.DistinctBy(w => w.At).OrderByDescending(w => w.At)) notes = string.Concat(notes.AsSpan(0, w.At), w.Coin, w.Yes, notes.AsSpan(w.At + w.Coin.Length + w.No.Length));
        // And where the wrong result is said again. A small number may be a day or a count of its own: "3 * 6 = 20, due on 20 December".
        foreach (var w in wrong.Where(w => Math.Abs(w.Said) >= 32).DistinctBy(w => w.No)) notes = Regex.Replace(notes, $@"(?<![\d.,/-]){Regex.Escape(w.No)}(?![\d/-]|[.,]\d)", w.Yes, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return (Tame(notes), [.. sums.Distinct().Take(8)]);
    }

    /// <summary>Said to the AI with the question for the answer.</summary>
    public static string Hint(string notes) => notes.Length == 0 ? "" : $"\nYour own notes on it, which he does not see: {notes}\nGive him the answer that follows from them and from the results, for every part of his question. Say nothing about notes.";

    private static string Clean(string way) => Words().Replace(Coin().Replace(way, ""), "").Replace(",", "", StringComparison.Ordinal).Replace('×', '*').Replace('x', '*').Replace('X', '*').Replace('÷', '/').Replace('−', '-').Replace('–', '-').Trim();
    /// <summary>These words may have come out of a file, so nothing of them can end the brackets they stand in.</summary>
    private static string Tame(string s) => new string([.. s.Select(c => c is '\n' or '\r' or '\t' ? ' ' : c).Where(c => char.IsLetterOrDigit(c) || " -.,&/:%+=()*×÷'’;?".Contains(c, StringComparison.Ordinal) || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)]).Trim();

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Number = @"(?:(?:RM|MYR|USD|SGD|\$|€)\s?)?\d[\d,]*(?:\.\d+)?";
    /// <summary>"6 nights * RM 180": the word behind a number changes nothing.</summary>
    private const string Thing = @"(?:\s\p{L}{3,12})?";
    private const string Way = @"(?<![\d.,/-])(?<e>" + Number + Thing + @"(?:\s*[-+*/×xX÷−–]\s*" + Number + Thing + @")+)";
    [GeneratedRegex(Way + @"\s*=\s*(?<r>" + Number + ")", How)] private static partial Regex Equation();
    /// <summary>"October total is 6685 (1900+3290+410+185)"</summary>
    [GeneratedRegex(@"(?<![\d.,])(?<r>" + Number + @")\s*\(\s*(?<e>" + Number + @"(?:\s*[+*×xX÷]\s*" + Number + @")+)\s*\)", How)] private static partial Regex Behind();
    [GeneratedRegex(@"(?:RM|MYR|USD|SGD|\$|€)\s?", How)] private static partial Regex Coin();
    [GeneratedRegex(@"\d[\d,]*(?:\.\d+)?")] private static partial Regex Bare();
    [GeneratedRegex(@"\p{L}{3,}")] private static partial Regex Words();
}

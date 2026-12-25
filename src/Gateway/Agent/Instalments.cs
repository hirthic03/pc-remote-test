using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// "I have borrowed RM 3,000, and pay back RM 250 on the 1st of every month, beginning on 1 September 2026." How much is open today, and when is the last payment? The small model counted one payment too few, and gave a day in January.
/// </summary>
/// <param name="From">The paper it stands in.</param>
/// <param name="Text">What code has worked out, in words.</param>
/// <param name="Open">What is still open today, when every payment was made.</param>
/// <param name="Last">The day of the last payment.</param>
internal sealed partial record Instalments(string From, string Text, decimal Open, DateOnly Last)
{
    public static Instalments? Of(string question, IEnumerable<(string From, string Text)> read, DateOnly today)
    {
        if (!Asks().IsMatch(question)) return null;
        Instalments? found = null;
        foreach (var (from, text) in read.Where(r => r.From != Proof.WorkedOut))
        {
            // With interest it is no plain sum.
            if (Interest().IsMatch(text)) continue;
            var whole = Loan().Matches(text).Select(m => Number(m.Groups["n"].Value)).Distinct().ToList();
            var parts = Monthly().Matches(text).ToList();
            if (parts.Select(m => Number(m.Groups["n"].Value)).Distinct().ToList() is not [{ } each] || each <= 0) continue;
            whole.Remove(each);
            if (whole is not [{ } all] || all <= each || all / each > 600) continue;
            // The first payment: in the same sentence, else wherever it says when that begins.
            var line = parts[0].Value.Length > 0 ? Line(text, parts[0].Index) : "";
            if ((First(line) ?? First(text)) is not { } start) continue;
            var number = (int)Math.Ceiling(all / each);
            var due = Enumerable.Range(0, number).Count(i => start.AddMonths(i) <= today);
            var (open, last) = (Math.Max(0, all - due * each), start.AddMonths(number - 1));
            var one = new Instalments(from, $"{Say(each)} every month from {Day(start)}: until today, {Day(today)}, {due} payment{(due == 1 ? "" : "s")} {(due == 1 ? "was" : "were")} due, together {Say(due * each)}. If all of them were paid, {Say(all)} - {Say(due * each)} = {Say(open)} is still open. The last one, number {number}, is on {Day(last)} ({from})", open, last) { Question = question };
            // Two loans: which one he means is for the model to say.
            if (found is not null) return null;
            found = one;
        }
        return found;
    }
    public string Question { get; private init; } = "";

    /// <summary>He asks how much or until when, and the answer gives something else.</summary>
    public string? Fault(string answer)
    {
        var facts = FactReader.Of(answer);
        if (HowMuch().IsMatch(Question) && !facts.Any(f => f.Amount == Open) && !(Open == 0 && Nothing().IsMatch(answer))) return $"{Text}. So {Say(Open)} is still open today. Give that number.";
        if (When().IsMatch(Question) && !facts.Any(f => f.Kind == "date" && f.Month == Last.Month && (f.Year is null || f.Year == Last.Year) && (f.Day is null || f.Day == Last.Day))) return $"{Text}. So everything is paid back on {Day(Last)}. Give that date.";
        return null;
    }

    private static string Line(string text, int at) => text[(text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1)..].Split('\n')[0];
    private static DateOnly? First(string text) => Begins().Matches(text).Select(m => FactReader.Of(m.Groups["rest"].Value).FirstOrDefault(f => f.Kind == "date" && f.Whole is not null) is { } d && m.Groups["rest"].Value.IndexOf(d.Said, StringComparison.Ordinal) is >= 0 and <= 4 ? d.Whole : null).OfType<DateOnly>().Distinct().ToList() is [var one] ? one : null;
    private static decimal Number(string s) => decimal.TryParse(s.Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) ? d : 0;
    private static string Say(decimal d) => $"RM {Calculator.Number(d)}";
    private static string Day(DateOnly d) => d.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Money = @"(?:RM|MYR)\s?(?<n>\d[\d,]*(?:\.\d+)?)";
    [GeneratedRegex(@"\b(?:owes?|owed|owing|left|remain\w*|balance|outstanding|still\s+(?:open|to\s+pay)|pa(?:y|id)\s*(?:it\s+)?back|repa(?:y|id)\w*|pa(?:y|id)\s+off|debt|loan|instal\w*|hutang|baki|pinjam\w*|ansuran|selesai|langsai)\b|கடன்", How)] private static partial Regex Asks();
    [GeneratedRegex(@"\b(?:how\s+much|what\s+(?:is|does)|berapa)\b|எவ்வளவு", How)] private static partial Regex HowMuch();
    [GeneratedRegex(@"\b(?:when|until\s+when|by\s+when|how\s+long|bila|sampai\s+bila)\b|எப்போது", How)] private static partial Regex When();
    [GeneratedRegex(@"\b(?:nothing|all\s+(?:is|was|has\s+been)\s+paid|paid\s+(?:back\s+)?(?:in\s+full|everything)|tiada|habis\s+dibayar)\b", How)] private static partial Regex Nothing();
    [GeneratedRegex(@"\b(?:interest|per\s?cent|faedah|kadar\s+keuntungan|profit\s+rate)\b|%", How)] private static partial Regex Interest();
    [GeneratedRegex(@"\b(?:borrow\w*|loan(?:ed)?|lent|lend|pinjam\w*|hutang|advance[sd]?|pendahuluan)\b[^\n;]{0,70}?" + Money, How)] private static partial Regex Loan();
    [GeneratedRegex(Money + @"(?=(?:(?!RM|MYR|\.\s)[^\n;]){0,60}?\b(?:(?:every|each|per|a)\s+month|monthly|sebulan|setiap\s+bulan|tiap-tiap\s+bulan)\b)|\b(?:every\s+month|each\s+month|monthly|setiap\s+bulan|ansuran\s+bulanan)\b[^\n;]{0,40}?" + Money, How)] private static partial Regex Monthly();
    [GeneratedRegex(@"\b(?:beginning|starting|begins?|starts?|commencing|from|first\s+(?:payment|instal\w+)(?:\s+(?:is\s+)?(?:due|on))?|bermula|mulai|bayaran\s+pertama)\s+(?:on\s+|from\s+|with\s+|pada\s+|dari\s+|is\s+)?(?<rest>[^\n;]{6,30})", How)] private static partial Regex Begins();
}

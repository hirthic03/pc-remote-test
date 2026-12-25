using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// "What do we get for the booking of Marco after the commission?" The booking stands in one paper, the 15 percent in another one. Once the small model gave the right sum, and once only the percent. So code takes it off.
/// </summary>
internal sealed partial record Taken(string Text, decimal Result)
{
    public static Taken? Of(string question, RowsMeant? row, IEnumerable<(string From, string Text)> read)
    {
        if (row?.Price is not { } price || After().Match(question) is not { Success: true } m) return null;
        var word = m.Groups["w"].Value;
        var kind = Kinds.FirstOrDefault(k => k.IsMatch(word));
        // The percent has to stand beside that word, and in all that was read there may be only one.
        var found = read.Where(r => r.From != Proof.WorkedOut).SelectMany(r => Percent().Matches(r.Text).Where(p => (kind ?? Off()).IsMatch(Around(r.Text, p))).Select(p => (r.From, Rate: decimal.Parse(p.Groups["n"].Value, CultureInfo.InvariantCulture)))).DistinctBy(x => x.Rate).ToList();
        if (found is not [var (from, rate)] || rate is <= 0 or >= 100) return null;
        var off = Math.Round(price * rate / 100, 2, MidpointRounding.AwayFromZero);
        return new($"RM {Calculator.Number(price)} less {rate.ToString("0.##", CultureInfo.InvariantCulture)} percent {(word.Length > 0 ? word.ToLowerInvariant() + " " : "")}(RM {Calculator.Number(off)}) = RM {Calculator.Number(price - off)} ({from})", price - off) { Question = question };
    }
    public string Question { get; private init; } = "";
    public string? Fault(string answer) => HowMuch().IsMatch(Question) && FactReader.Of(answer).All(f => f.Amount != Result) ? $"The PC has worked it out: {Text}. The answer has to give RM {Calculator.Number(Result)}." : null;

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex[] Kinds = [new(@"\b(?:commission|komisen)\b", How), new(@"\b(?:discount|diskaun|potongan|rebate)\b", How), new(@"\b(?:fees?|charges?|caj|yuran)\b", How), new(@"\b(?:deductions?)\b", How)];
    [GeneratedRegex(@"\b(?:after|without|less|minus|net\s+of|selepas|tolak|tanpa)\s+(?:(?:the|their|his|her|its|taking\s+off)\s+)*(?:\p{L}+\s+)?(?<w>commission|komisen|discount|diskaun|potongan|rebate|fees?|charges?|caj|deductions?)\b", How)] private static partial Regex After();
    /// <summary>With the words of the same sentence before and behind it.</summary>
    private static string Around(string text, Match p) => Ends().Split(text[Math.Max(0, p.Index - 60)..p.Index])[^1] + " " + Ends().Split(text[(p.Index + p.Length)..Math.Min(text.Length, p.Index + p.Length + 60)])[0];
    [GeneratedRegex(@"\n|;|\.\s")] private static partial Regex Ends();
    [GeneratedRegex(@"(?<![\d.,])(?<n>\d{1,2}(?:\.\d{1,2})?)\s*(?:%|per\s?cent|peratus)", How)] private static partial Regex Percent();
    [GeneratedRegex(@"\b(?:gets?|takes?|keeps?|deduct\w*|commission|discount|fee|komisen|potongan|diskaun)\b", How)] private static partial Regex Off();
    [GeneratedRegex(@"\b(?:how\s+much|what|berapa|apa)\b|எவ்வளவு", How)] private static partial Regex HowMuch();
}

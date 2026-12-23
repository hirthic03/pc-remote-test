using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>What code has worked out for a question before the answer is written: who is first, what a sum gives, how far a day is from today.</summary>
/// <param name="Sum">The calculation with its result, as it is shown.</param>
/// <param name="Deeds">What was really done.</param>
internal sealed record Reckoned(Ranking? Order, string? Sum, decimal? Result, IReadOnlyList<string> Calendar, Deeds Deeds)
{
    /// <summary>"10% cheaper than in their offer": the same percent of every price that was read, worked out by code. The small model once made 160,050 of 184,500.</summary>
    public IReadOnlyList<string> Shares { get; init; } = [];
    /// <summary>"Which reports between 1 and 12 are still there?": counted by code out of the names. The small model named the 7 and the 12 and forgot the 11.</summary>
    public Counted? Range { get; init; }
    /// <summary>What the tables that were read give, added up by code.</summary>
    public IReadOnlyList<string> Tables { get; init; } = [];
    /// <summary>He asks for two things at once. Then one sum is not the whole answer, and nobody knows to which of the two it belongs.</summary>
    public bool Several { get; init; }
    public string SharesHint => Shares.Count == 0 ? "" : $" The PC has worked out the percent for every price that was read: {string.Join("; ", Shares)}. Take the one that he asks for, and work out no other.";
    public static readonly Reckoned Nothing = new(null, null, null, [], Deeds.None);

    /// <summary>Said to the model before it answers.</summary>
    public string Hint => (Order is null ? "" : $" The PC has compared the values, and this is right: {Order.Text}.") + (Sum is null ? "" : Several ? $" The PC has worked this out: {Sum}. Say exactly what it is the result of." : $" The PC has worked it out, and this is right: {Sum}. Give that result.")
        + (Tables.Count == 0 ? "" : " " + Sums.Hint(Tables))
        + (Range is null ? "" : $" {Range.Text} Name exactly these.") + SharesHint + (Calendar.Count == 0 ? "" : " The calendar says: " + string.Join(' ', Calendar)) + Deeds.Hint;
    /// <summary>What proves an answer beside the files. A sum may be rounded in an answer.</summary>
    public IEnumerable<Quote> Proofs => [.. Order is null ? Array.Empty<Quote>() : [new Quote(Proof.WorkedOut, Order.Text)], .. Sum is null ? Array.Empty<Quote>() : [new Quote(Proof.WorkedOut, Sum, Rounded: true, Result: true)], .. Shares.Select(s => new Quote(Proof.WorkedOut, s, Rounded: true, Result: true)), .. Calendar.Select(c => new Quote(Proof.WorkedOut, c, Result: true))];

    /// <summary>What an answer has wrong, said to the model. Null when it fits what code found.</summary>
    public string? Fault(string answer) => Deeds.Fault(answer) ?? Order?.Fault(answer) ?? (Range is { } r && !r.Told(answer) ? $"The answer does not name them all. {r.Text}" : null) ?? (GivesResult(answer) ? null : $"The PC has worked it out: {Sum}. The answer has to give that result.");
    /// <summary>The same, said to the owner.</summary>
    public string? Told(string answer) => Order?.Fault(answer) is not null ? $"the PC compared the values, {Order.Text}" : Range is { } r && !r.Told(answer) ? $"the PC counted the names. {r.Text}" : GivesResult(answer) ? null : $"the PC worked it out, {Sum}";

    private bool GivesResult(string answer) => Several || Result is not { } r || FactReader.Of(answer).Any(f => f.StandsIn(Fact.Number(r.ToString("0.############", CultureInfo.InvariantCulture), ""), rounded: true));
}

/// <summary>Things with a number in their name, within the numbers that he asked about.</summary>
internal sealed partial record Counted(long From, long To, IReadOnlyList<(long N, string Name)> There)
{
    public string Text => There.Count == 0 ? $"The PC has looked at the names: there is none between {From} and {To}." : $"The PC has looked at the names: between {From} and {To} there are exactly {There.Count}: {string.Join(", ", There.Take(60).Select(t => t.Name))}.";
    /// <summary>Every one of them is named, alone or as a part of "8 to 12".</summary>
    public bool Told(string answer)
    {
        if (There.Count is 0 or > 60) return true;
        var (said, spans) = (Watch.NumbersIn(answer).ToHashSet(), Spans().Matches(answer).Select(m => (A: long.Parse(m.Groups["a"].Value, CultureInfo.InvariantCulture), B: long.Parse(m.Groups["b"].Value, CultureInfo.InvariantCulture))).Where(s => s != (From, To)).ToList());
        return There.All(t => said.Contains(t.N) || spans.Any(s => t.N >= s.A && t.N <= s.B));
    }

    /// <summary>What he asked about and what is there, out of the last list of a folder that was shown as a whole.</summary>
    /// <param name="listed">The names of that list.</param>
    public static Counted? Of(string question, IReadOnlyList<string> listed)
    {
        if (Between().Match(question) is not { Success: true } m || (Wishes.Of(question) & Wish.Change) != 0) return null;
        var (a, b, noun) = (long.Parse(m.Groups["a"].Value, CultureInfo.InvariantCulture), long.Parse(m.Groups["b"].Value, CultureInfo.InvariantCulture), m.Groups["noun"].Value);
        if (noun.Length > 3 && noun.EndsWith('s')) noun = noun[..^1];
        var all = listed.Where(n => n.Contains(noun, StringComparison.OrdinalIgnoreCase)).ToList();
        return a >= b || all.Count == 0 ? null : new Counted(a, b, [.. all.SelectMany(n => Watch.NumbersIn(n).Take(1).Where(x => x >= a && x <= b).Select(x => (x, n))).OrderBy(x => x.x)]);
    }
    [GeneratedRegex(@"\b(?<noun>\p{L}{3,})\s+(?:(?:numbered|numbers?|with\s+(?:the\s+)?numbers?|nos?\.?|nombor)\s+)?(?:between|from|antara|dari)\s+(?:number\s+)?(?<a>\d{1,6})\s+(?:and|to|dan|hingga|sampai)\s+(?<b>\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Between();
    [GeneratedRegex(@"(?<a>\d{1,6})\s*(?:to|-|–|hingga|sampai|until|through)\s*(?<b>\d{1,6})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Spans();
}

/// <summary>Which questions need a sum or the calendar. The model is asked only for the way to the result, never for the result.</summary>
internal static partial class Reckoner
{
    public static bool AsksForSum(string question) => Sum().IsMatch(question);
    public static bool AsksSeveral(string question) => Asking().Count(question) > 1;
    [GeneratedRegex(@"\b(?:how much|how many|what|which|when|berapa|apa|bila|mana)\b|(?:,|\band\b)\s*(?:the\s+)?(?:total|sum|average|difference)\b|எவ்வளவு|எத்தனை", How)] private static partial Regex Asking();
    public static bool AsksForDays(string question) => Days().IsMatch(question);

    /// <summary>More than one price goes into it: "the total of both with 6% tax".</summary>
    public static bool Joins(string question) => Several().IsMatch(question);
    [GeneratedRegex(@"\b(?:total|sum|together|altogether|combined|average|difference|both|jumlah|kesemua\w*|purata|beza|selisih|campur)\b|மொத்த", How)] private static partial Regex Several();

    /// <summary>"10% less than RM 184,500.00 is RM 166,050.00", for every price that was read. Nothing when he speaks of no percent, does not say which way it goes, or when there are too many prices to choose from.</summary>
    /// <param name="read">Each text with the name of the file it stands in.</param>
    public static IReadOnlyList<string> Percents(string question, IEnumerable<(string From, string Text)> read)
    {
        var all = new List<string>();
        var said = Percent().Matches(question);
        if (said.Count is 0 or > 3) return all;
        var prices = read.SelectMany(r => Money().Matches(r.Text).Select(m => (r.From, Sign: m.Groups["sign"].Value.ToUpperInvariant(), Amount: decimal.TryParse(m.Groups["n"].Value.Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) ? d : 0)))
            .Concat(Money().Matches(question).Select(m => (From: "", Sign: m.Groups["sign"].Value.ToUpperInvariant(), Amount: decimal.TryParse(m.Groups["n"].Value.Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) ? d : 0)))
            .Where(p => p.Amount is > 0 and < 1e12m).DistinctBy(p => (p.Sign, p.Amount)).ToList();
        if (prices.Count is 0 or > 8) return all;
        foreach (Match m in said)
        {
            if (!decimal.TryParse(m.Groups["p"].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var p) || p is <= 0 or > 1000) continue;
            var near = question[Math.Max(0, m.Index - 45)..Math.Min(question.Length, m.Index + m.Length + 30)];
            var way = Off().IsMatch(near) ? -1 : On().IsMatch(near) ? 1 : m.Groups["of"].Success ? 0 : (int?)null;
            if (way is not { } w) continue;
            foreach (var (from, sign, amount) in prices)
                all.Add($"{p.ToString("0.##", CultureInfo.InvariantCulture)}% {(w < 0 ? "less than" : w > 0 ? "more than" : "of")} {sign} {amount.ToString("#,0.00", CultureInfo.InvariantCulture)}{(from.Length > 0 ? $" in {from}" : "")} is {sign} {Math.Round(w == 0 ? amount * p / 100 : amount * (100 + w * p) / 100, 2, MidpointRounding.AwayFromZero).ToString("#,0.00", CultureInfo.InvariantCulture)}");
        }
        return all;
    }

    [GeneratedRegex(@"(?<!\d)(?<p>\d{1,3}(?:[.,]\d{1,2})?)\s*(?:%|percent\b|per cent\b|peratus\b|சதவீத\w*)(?<of>\s*(?:of|daripada|dari)\b)?", How)] private static partial Regex Percent();
    [GeneratedRegex(@"(?<sign>RM|MYR|USD|SGD|EUR|\$)\s?(?<n>\d{1,3}(?:,\d{3})+(?:\.\d{1,2})?|\d+(?:\.\d{1,2})?)(?![\d,]*\d)", How)] private static partial Regex Money();
    [GeneratedRegex(@"\b(?:cheaper|less|lower|off|discount\w*|reduc\w+|cuts?|decreas\w+|drop\w*|down|minus|rebate|diskaun|potong\w*|murah|kurang|turun)\b|தள்ளுபடி|குறைவ", How)] private static partial Regex Off();
    [GeneratedRegex(@"\b(?:more|higher|dearer|increas\w+|raise\w*|rises?|extra|on top|mark-?up|plus|add\w*|surcharge|sst|gst|vat|tax(?:es)?|up|naik|tambah\w*|lebih|cukai|mahal)\b|அதிக|கூடுதல", How)] private static partial Regex On();

    public const string Way = """
        He asks for something that may have to be worked out. Write only the calculation that answers his question, with the numbers as they stand in the results and + - * / and brackets, and without the result. Take every number that belongs to it and no other. A percent is written as /100. If the answer stands in the results as it is, write none.
        """;

    /// <summary>The way must be named at least twice before it counts. All that goes into it must have been read.</summary>
    /// <param name="ask">Asks the model for a calculation, a little differently each time.</param>
    public static async Task<(string Text, decimal Result)?> WorkOutAsync(Func<double, Task<string?>> ask, Func<string, bool> grounded)
    {
        var ways = new List<(string Way, decimal Result)>();
        foreach (var warmth in (double[])[0, 0.4, 0.7])
        {
            var said = (await ask(warmth))?.Trim();
            // Nothing to work out: "none", or a single number that stands there as it is.
            if (ways.Count == 0 && (said is null or "none" || Single().IsMatch(said))) return null;
            if (said is null || Calculator.Work(said) is not { } result || !grounded(said)) continue;
            if (ways.Any(w => w.Result == result)) return (Calculator.Show(ways.First(w => w.Result == result).Way, result), result);
            ways.Add((said, result));
        }
        return null;
    }

    [GeneratedRegex(@"^[\d.]+$")] private static partial Regex Single();
    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(total|totals|together|altogether|combined|sum of|add(ed)? up|in all|how much (more|less|cheaper|dearer|bigger|smaller)|how many (more|less|fewer)|difference|percent|per cent|per (month|week|day|year|hour)|(whole|full|entire) (year|month)|average|half of|double|remain(s|ing)?|jumlah|kesemua(nya)?|semuanya|beza|selisih|peratus|purata|se(bulan|tahun|hari|minggu) penuh|campur|tolak)\b|%|மொத்த|சதவீத|\bat (?:that|this|the same) (?:price|rate)\b|\b(?:would|will|do|does|did|for)\b[^?\n]{0,40}\d[^?\n]{0,40}\b(?:cost|costs|come to|be worth)\b|\bcosts?\b[^?\n]{0,20}\bfor \d|\bdengan harga (?:itu|tersebut|ini)\b|\d[^?\n]{0,40}\bberapa (?:harga|kos)|அந்த விலை", How)] private static partial Regex Sum();
    [GeneratedRegex(@"\b(how many (days|weeks|months)|how long (until|till|before)|days? (left|until|till|to go)|overdue|late|expired?|still valid|due (yet|soon|already)|already (due|over|passed)|tomorrow|this week|next week|berapa hari|hari lagi|tamat tempoh|lewat|tertunggak|esok|minggu (ini|depan))\b|எத்தனை நாள்", How)] private static partial Regex Days();
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>What code has worked out for a question before the answer is written: who is first, what a sum gives, how far a day is from today.</summary>
/// <param name="Sum">The calculation with its result, as it is shown.</param>
/// <param name="Deeds">What was really done.</param>
internal sealed record Reckoned(Ranking? Order, string? Sum, decimal? Result, IReadOnlyList<string> Calendar, Deeds Deeds)
{
    public static readonly Reckoned Nothing = new(null, null, null, [], Deeds.None);

    /// <summary>Said to the model before it answers.</summary>
    public string Hint => (Order is null ? "" : $" The PC has compared the values, and this is right: {Order.Text}.") + (Sum is null ? "" : $" The PC has worked it out, and this is right: {Sum}. Give that result.")
        + (Calendar.Count == 0 ? "" : " The calendar says: " + string.Join(' ', Calendar)) + Deeds.Hint;
    /// <summary>What proves an answer beside the files. A sum may be rounded in an answer.</summary>
    public IEnumerable<Quote> Proofs => [.. Order is null ? Array.Empty<Quote>() : [new Quote(Proof.WorkedOut, Order.Text)], .. Sum is null ? Array.Empty<Quote>() : [new Quote(Proof.WorkedOut, Sum, Rounded: true, Result: true)], .. Calendar.Select(c => new Quote(Proof.WorkedOut, c, Result: true))];

    /// <summary>What an answer has wrong, said to the model. Null when it fits what code found.</summary>
    public string? Fault(string answer) => Deeds.Fault(answer) ?? Order?.Fault(answer) ?? (GivesResult(answer) ? null : $"The PC has worked it out: {Sum}. The answer has to give that result.");
    /// <summary>The same, said to the owner.</summary>
    public string? Told(string answer) => Order?.Fault(answer) is not null ? $"the PC compared the values, {Order.Text}" : GivesResult(answer) ? null : $"the PC worked it out, {Sum}";

    private bool GivesResult(string answer) => Result is not { } r || FactReader.Of(answer).Any(f => f.StandsIn(Fact.Number(r.ToString("0.############", CultureInfo.InvariantCulture), ""), rounded: true));
}

/// <summary>Which questions need a sum or the calendar. The model is asked only for the way to the result, never for the result.</summary>
internal static partial class Reckoner
{
    public static bool AsksForSum(string question) => Sum().IsMatch(question);
    public static bool AsksForDays(string question) => Days().IsMatch(question);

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

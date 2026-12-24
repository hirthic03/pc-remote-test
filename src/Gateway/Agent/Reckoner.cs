using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>What code has worked out for a question before the answer is written: who is first, what a sum gives, how far a day is from today.</summary>
/// <param name="Sum">The calculation with its result, as it is shown.</param>
/// <param name="Deeds">What was really done.</param>
internal sealed partial record Reckoned(Ranking? Order, string? Sum, decimal? Result, IReadOnlyList<string> Calendar, Deeds Deeds)
{
    /// <summary>"10% cheaper than in their offer": the same percent of every price that was read, worked out by code. The small model once made 160,050 of 184,500.</summary>
    public IReadOnlyList<string> Shares { get; init; } = [];
    /// <summary>"Which reports between 1 and 12 are still there?": counted by code out of the names. The small model named the 7 and the 12 and forgot the 11.</summary>
    public Counted? Range { get; init; }
    /// <summary>"60 days from 1 December 2026 end on 30 January 2027".</summary>
    public IReadOnlyList<string> Ends { get; init; } = [];
    /// <summary>What the tables that were read give, added up by code.</summary>
    public IReadOnlyList<string> Tables { get; init; } = [];
    /// <summary>He asks for two things at once. Then one sum is not the whole answer, and nobody knows to which of the two it belongs.</summary>
    public bool Several { get; init; }
    public string SharesHint => Shares.Count == 0 ? "" : $" The PC has worked out the percent for every price that was read: {string.Join("; ", Shares)}. Take the one that he asks for, and work out no other.";
    public static readonly Reckoned Nothing = new(null, null, null, [], Deeds.None);

    /// <summary>Said to the model before it answers.</summary>
    public string Hint => (Order is null ? "" : $" The PC has compared the values, and this is right: {Order.Text}.") + (Sum is null ? "" : Several ? $" The PC has worked this out: {Sum}. Say exactly what it is the result of." : $" The PC has worked it out, and this is right: {Sum}. Give that result.")
        + (Tables.Count == 0 ? "" : " " + Sums.Hint(Tables))
        + (Range is null ? "" : $" {Range.Text} Name exactly these.") + SharesHint + Terms.Hint(Ends) + (Calendar.Count == 0 ? "" : " The calendar says: " + string.Join(' ', Calendar)) + Deeds.Hint;
    /// <summary>What proves an answer beside the files. A sum may be rounded in an answer.</summary>
    public IEnumerable<Quote> Proofs => [.. Order is null ? Array.Empty<Quote>() : [new Quote(Proof.WorkedOut, Order.Text)], .. Sum is null ? Array.Empty<Quote>() : [new Quote(Proof.WorkedOut, Sum, Rounded: true, Result: true)], .. Shares.Select(s => new Quote(Proof.WorkedOut, s, Rounded: true, Result: true)), .. Range is null ? Array.Empty<Quote>() : [new Quote(Proof.WorkedOut, Range.Text, Result: true)], .. Ends.Select(e => new Quote(Proof.WorkedOut, e, Result: true)), .. Calendar.Select(c => new Quote(Proof.WorkedOut, c, Result: true))];

    /// <summary>He asks whether a day is over: "is the bill overdue?"</summary>
    public bool IfOver { get; init; }
    [GeneratedRegex(@"\b(?:not|isn['’]?t|never)\s+(?:yet\s+|already\s+)?(?:overdue|late|expired|past(?:\s+due)?|over)\b|\bstill valid\b|\b(?:belum|tidak|tak)\s+(?:lagi\s+)?(?:lewat|tamat|tertunggak|luput)\b|\bmasih sah\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex NotOver();
    [GeneratedRegex(@"\b(?:overdue|late|expired|past due|no longer valid|not valid any ?more|sudah (?:lewat|tamat|luput)|tertunggak)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex IsOver();
    /// <summary>Names of his that stand in no file at all. "Farah has 16 days of leave left", and there is no Farah: the 16 were those of everybody.</summary>
    public IReadOnlyList<string> Absent { get; init; } = [];
    private string? Unknown(string answer) => Absent.Count == 0 || SaysNo().IsMatch(answer) || FactReader.Of(answer).Count == 0 && !Absent.Any(n => answer.Contains(n, StringComparison.OrdinalIgnoreCase)) ? null
        : $"The PC has searched all his files, and {string.Join(" and ", Absent.Select(n => $"\"{n}\""))} stands in none of them. So nothing is known about it. Say that, and give no number for it.";
    [GeneratedRegex(@"\b(?:no|not|none|nothing|nowhere|nobody|cannot|unknown|tidak|tak|tiada|bukan)\b|n['’]t\b|இல்லை|தெரியவில்லை|முடியவில்லை", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SaysNo();
    /// <summary>He asks how many days it is.</summary>
    public bool HowLong { get; init; }
    /// <summary>"6 days left", when the calendar says that the day was 6 days ago. And "5 January left" is no number of days.</summary>
    private string? Turned(string answer)
    {
        if (Calendar.Count == 0) return null;
        // "It is not overdue; it was due 6 days ago." Only when it is clear which day is meant.
        if (IfOver && (Calendar.Count == 1 ? Calendar : [.. Calendar.Where(c => OfDays().Match(c) is { Success: true } m && Regex.IsMatch(answer, $@"(?<!\d){m.Groups["n"].Value}(?!\d)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))]) is [var day])
        {
            var (ago, no, yes) = (day.Contains(" ago", StringComparison.Ordinal), NotOver().IsMatch(answer), IsOver().IsMatch(NotOver().Replace(answer, "")));
            if (ago && no && !yes || !ago && yes && !no) return $"The answer turns the time round. The calendar says: {day}";
            // "Due in a month", and it is due in 16 days.
            if (InTime().Match(answer) is { Success: true } far && OfDays().Match(day) is { Success: true } real && (far.Groups["k"].Value.ToLowerInvariant() switch { "a" or "an" or "one" => 1, "two" => 2, "three" => 3, "four" => 4, var k => int.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out var x) ? x : 1 }) * (far.Groups["u"].Value[0] is 'w' or 'W' ? 7 : 30) is var days
                && int.Parse(real.Groups["n"].Value, CultureInfo.InvariantCulture) is var n && Math.Abs(days - n) > Math.Max(3, n / 5)) return $"The time in the answer is wrong. The calendar says: {day}";
        }
        if (!HowLong) return null;
        if (!SomeDays().IsMatch(answer) && !Deeds.Denies(answer)) return $"He asks how many days it is. The calendar says: {string.Join(' ', Calendar)} Give that number of days.";
        foreach (var c in Calendar)
            if (OfDays().Match(c) is { Success: true } m && Regex.IsMatch(answer, $@"(?<!\d){m.Groups["n"].Value}(?!\d)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            {
                var (over, left) = (Over().IsMatch(answer), Left().IsMatch(answer));
                if (m.Groups["ago"].Success ? left && !over : over && !left) return $"The answer turns the time round. The calendar says: {c}";
            }
        return null;
    }
    [GeneratedRegex(@"\b(?:in|within|about|around|over|more\s+than)\s+(?:about\s+|around\s+)?(?<k>an?|one|two|three|four|\d{1,2})\s+(?<u>weeks?|months?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex InTime();
    [GeneratedRegex(@"(?:was|is)(?: tomorrow,)? (?<n>\d+) days? (?:(?<ago>ago)|from)", RegexOptions.CultureInvariant)] private static partial Regex OfDays();
    [GeneratedRegex(@"\d+\s*(?:-\s*)?(?:days?|weeks?|months?|years?|hari|minggu|bulan|tahun|நாள்|நாட்கள்|வார|மாத)|\b(?:today|tomorrow|yesterday|over|expired|overdue|hari ini|esok|semalam|tamat|lewat|one day|a day|a week)\b|இன்று|நாளை", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SomeDays();
    [GeneratedRegex(@"\b(?:ago|over(?!\s+\d)|late|overdue|past|passed|expired|lepas|lewat|lalu|tamat)\b|முன்|தாமத", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Over();
    [GeneratedRegex(@"\b(?:left|to go|remain\w*|until|till|more|lagi|baki|tinggal|sebelum)\b|மீதம்|இன்னும்", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Left();

    /// <summary>
    /// Told what the calendar says, it still wrote "not overdue today; it was due 6 days ago". Then code gives the answer itself. English, Malay, Tamil.
    /// </summary>
    public string? Instead(string answer, string? language)
    {
        if (Unknown(answer) is not null)
        {
            var who = string.Join(", ", Absent.Select(n => $"“{n}”"));
            return language switch { "Malay" => $"Saya tidak menemui {who} dalam mana-mana fail anda yang boleh saya baca, jadi saya tidak tahu.", "Tamil" => $"{who} உங்கள் எந்தக் கோப்பிலும் இல்லை, எனவே எனக்குத் தெரியவில்லை.", _ => $"I did not find {who} in any of your files that I can read, so I do not know." };
        }
        if (Turned(answer) is null || Calendar.Where(c => Calendar.Count == 1 || OfDays().Match(c) is { Success: true } m && Regex.IsMatch(answer, $@"(?<!\d){m.Groups["n"].Value}(?!\d)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))).ToList() is not [var day] || OfDays().Match(day) is not { Success: true } d) return null;
        var (n, date) = (int.Parse(d.Groups["n"].Value, CultureInfo.InvariantCulture), day[..d.Index].Trim().TrimEnd(',') is var s && s.Contains(", ", StringComparison.Ordinal) ? s[(s.IndexOf(", ", StringComparison.Ordinal) + 2)..] : s);
        return (d.Groups["ago"].Success, language) switch
        {
            (true, "Malay") => $"{date} sudah {n} hari lepas, jadi tarikh itu sudah lewat.",
            (true, "Tamil") => $"{date} {n} நாட்களுக்கு முன்பே முடிந்துவிட்டது.",
            (true, _) => $"{date} was {n} {(n == 1 ? "day" : "days")} ago, so that day is over.",
            (_, "Malay") => $"{date} ialah {n} hari lagi, jadi tarikh itu belum lewat.",
            (_, "Tamil") => $"{date} வர இன்னும் {n} நாட்கள் உள்ளன, எனவே அது இன்னும் முடியவில்லை.",
            _ => $"{date} is {n} {(n == 1 ? "day" : "days")} from today, so that day is not over yet.",
        };
    }

    /// <summary>What an answer has wrong, said to the model. Null when it fits what code found.</summary>
    public string? Fault(string answer) => Deeds.Fault(answer) ?? Unknown(answer) ?? Turned(answer) ?? Terms.Fault(Ends, answer) ?? Sums.Fault(Tables, answer) ?? Order?.Fault(answer) ?? (Range is { } r && !r.Told(answer) ? $"The answer does not name them all. {r.Text}" : null) ?? (GivesResult(answer) ? null : $"The PC has worked it out: {Sum}. The answer has to give that result.");
    /// <summary>The same, said to the owner.</summary>
    public string? Told(string answer) => Unknown(answer) is not null ? $"the PC searched all files, and {string.Join(" and ", Absent.Select(n => $"“{n}”"))} stands in none of them" : Turned(answer) is not null ? $"the calendar says, {string.Join(' ', Calendar)}" : Terms.Fault(Ends, answer) is not null ? $"by the calendar, {string.Join("; ", Ends)}" : Sums.Fault(Tables, answer) is not null ? $"the PC added it up, {string.Join("; ", Sums.Right(Tables))}" : Order?.Fault(answer) is not null ? $"the PC compared the values, {Order.Text}" : Range is { } r && !r.Told(answer) ? $"the PC counted the names. {r.Text}" : GivesResult(answer) ? null : $"the PC worked it out, {Sum}";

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

    /// <summary>The word he uses for them, when he asks what is there between two numbers.</summary>
    public static string? Noun(string question) => Between().Match(question) is { Success: true } m && (Wishes.Of(question) & Wish.Change) == 0 ? m.Groups["noun"].Value is { Length: > 3 } n && n.EndsWith('s') ? n[..^1] : m.Groups["noun"].Value : null;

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
    public static bool IfOver(string question) => Overdue().IsMatch(question);
    [GeneratedRegex(@"\b(?:overdue|late|expired?|past due|still valid|too late|lewat|tamat|luput|tertunggak|masih sah)\b", How)] private static partial Regex Overdue();
    /// <summary>The difference between two prices is how far they are apart, and never less than nothing: 184,500 - 171,200 and not the other way round.</summary>
    public static (string Text, decimal Result) Apart(string question, string text, decimal result) =>
        Between().IsMatch(question) && TurnedRound().Match(text) is { Success: true } m ? ($"{m.Groups["b"].Value} - {m.Groups["a"].Value} = {m.Groups["r"].Value}", -result) : (text, result);
    [GeneratedRegex(@"\b(?:differ\w*|gap|apart|how much (?:more|less|cheaper|dearer|bigger|smaller)|beza|selisih)\b|வித்தியாச", How)] private static partial Regex Between();
    [GeneratedRegex(@"^\s*(?<a>[\d.,]+)\s*-\s*(?<b>[\d.,]+)\s*=\s*[-−](?<r>[\d.,]+)\s*$", RegexOptions.CultureInvariant)] private static partial Regex TurnedRound();
    public static bool InPercent(string question) => HowManyPercent().IsMatch(question);
    [GeneratedRegex(@"\b(?:how (?:many|much|big)|what|which|berapa)\b[^.?!\n]{0,30}(?:per ?cent|%|percentage|peratus)|\b(?:in|as a|by what) (?:per ?cent|percentage)\b|எத்தனை சதவீத", How)] private static partial Regex HowManyPercent();
    public static bool HowLong(string question) => Count().IsMatch(question);
    [GeneratedRegex(@"\bhow (?:many (?:more )?(?:days|weeks|months)|long (?:until|till|before|is it (?:until|till)|do i have))\b|\bdays? (?:left|to go)\b|\bberapa hari\b|எத்தனை நாள்", How)] private static partial Regex Count();
    public static bool AsksSeveral(string question) => Asking().Count(question) > 1;
    [GeneratedRegex(@"\b(?:how much|how many|what|which|when|berapa|apa|bila|mana)\b|(?:,|\band\b)\s*(?:the\s+)?(?:total|sum|average|difference)\b|எவ்வளவு|எத்தனை", How)] private static partial Regex Asking();
    public static bool AsksForDays(string question) => Days().IsMatch(question);

    /// <summary>The one percent in his words, and whether it comes off, on top, or is a part.</summary>
    internal static (decimal Percent, int Way)? Way_(string question)
    {
        if (Percent().Matches(question) is not [var m] || !decimal.TryParse(m.Groups["p"].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var p) || p is <= 0 or > 1000) return null;
        var near = question[Math.Max(0, m.Index - 45)..Math.Min(question.Length, m.Index + m.Length + 30)];
        return Off().IsMatch(near) ? (p, -1) : On().IsMatch(near) ? (p, 1) : m.Groups["of"].Success ? (p, 0) : null;
    }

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
    [GeneratedRegex(@"\b(how many (days|weeks|months)|how long (until|till|before)|days? (left|until|till|to go)|overdue|late|expired?|still valid|due (yet|soon|already)|already (due|over|passed)|tomorrow|this week|next week|berapa hari|hari lagi|tamat tempoh|lewat|tertunggak|esok|minggu (ini|depan))\b|எத்தனை நாள்|(அடுத்த|இந்த) (வார|மாத)|நாளை|காலாவதி|தாமத", How)] private static partial Regex Days();
}

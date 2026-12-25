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
    /// <summary>"If they sign on 10 January, the 5% come off, and 26,000 become 24,700." The small model named the discount and then the full price.</summary>
    public IReadOnlyList<Reduced> Given { get; init; } = [];
    /// <summary>Days that a paper takes back itself.</summary>
    public IReadOnlyList<Moved> Moves { get; init; } = [];
    public string Question { get; init; } = "";
    /// <summary>He asks whether there is something, and no paper speaks of it.</summary>
    public Existing? NoSuch { get; init; }
    /// <summary>"Three months before the end", with the day on which that is.</summary>
    public IReadOnlyList<string> Early { get; init; } = [];
    /// <summary>"Two months of rent", with the rent standing in the same paper.</summary>
    public IReadOnlyList<string> Months { get; init; } = [];
    /// <summary>"The 5th of the following month", with the day that it is.</summary>
    public IReadOnlyList<string> Following { get; init; } = [];
    /// <summary>Which part of a month lies in a time that a paper speaks of.</summary>
    public IReadOnlyList<Periods.Part> Parts { get; init; } = [];
    /// <summary>What is still open of something that is paid back month by month.</summary>
    public Instalments? Loan { get; init; }
    private IReadOnlyList<string> Worked => [.. Early, .. Months, .. Following, .. Parts.Select(p => p.Text), .. Loan is null ? Array.Empty<string>() : [Loan.Text], .. Off is null ? Array.Empty<string>() : [Off.Text]];
    /// <summary>What is left of the price of one row when the commission of another paper is taken off.</summary>
    public Taken? Off { get; init; }
    /// <summary>Sums out of the notes that the AI wrote for itself. Code has worked them out again, and all their numbers were read.</summary>
    public IReadOnlyList<string> Noted { get; init; } = [];
    /// <summary>Which rows are overdue, unpaid or paid.</summary>
    public DueRows? Rows { get; init; }
    /// <summary>The rows with what he names.</summary>
    public RowsMeant? Picked { get; init; }
    /// <summary>He asks whether there is enough: the sum is what is needed, and has to be compared with what is there.</summary>
    public bool Needed { get; init; }
    public string SharesHint => Shares.Count == 0 ? "" : $" The PC has worked out the percent for every price that was read: {string.Join("; ", Shares)}. Take the one that he asks for, and work out no other.";
    public static readonly Reckoned Nothing = new(null, null, null, [], Deeds.None);

    /// <summary>Said to the model before it answers.</summary>
    public string Hint => (Order is null ? "" : $" The PC has compared the values, and this is right: {Order.Text}.") + (Sum is null ? "" : Needed ? $" The PC has worked out how much is needed: {Sum}. Compare that with how much is there. If there is as much or more, it is enough. Say first whether it is enough, and then both numbers." : Several ? $" The PC has worked this out: {Sum}. Say exactly what it is the result of." : $" The PC has worked it out, and this is right: {Sum}. Give that result.")
        + (Tables.Count == 0 ? "" : " " + Sums.Hint(Tables))
        + (Range is null ? "" : $" {Range.Text} Name exactly these.") + SharesHint + (Given.Count == 0 ? "" : $" The PC has worked out: {string.Join("; ", Given.Select(g => g.Text))}. Give the price that has to be paid.") + Terms.Hint(Ends) + (Worked.Count == 0 ? "" : $" The PC has worked out: {string.Join("; ", Worked)}. Say it as well, when he asks for that.") + (Rows is null ? "" : " " + Rows.Hint) + (Picked is null ? "" : " " + Picked.Hint) + (Calendar.Count == 0 ? "" : " The calendar says: " + string.Join(' ', Calendar)) + Deeds.Hint;
    /// <summary>What proves an answer beside the files. A sum may be rounded in an answer.</summary>
    public IEnumerable<Quote> Proofs => [.. Order is null ? Array.Empty<Quote>() : [new Quote(Proof.WorkedOut, Order.Text)], .. Sum is null ? Array.Empty<Quote>() : [new Quote(Proof.WorkedOut, Sum, Rounded: true, Result: true)], .. Given.Select(g => new Quote(Proof.WorkedOut, g.Text, Rounded: true, Result: true)), .. Shares.Select(s => new Quote(Proof.WorkedOut, s, Rounded: true, Result: true)), .. Range is null ? Array.Empty<Quote>() : [new Quote(Proof.WorkedOut, Range.Text, Result: true)], .. Ends.Concat(Worked).Concat(_added).Concat(Noted).Concat(Picked is null ? [] : [Picked.Text]).Select(e => new Quote(Proof.WorkedOut, e, Result: true)), .. Calendar.Select(c => new Quote(Proof.WorkedOut, c, Result: true))];

    /// <summary>He asks whether a day is over: "is the bill overdue?"</summary>
    public bool IfOver { get; init; }
    [GeneratedRegex(@"\b(?:not|isn['’]?t|never)\s+(?:yet\s+|already\s+)?(?:overdue|late|expired|past(?:\s+due)?|over)\b|\bstill valid\b|\b(?:belum|tidak|tak)\s+(?:lagi\s+)?(?:lewat|tamat|tertunggak|luput)\b|\bmasih sah\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex NotOver();
    [GeneratedRegex(@"\b(?:overdue|late|expired|past due|no longer valid|not valid any ?more|sudah (?:lewat|tamat|luput)|tertunggak)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex IsOver();
    /// <summary>Names of his that stand in no file at all. "Farah has 16 days of leave left", and there is no Farah: the 16 were those of everybody.</summary>
    public IReadOnlyList<string> Absent { get; init; } = [];
    /// <summary>He named nobody and nothing else that is there. Then code answers when the model will not say it.</summary>
    public bool NobodyElse { get; init; }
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
        if (NobodyElse && Unknown(answer) is not null)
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

    /// <summary>"How much did we spend on the van this year?" "RM 540 on the service and RM 620 on tyres." Both are right, and he has to add them up himself.</summary>
    /// <summary>"The owner did not send a new message in this turn." That was the whole answer after his file had been written.</summary>
    private string? Beside(string answer) => Odd().IsMatch(answer) && !Odd().IsMatch(Question) ? "You speak to him himself, on his phone. Do not speak of an owner, a user, a message or a turn. Say in one or two sentences what he asked for, or what was done." : null;
    [GeneratedRegex(@"\b(?:the\s+(?:owner|user)\s+(?:did|has|have|is|was|asked|wants|sent)|no\s+new\s+message|(?:in\s+)?this\s+turn|newest\s+message)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Odd();
    /// <summary>He asked in Tamil which subject Benjamin takes, and the answer was "You will study Maths from January".</summary>
    private string? Tongue(string answer) => (AgentPrompts.Language(Question), AgentPrompts.Language(answer)) switch
    {
        ("Tamil", not "Tamil") when answer.Count(char.IsLetter) > 12 => "He asked in Tamil, and the answer is not in Tamil. Give the same answer in Tamil, and speak of the people that he asked about, not of \"you\".",
        ("Malay", "English") when answer.Count(char.IsLetter) > 25 => "He asked in Malay, and the answer is in English. Give the same answer in Malay.",
        ("English", "Malay") when answer.Count(char.IsLetter) > 25 => "He asked in English, and the answer is in Malay. Give the same answer in English.",
        _ => null,
    };
    /// <summary>"When does the school begin, and what has to be brought?" The answer named the things and no day. Two questions in one, and one of them was forgotten.</summary>
    private string? LeftOut(string answer)
    {
        if (Deeds.Done.Count > 0) return null;
        if (Reckoner.Enough(Question) && !Says_().IsMatch(answer)) return "He asks whether there is enough, and the answer does not say it. Say first whether it is enough, then how much is needed and how much there is.";
        if (Needed && Result is { } need && Wrongly(answer, need) is { } wrongly) return wrongly;
        // "Two ways out must not be blocked" has a "not" in it, and says nothing about the day that he asked for.
        if (Nothing_().IsMatch(answer)) return null;
        if (When().IsMatch(Question) && !FactReader.Of(answer).Any(f => f.Kind is "date" or "time") && !Time().IsMatch(answer)) return "He asks when, and the answer names no day and no time. Answer every part of his question. If the day stands nowhere in the results, say that.";
        if (HowMuch().IsMatch(Question) && !answer.Any(char.IsDigit) && !InWords_().IsMatch(answer)) return "He asks how much or how many, and the answer names no number. Answer every part of his question. If the number stands nowhere in the results, say that.";
        // "When does the fire brigade come, and what do I have to prepare?" It gave the day, and nothing else.
        if (Second().Match(Question) is { Success: true } two && !Two().IsMatch(answer.Trim())) return $"He asks two things: \"{Question[..two.Index].Trim(' ', ',')}\" and \"{two.Groups["q"].Value.Trim(' ', '?', '.')}\". Your answer is one short sentence about one of them. Answer both from what was read, also when it only says what has to be ready or must not be. If one of them stands nowhere in the results, say that.";
        return null;
    }
    [GeneratedRegex(@"(?<=\p{L}[^?\n]{8,})[\s,]+(?:and|dan|மற்றும்)\s+(?:also\s+|juga\s+)?(?<q>(?:what|which|who|whom|where|how|why|when|apa|apakah|siapa|(?:di\s+)?mana|bagaimana|berapa|kenapa|mengapa|bila)\b[^?\n]{4,})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Second();
    /// <summary>Two sentences, or one that joins two things.</summary>
    [GeneratedRegex(@"[.!?;:]\s+\S|\n\s*\S|\b(?:and|or|but|as\s+well|also|dan|serta|juga|tetapi|atau)\b|மற்றும்|உம்", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Two();
    [GeneratedRegex(@"(?:^|[,.?!;]\s*|\b(?:and|also|dan|or)\s+)(?:when|bila(?:kah)?|what\s+(?:time|day|date))\b(?!\s*(?:i|we|you|he|she|they|it|the|saya|kita|anda)\b[^?,]{0,60},)|எப்போது", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex When();
    [GeneratedRegex(@"\b(?:how\s+(?:much(?!\s+(?:more|less)\s+\p{L}+er)|many)|berapa)\b|எவ்வளவு|எத்தனை", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex HowMuch();
    [GeneratedRegex(@"\b(?:today|tomorrow|yesterday|tonight|now|already|(?:mon|tues|wednes|thurs|fri|satur|sun)days?|daily|weekly|monthly|yearly|every|each|as\s+soon\s+as|after|before|once|noon|midnight|morning|afternoon|evening|night|week(?:end)?s?|month(?:end)?s?|years?|hari|esok|semalam|sekarang|setiap|selepas|sebelum|isnin|selasa|rabu|khamis|jumaat|sabtu|ahad|pagi|petang|malam|minggu|bulan|tahun)\b|இன்று|நாளை|நேற்று|காலை|மாலை|கிழமை|மணி", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Time();
    [GeneratedRegex(@"\b(?:one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|both|half|all|once|twice|satu|dua|tiga|empat|lima|enam|tujuh|lapan|sembilan|sepuluh|semua|sekali)\b|ஒன்று|ஒரு|இரண்டு|மூன்று|நான்கு|ஐந்து", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex InWords_();
    /// <summary>"You do not have enough flour. You have 18 kg, but you need 11 kg." Both numbers were right, and the small model drew the wrong end of it.</summary>
    private static string? Wrongly(string answer, decimal need)
    {
        var there = Has_().Matches(answer).Select(m => (N: PcRemote.Gateway.Tables.Of(m.Groups["n"].Value.TrimEnd(',', '.')) ?? 0, Unit: m.Groups["u"].Value.ToLowerInvariant())).Where(t => t.N > 0 && t.N != need).ToList();
        if (there is not [var have]) return null;
        // The same unit behind both, or none.
        var units = Amounts_().Matches(answer).Where(m => PcRemote.Gateway.Tables.Of(m.Groups["n"].Value.TrimEnd(',', '.')) == need).Select(m => m.Groups["u"].Value.ToLowerInvariant()).ToList();
        if (units.Count == 0 || !units.Contains(have.Unit)) return null;
        var enough = have.N >= need;
        var said = Short().IsMatch(answer) ? false : Plenty().IsMatch(answer) ? true : (bool?)null;
        return said is null || said == enough ? null : $"The answer draws the wrong end. {Calculator.Number(have.N)} are there and {Calculator.Number(need)} are needed, so there {(enough ? "IS enough" : "is NOT enough")}. Say that.";
    }
    private const string Figure_ = @"(?<n>\d[\d,]*(?:\.\d+)?)\s*(?<u>kg|g|ml|l|litres?|liters?|pieces?|pcs|metres?|meters?|m|boxes|bags|sheets|biji|keping|%)?(?![\p{L}\d])";
    [GeneratedRegex(@"\b(?:have|has|there\s+(?:is|are)|in\s+stock(?:\s+(?:is|are))?|stock\s+(?:of|is)|left|available|ada|stok)\b[^\d.!?\n]{0,30}" + Figure_, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Has_();
    [GeneratedRegex(Figure_, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Amounts_();
    [GeneratedRegex(@"\b(?:not|n['’]t|never|tidak|tak)\s+(?:\p{L}+\s+)?(?:enough|sufficient|cukup)\b|n['’]t\s+(?:\p{L}+\s+)?(?:enough|sufficient)\b|\binsufficient\b|\btoo\s+little\b|^\s*(?:no|tidak)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Short();
    [GeneratedRegex(@"\b(?:enough|sufficient|cukup)\b|^\s*(?:yes|ya)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Plenty();
    [GeneratedRegex(@"\b(?:yes|no|not|enough|sufficient|suffices?|cukup|ya|tidak|tak)\b|n['’]t\b|போதும்|போதாது|ஆம்|இல்லை", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Says_();
    [GeneratedRegex(@"\b(?:not\s+(?:found|stated|given|mentioned|named|known|say|clear|set|fixed)|(?:did|do|does|could|can)(?:\s+not|n['’]t)\s+(?:find|say|state|mention|name|know|give|show)|no\s+(?:date|day|time|information|info|mention|number|price|amount|record|entry|details?|data)|nothing|none|never|unknown|tidak\s+(?:jumpa|menjumpai|menemui|ditemui|dinyatakan|disebut\w*|menyatakan|menyebut|tahu|dapat|ada)|tak\s+(?:jumpa|tahu|ada)|tiada|belum\s+(?:ditetapkan|dinyatakan))\b|^\s*(?:no|tidak)\b|இல்லை|தெரியவில்லை|காணவில்லை|கிடைக்கவில்லை", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Nothing_();
    /// <summary>The answer names a number of days before or after a day, and code says which day that is.</summary>
    private string? Counting(string answer)
    {
        if (Terms.Behind(Question, answer) is not { } day) return null;
        if (!_added.Contains(day)) _added.Add(day);
        return $"The answer leaves the counting to him. {day}. Give that day.";
    }
    private readonly List<string> _added = [];
    private string? NotAdded(string answer)
    {
        if (!Spent().IsMatch(Question) || Apart_().IsMatch(Question) || Compares().IsMatch(answer)) return null;
        var all = FactReader.Of(answer).Where(f => f.Amount is > 0 && f.Kind != "date" && Priced().IsMatch(answer[Math.Max(0, answer.IndexOf(f.Said, StringComparison.Ordinal) - 5)..Math.Min(answer.Length, Math.Max(0, answer.IndexOf(f.Said, StringComparison.Ordinal)) + f.Said.Length)])).Select(f => f.Amount!.Value).Distinct().ToList();
        if (all.Count is < 2 or > 12) return null;
        var sum = all.Sum();
        // One of them is what the others come to: then it is added up already.
        if (all.Any(a => a == sum - a)) return null;
        var way = $"{string.Join(" + ", all.Select(Calculator.Number))} = {Calculator.Number(sum)}";
        if (!_added.Contains(way)) _added.Add(way);
        return $"He asks how much it was altogether, and the answer leaves the adding to him: {way}. Say that sum, and what it is made of.";
    }
    [GeneratedRegex(@"\b(?:how\s+much|berapa)\b[^?\n]{0,80}\b(?:spen[dt]|paid|pay|cost|belanja\w*|bayar\w*|dibelanjakan)\b|\btotal\s+(?:cost|spend\w*|expens\w*)\b|செலவு", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Spent();
    [GeneratedRegex(@"\b(?:each|every|per|which|single|separately|one\s+by\s+one|and\s+(?:how|what|when)|month(?:ly)?|setiap|masing-masing|mana)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Apart_();
    [GeneratedRegex(@"\b(?:instead|before|earlier|old|older|previous\w*|formerly|version|not|discount|deposit|or|than|from\s+RM|out\s+of|each|per|total\w*|altogether|in\s+all|sum|combined|together|at\s+(?:RM|MYR|USD|\$)|budget\w*|estimate\w*|still|left|remain\w*|owe[sd]?|open|quot\w*|jumlah|semua|kesemuanya|a\s+month|monthly|bukan|sebelum|lama|atau|setiap)\b|%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Compares();
    [GeneratedRegex(@"(?:RM|MYR|USD|SGD|\$|€)\s?[\d,.]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Priced();

    /// <summary>What an answer has wrong, said to the model. Null when it fits what code found.</summary>
    public string? Fault(string answer) => Beside(answer) ?? Deeds.Fault(answer) ?? Unknown(answer) ?? NoSuch?.Fault(answer) ?? Turned(answer) ?? Terms.Fault(Ends, answer) ?? Terms.Uncounted(Early, answer) ?? Counting(answer) ?? Reckoner.Uncounted(Months, answer) ?? Terms.Unnamed(Following, answer) ?? Periods.Fault(Parts, answer) ?? Loan?.Fault(answer) ?? Off?.Fault(answer) ?? Rows?.Fault(answer) ?? Picked?.Fault(answer) ?? NotAdded(answer) ?? LeftOut(answer) ?? Tongue(answer) ?? Given.Select(g => g.Fault(answer)).FirstOrDefault(f => f is not null) ?? Moves.Select(m => m.Fault(Question, answer)).FirstOrDefault(f => f is not null) ?? Sums.Fault(Tables, answer) ?? Order?.Fault(answer) ?? (Range is { } r && !r.Told(answer) ? $"The answer does not name them all. {r.Text}" : null) ?? (GivesResult(answer) ? null : $"The PC has worked it out: {Sum}. The answer has to give that result.");
    /// <summary>The same, said to the owner.</summary>
    public string? Told(string answer) => Unknown(answer) is not null ? $"the PC searched all files, and {string.Join(" and ", Absent.Select(n => $"“{n}”"))} stands in none of them" : Turned(answer) is not null ? $"the calendar says, {string.Join(' ', Calendar)}" : NoSuch?.Fault(answer) is not null ? $"no paper that was found speaks of “{NoSuch.Thing}” together with “{NoSuch.Name}”" : Terms.Fault(Ends, answer) is not null ? $"by the calendar, {string.Join("; ", Ends)}" : Terms.Uncounted(Early, answer) is not null ? $"by the calendar, {string.Join("; ", Early)}" : Reckoner.Uncounted(Months, answer) is not null ? string.Join("; ", Months) : Terms.Unnamed(Following, answer) is not null ? $"by the calendar, {string.Join("; ", Following)}" : Periods.Fault(Parts, answer) is not null ? $"by the calendar, {string.Join("; ", Parts.Select(p => p.Text))}" : Loan?.Fault(answer) is not null ? Loan.Text : Off?.Fault(answer) is not null ? Off.Text : Rows?.Fault(answer) is not null ? Rows.Seen : Picked?.Fault(answer) is not null ? Picked.Text : Given.FirstOrDefault(g => g.Fault(answer) is not null) is { } price ? $"the PC worked it out, {price.Text}" : Moves.FirstOrDefault(m => m.Fault(Question, answer) is not null) is { } day ? $"{day.Old.Said} no longer holds, the paper says: “{PathRules.Cut(day.Line)}”" : Sums.Fault(Tables, answer) is not null ? $"the PC added it up, {string.Join("; ", Sums.Right(Tables))}" : Order?.Fault(answer) is not null ? $"the PC compared the values, {Order.Text}" : Range is { } r && !r.Told(answer) ? $"the PC counted the names. {r.Text}" : GivesResult(answer) ? null : $"the PC worked it out, {Sum}";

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

/// <summary>A price in a paper that also gives a discount.</summary>
/// <param name="Met">Whether the condition for it is met, when code can see that by the days. Null when nobody but him can say.</param>
internal sealed record Reduced(string Text, decimal Full, decimal Less, bool? Met)
{
    public string? Fault(string answer)
    {
        var said = FactReader.Of(answer).Where(f => f.Amount is not null).ToList();
        bool Has(decimal d) => said.Any(s => s.StandsIn(Fact.Number(d.ToString("0.##", CultureInfo.InvariantCulture), ""), rounded: true));
        // A thing with several prices: of the other ones nothing is said here.
        if (!Has(Full) && !Has(Less)) return null;
        return Met == false ? Has(Full) ? null : $"The price in the answer is wrong. {Text}. Give the price that has to be paid." : Has(Less) ? null : $"The answer names the full price and leaves the discount to him. {Text}. Give the price that has to be paid.";
    }
}

/// <summary>Which questions need a sum or the calendar. The model is asked only for the way to the result, never for the result.</summary>
internal static partial class Reckoner
{
    public static bool AsksForSum(string question) => Sum().IsMatch(question);
    /// <summary>"How high was the deposit?" "Two months of rent." The rent stands in the same paper, so he can have the sum.</summary>
    public static IReadOnlyList<string> Months(string question, IEnumerable<(string From, string Text)> read)
    {
        if (!HowHigh().IsMatch(question)) return [];
        var all = new List<string>();
        foreach (var (from, text) in read)
            foreach (Match m in OfRent().Matches(text))
            {
                var n = int.TryParse(m.Groups["n"].Value, out var d) ? d : Array.IndexOf(Figures, m.Groups["n"].Value.ToLowerInvariant()) + 1;
                var of = m.Groups["w"].Value;
                // What one month costs, said once: "Rent: RM 2,850.00 a month".
                var one = text.Split('\n').Where(l => Glossary.Whole(of, l) && Monthly().IsMatch(l) && !OfRent().IsMatch(l)).SelectMany(l => Priced().Matches(l)).Select(p => decimal.TryParse(p.Groups["n"].Value, NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) ? v : 0).Where(v => v > 0).Distinct().ToList();
                if (n is 0 or > 60 || one is not [var month]) continue;
                all.Add($"{m.Value.Trim()} are {n} × {Calculator.Number(month)} = {Calculator.Number(n * month)} ({from})");
            }
        return [.. all.Distinct().Take(3)];
    }
    /// <summary>It says "two months of rent" and leaves the rest to him.</summary>
    public static string? Uncounted(IReadOnlyList<string> months, string answer) =>
        months.FirstOrDefault(f => OfRent().IsMatch(answer) && Result_().Match(f) is { Success: true } m && !FactReader.Of(answer).Any(a => FactReader.Of(m.Groups["n"].Value).Any(r => a.StandsIn(r, rounded: true)))) is { } one ? $"The answer leaves the sum to him. {one}. Say that sum as well." : null;
    private static readonly string[] Figures = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];
    [GeneratedRegex(@"\b(?:how\s+(?:much|high|big)|what\s+(?:is|was|are|were)|berapa)\b", How)] private static partial Regex HowHigh();
    [GeneratedRegex(@"\b(?<n>\d{1,2}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\s+months?['’]?\s+(?:of\s+)?(?:the\s+)?(?<w>rent|rental|fee|salary|instalment|sewa|yuran)\b", How)] private static partial Regex OfRent();
    [GeneratedRegex(@"\b(?:a|per|each|every|setiap|se)\s?(?:month|bulan)|\bmonthly\b|\bbulanan\b", How)] private static partial Regex Monthly();
    [GeneratedRegex(@"(?:RM|MYR|USD|SGD|\$|€)\s?(?<n>\d[\d,]*(?:\.\d+)?)", How)] private static partial Regex Priced();
    [GeneratedRegex(@"= (?<n>[\d,.]+) \(")] private static partial Regex Result_();
    public static bool IfOver(string question) => Overdue().IsMatch(question);
    [GeneratedRegex(@"\b(?:overdue|late|expired?|past due|still valid|too late|lewat|tamat|luput|tertunggak|masih sah)\b", How)] private static partial Regex Overdue();
    /// <summary>The difference between two prices is how far they are apart, and never less than nothing: 184,500 - 171,200 and not the other way round.</summary>
    public static (string Text, decimal Result) Apart(string question, string text, decimal result) =>
        Between().IsMatch(question) && TurnedRound().Match(text) is { Success: true } m ? ($"{m.Groups["b"].Value} - {m.Groups["a"].Value} = {m.Groups["r"].Value}", -result) : (text, result);
    [GeneratedRegex(@"\b(?:differ\w*|gap|apart|how much (?:more|less|cheaper|dearer|bigger|smaller)|beza|selisih)\b|வித்தியாச", How)] private static partial Regex Between();
    [GeneratedRegex(@"^\s*(?<a>[\d.,]+)\s*-\s*(?<b>[\d.,]+)\s*=\s*[-−](?<r>[\d.,]+)\s*$", RegexOptions.CultureInvariant)] private static partial Regex TurnedRound();
    public static bool InPercent(string question) => HowManyPercent().IsMatch(question);
    [GeneratedRegex(@"\b(?:how (?:many|much|big)|what|which|berapa)\b[^.?!\n]{0,30}(?:per ?cent|%|percentage|peratus)|\b(?:in|as a|by what) (?:per ?cent|percentage)\b|எத்தனை சதவீத", How)] private static partial Regex HowManyPercent();
    public static bool HowLong(string question) => Count().IsMatch(question) && !OfLeave().IsMatch(question);
    /// <summary>"How many days of leave does he have left?" are days that somebody may take, and nothing on the calendar.</summary>
    [GeneratedRegex(@"\b(?:days?|weeks?)\s+(?:of\s+)?(?:(?:annual|sick|medical|paid|unpaid)\s+)?(?:leaves?|holidays?|vacation|off|mc|work|overtime)\b|\b(?:leave|holiday|vacation|cuti)\b[^.?!\n]{0,40}\b(?:days?|hari|left|remain\w*|baki|tinggal)\b|\bhari\s+(?:cuti|kerja|mc)\b|விடுமுறை|விடுப்பு", How)] private static partial Regex OfLeave();
    [GeneratedRegex(@"\bhow (?:many (?:more )?(?:days|weeks|months)|long (?:until|till|before|is it (?:until|till)|do i have))\b|\bdays? (?:left|to go)\b|\bberapa hari\b|எத்தனை நாள்", How)] private static partial Regex Count();
    public static bool AsksSeveral(string question) => Asking().Count(question) > 1;
    [GeneratedRegex(@"\b(?:how much|how many|what|which|when|berapa|apa|bila|mana)\b|(?:,|\band\b)\s*(?:the\s+)?(?:total|sum|average|difference)\b|எவ்வளவு|எத்தனை", How)] private static partial Regex Asking();
    public static bool AsksForDays(string question) => Days().IsMatch(OfLeave().Replace(question, " "));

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

    /// <summary>
    /// "What would 20 chairs cost with delivery?" The quotation is for 10 at RM 79 each, with 10 percent off for 20 or more. Ten percent less than its total is the price of nothing at all.
    /// </summary>
    public static (string Text, decimal Result)? OfPieces(string question, IEnumerable<(string From, string Text)> read)
    {
        if (!Price().IsMatch(question) || HowManyOf().Matches(question) is not [var asked] || !int.TryParse(asked.Groups["n"].Value, out var n) || n is < 1 or > 100_000) return null;
        var thing = asked.Groups["w"].Value.TrimEnd('s');
        (string, decimal)? found = null;
        foreach (var (from, text) in read)
        {
            var lines = AtEach().Matches(text).Where(m => m.Groups["w"].Value.Contains(thing, StringComparison.OrdinalIgnoreCase)).ToList();
            if (lines is not [var one] || Amount(one.Groups["p"].Value) is not { } each || each <= 0) continue;
            if (found is not null) return null;
            var (sum, way) = (n * each, $"{Calculator.Number(n)} × {Calculator.Number(each)} = {Calculator.Number(n * each)}");
            if (Discount().Matches(text) is [var d] && decimal.TryParse(d.Groups["p"].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var p) && p is > 0 and < 100)
            {
                var line = text[(text.LastIndexOf('\n', d.Index) + 1)..].Split('\n')[0];
                // Any other condition than a number of pieces is his to judge.
                if (FromSoMany().Match(line) is { Success: true } many && int.TryParse(many.Groups["n"].Value, out var least))
                {
                    if (n >= least) { sum = Math.Round(sum * (100 - p) / 100, 2, MidpointRounding.AwayFromZero); way += $", less {p.ToString("0.##", CultureInfo.InvariantCulture)}% for {least} or more = {Calculator.Number(sum)}"; }
                    else way += $" (no discount, that begins at {least})";
                }
            }
            if (Brought().Match(text) is { Success: true } b && Amount(b.Groups["n"].Value) is { } freight && freight > 0)
            {
                if (WithIt().IsMatch(question)) { sum += freight; way += $", with delivery of {Calculator.Number(freight)} = {Calculator.Number(sum)}"; }
                else way += $" (without the delivery of {Calculator.Number(freight)})";
            }
            found = ($"{way} ({from})", sum);
        }
        return found;
        static decimal? Amount(string s) => decimal.TryParse(s.Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var a) ? a : null;
    }
    [GeneratedRegex(@"(?<![\d.,/])(?<n>\d{1,6})\s+(?:(?:more|new|such|of\s+(?:these|those|the)|student|office)\s+)*(?<w>\p{L}{3,})\b(?<!\b(?:days?|weeks?|months?|years?|hours?|minutes?|percent|january|february|march|april|may|june|july|august|september|october|november|december|hari|minggu|bulan|tahun))", How)] private static partial Regex HowManyOf();
    [GeneratedRegex(@"(?m)(?<![\d.,])\d{1,6}\s+(?<w>\p{L}[\p{L} -]{2,50}?)\s*(?:at|@|x|×|pada)\s*(?:RM|MYR|USD|\$)\s?(?<p>\d[\d,]*(?:\.\d{1,2})?)\s*(?:each|apiece|a\s+piece|per\s+(?:piece|unit)|/\s?(?:pc|unit)|se(?:biji|unit|buah))", How)] private static partial Regex AtEach();
    [GeneratedRegex(@"\b(?:for|from|of|untuk)\s+(?<n>\d{1,6})\s+(?:\p{L}+\s+)?(?:or\s+more|and\s+more|upwards|atau\s+lebih)|\b(?:at\s+least|minimum(?:\s+of)?|more\s+than)\s+(?<n>\d{1,6})\b", How)] private static partial Regex FromSoMany();
    [GeneratedRegex(@"(?m)^\s*(?:\d+:\s)?(?:delivery|freight|transport|shipping|penghantaran)\b[^\d\n]{0,20}(?:RM|MYR|USD|\$)\s?(?<n>\d[\d,]*(?:\.\d{1,2})?)", How)] private static partial Regex Brought();
    [GeneratedRegex(@"\b(?:deliver\w*|freight|transport|shipping|all\s+in|in\s+all|in\s+total|altogether|total|penghantaran|semua\s+sekali)\b", How)] private static partial Regex WithIt();

    /// <summary>Papers that give a discount, when he asks what somebody has to pay under some condition, or with that discount.</summary>
    public static IReadOnlyList<Reduced> Given(string question, IEnumerable<(string From, string Text)> read)
    {
        var all = new List<Reduced>();
        if (!Price().IsMatch(question) || !Condition().IsMatch(question)) return all;
        foreach (var (from, text) in read)
        {
            if (Discount().Matches(text) is not [var d] || !decimal.TryParse(d.Groups["p"].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var p) || p is <= 0 or >= 100) continue;
            var line = text[(text.LastIndexOf('\n', d.Index) + 1)..].Split('\n')[0];
            // The total of the paper. Without one, its only price.
            var totals = TotalLine().Matches(text).Select(m => Amount(m.Groups["n"].Value)).OfType<decimal>().Distinct().ToList();
            var prices = totals.Count > 0 ? totals : [.. Money().Matches(text).Select(m => Amount(m.Groups["n"].Value)).OfType<decimal>().Distinct()];
            if (prices is not [var full] || full <= 0) continue;
            var less = Math.Round(full * (100 - p) / 100, 2, MidpointRounding.AwayFromZero);
            var (off, was, now) = ($"{p.ToString("0.##", CultureInfo.InvariantCulture)}%", full.ToString("#,0.00", CultureInfo.InvariantCulture), less.ToString("#,0.00", CultureInfo.InvariantCulture));
            // "When the hotel signs before 15 January 2027", and he asks about 10 January.
            bool? met = null;
            var why = "";
            if (FactReader.Of(line).Where(f => f.Kind == "date").ToList() is [{ Whole: { } last }] && Until().Match(line) is { Success: true } until && FactReader.Of(question).Where(f => f.Kind == "date" && f.Day is not null).ToList() is [var asked] && In(asked, last) is { } day)
            {
                met = until.Groups["before"].Success ? day < last : day <= last;
                why = $"{day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} is {(day < last ? "before" : day > last ? "after" : "the same day as")} {last.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}, so ";
            }
            all.Add(new Reduced(met switch
            {
                true => $"{why}the discount of {off} counts: {off} less than RM {was} in {from} is RM {now}",
                false => $"{why}there is no discount any more, and the price in {from} stays RM {was}",
                _ => $"with the discount, {off} less than RM {was} in {from} is RM {now}",
            }, full, less, met));
        }
        return all.Count > 3 ? [] : all;

        static decimal? Amount(string s) => decimal.TryParse(s.Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var a) ? a : null;
        // "10 January" without a year: the one that is nearest to the last day.
        static DateOnly? In(Fact f, DateOnly near)
        {
            if (f.Whole is { } whole) return whole;
            if (f.Month is not { } month || f.Day is not { } d) return null;
            return Enumerable.Range(near.Year - 1, 3).Where(y => d <= DateTime.DaysInMonth(y, month)).Select(y => (DateOnly?)new DateOnly(y, month, d)).MinBy(x => Math.Abs(x!.Value.DayNumber - near.DayNumber));
        }
    }
    [GeneratedRegex(@"\b(?:how much|price|cost|costs|pay|pays|payable|total|berapa|harga|bayar\w*|kos|jumlah)\b|எவ்வளவு|விலை", How)] private static partial Regex Price();
    [GeneratedRegex(@"\b(?:if|when|with|after|discount\w*|rebate|kalau|jika|bila|dengan|selepas|diskaun|potongan)\b|தள்ளுபடி|என்றால்", How)] private static partial Regex Condition();
    [GeneratedRegex(@"\b(?:discount|rebate|diskaun|potongan)\b[^\n.\d]{0,24}(?<p>\d{1,2}(?:[.,]\d{1,2})?)\s*(?:%|per ?cent\b|peratus\b)|(?<![\d.,])(?<p>\d{1,2}(?:[.,]\d{1,2})?)\s*(?:%|per ?cent|peratus)\s+(?:early\s+(?:bird|payment)\s+)?(?:discount|rebate|off|diskaun|potongan)\b", How)] private static partial Regex Discount();
    [GeneratedRegex(@"(?m)^(?:\d+: )?\s*(?:grand\s+|sub-?)?(?:total|jumlah(?:\s+besar)?|மொத்தம்)\b[^\d\n]{0,40}(?<n>\d{1,3}(?:,\d{3})+(?:\.\d{1,2})?|\d+(?:\.\d{1,2})?)\s*(?:\||$)", How)] private static partial Regex TotalLine();
    [GeneratedRegex(@"\b(?:(?<before>before|sebelum)|until|till|by|within|latest|on or before|not later than|sehingga|hingga|sebelum atau pada|selewat-lewatnya)\b", How)] private static partial Regex Until();

    [GeneratedRegex(@"(?<!\d)(?<p>\d{1,3}(?:[.,]\d{1,2})?)\s*(?:%|percent\b|per cent\b|peratus\b|சதவீத\w*)(?<of>\s*(?:of|daripada|dari)\b)?", How)] private static partial Regex Percent();
    [GeneratedRegex(@"(?<sign>RM|MYR|USD|SGD|EUR|\$)\s?(?<n>\d{1,3}(?:,\d{3})+(?:\.\d{1,2})?|\d+(?:\.\d{1,2})?)(?![\d,]*\d)", How)] private static partial Regex Money();
    [GeneratedRegex(@"\b(?:cheaper|less|lower|off|discount\w*|reduc\w+|cuts?|decreas\w+|drop\w*|down|minus|rebate|diskaun|potong\w*|murah|kurang|turun)\b|தள்ளுபடி|குறைவ", How)] private static partial Regex Off();
    [GeneratedRegex(@"\b(?:more|higher|dearer|increas\w+|raise\w*|rises?|extra|on top|mark-?up|plus|add\w*|surcharge|sst|gst|vat|tax(?:es)?|up|naik|tambah\w*|lebih|cukai|mahal)\b|அதிக|கூடுதல", How)] private static partial Regex On();

    /// <summary>"How many eggs do I need for 3 butter cakes and 2 chiffons?", "do I have enough flour for 50 cakes?" Without a word of what it is about to do, the small model wrote (220 ÷ 5) × 4.</summary>
    public static bool Needs(string question) => Need().IsMatch(question);
    public static bool Enough(string question) => Enough_().IsMatch(question);
    [GeneratedRegex(@"\b(?:how\s+(?:much|many)\b[^?\n]{0,40}\b(?:need|needed|require[sd]?|use|take)\b[^?\n]{0,60}\b(?:for|to\s+make|to\s+bake|if)\b|berapa\b[^?\n]{0,40}\b(?:perlu|diperlukan)\b[^?\n]{0,60}\buntuk\b)", How)] private static partial Regex Need();
    [GeneratedRegex(@"\b(?:enough|sufficient|suffice|cukup|mencukupi)\b[^?\n]{0,60}\b(?:for|to|until|till|untuk)\b|\b(?:enough|cukup)\b[^?\n]{0,40}\d|போதுமா", How)] private static partial Regex Enough_();
    public const string PlanShape = "root ::= \"none\" | \"One: \" [^\\n]{5,170} \"\\nAll: \" [0-9(] [0-9+*/(). -]{0,120}";
    public const string Plan = """
        He asks how much is needed, or whether there is enough. Write two lines.
        One: how much one piece needs, for each kind that he names, as it stands in the results.
        All: only the calculation of all that is needed, without its result: the number of pieces that he names times what one piece needs, added up over the kinds. When it is in g or ml and the stock is in kg or litres, divide by 1000.
        Example. He asks whether 5 litres of paint are enough for 12 doors, and the results say that one door takes 300 ml. Then write:
        One: one door takes 300 ml
        All: 12 * 300 / 1000
        Only if the results do not say what one piece needs, write none.
        """;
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
            // Two lines, and only the second is the calculation.
            if (said?.LastIndexOf("All:", StringComparison.Ordinal) is >= 0 and var all) said = said[(all + 4)..].Trim();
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

using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>One thing in a text that can be compared: a number, a date, a time, or a name with a number in it such as DN150.</summary>
/// <param name="Said">As it stands in the text, letter by letter.</param>
/// <param name="Alt">The same amount written in another way: 6 percent is 0.06 in a table, and 3.2 million is 3200000.</param>
internal sealed record Fact(string Kind, string Value, int? Year, int? Month, int? Day, string Said, string? Alt = null)
{
    public static Fact Number(string value, string said, string? alt = null) => new("number", value, null, null, null, said, alt);
    public static Fact Date(int? y, int? m, int? d, string said) => new("date", "", y, m, d, said);

    /// <summary>"15 January" and "15 January 2027" are the same date, "15 January 2026" and "15 January 2027" are not. "November 2026" stands in "30 November 2026".</summary>
    public bool StandsIn(Fact o, bool rounded = false) => Kind == o.Kind && Kind switch
    {
        "date" => Month == o.Month && (Day is null || Day == o.Day) && (Year is null || o.Year is null || Year == o.Year),
        // Without am or pm, 5:00 can be both.
        "time" => Value == o.Value || (Day == 0 || o.Day == 0) && Value.Split(':')[1] == o.Value.Split(':')[1] && int.Parse(Value.Split(':')[0], CultureInfo.InvariantCulture) % 12 == int.Parse(o.Value.Split(':')[0], CultureInfo.InvariantCulture) % 12,
        "number" => Value == o.Value || Alt == o.Value || Value == o.Alt || rounded && Amount is { } mine && o.Amount is { } its && Math.Round(its, Decimals, MidpointRounding.AwayFromZero) == mine,
        _ => Value == o.Value,
    };

    public decimal? Amount => Kind == "number" && decimal.TryParse(Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) ? d : null;
    private int Decimals => Value.IndexOf('.', StringComparison.Ordinal) is >= 0 and var i ? Math.Min(28, Value.Length - i - 1) : 0;
    public DateOnly? Whole => Kind == "date" && Year is { } y && Month is { } m && Day is { } d && y is > 0 and < 9999 && d <= DateTime.DaysInMonth(y, m) ? new DateOnly(y, m, d) : null;
    public bool Equals(Fact? o) => o is not null && Kind == o.Kind && Value == o.Value && Year == o.Year && Month == o.Month && Day == o.Day;
    public override int GetHashCode() => HashCode.Combine(Kind, Value, Year, Month, Day);
}

/// <summary>Finds them, in English, Malay and Tamil, however they are written.</summary>
internal static partial class FactReader
{
    public static List<Fact> Of(string text)
    {
        var facts = new List<Fact>();
        // What was understood is taken out as a whole, so that the day of a date does not count as a number of its own.
        string Take(Regex r, string t, Func<Match, Fact?> make) => r.Replace(t, m => { if (make(m) is not { } f) return m.Value; facts.Add(f); return " ¦ "; });
        foreach (var r in (Regex[])[DayMonth(), MonthDay(), IsoDate(), SlashDate(), MonthYear()]) { var all = text; text = Take(r, text, m => IsName(m, all) ? null : DateOf(m)); }
        text = Take(HalfTime(), text, TimeOf);
        text = Take(PlainTime(), text, TimeOf);
        foreach (Match m in NumberToken().Matches(text))
        {
            var (before, body) = (m.Groups["before"].Value, m.Groups["body"].Value);
            var said = m.Value[..(m.Groups["body"].Index - m.Index + body.Length)];
            // "DN150" and "SC-1041" are names of something, "RM150" and "x4" are amounts.
            if (before.Length > 0 && !Unit().IsMatch(before)) { facts.Add(new Fact("code", Bare(before + body), null, null, null, said)); continue; }
            // "3-5 days" are two numbers. A number of a telephone, a bill or a house stays whole.
            if (Range().IsMatch(body)) { foreach (var part in body.Split('-', '–')) facts.Add(Fact.Number(part, said)); continue; }
            var value = Plain(body);
            facts.Add(Fact.Number(value, said, Other(value, m.Groups["after"].Value.ToLowerInvariant())));
        }
        return facts;
    }

    /// <summary>A paper says "three months", and the answer "3 months".</summary>
    public static IEnumerable<Fact> InWords(string line) => AnyWord().Matches(line).Select(m => Numerals.TryGetValue(m.Value, out var n) ? Fact.Number(n, m.Value) : null).OfType<Fact>();

    /// <summary>Only the letters and digits: "DN 150" and "DN150" are one name.</summary>
    public static string Bare(string s) => new([.. s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    /// <summary>Days of the week that stand beside a full date, with the date they are said to be.</summary>
    public static IEnumerable<(string Said, DayOfWeek Day, DateOnly Date)> Weekdays(string text) => WeekdayDate().Matches(text).Concat(DateWeekday().Matches(text))
        .Select(m => (m.Value, Day: Days.FirstOrDefault(d => d.Names.Contains(m.Groups["wd"].Value, StringComparer.OrdinalIgnoreCase)).Day, Date: Of(m.Groups["rest"].Value).FirstOrDefault()?.Whole)).Where(x => x.Date is not null).Select(x => (x.Value, x.Day, x.Date!.Value));

    /// <summary>184,500.00 and 184500 are one number, and so are 412.6 and 412.60.</summary>
    private static string Plain(string n)
    {
        if (Thousands().IsMatch(n)) n = n.Replace(",", "", StringComparison.Ordinal);
        if (OneDot().IsMatch(n)) n = n.TrimEnd('0').TrimEnd('.');
        var start = 0;
        while (start < n.Length - 1 && n[start] == '0' && char.IsAsciiDigit(n[start + 1])) start++;
        return n[start..];
    }

    private static string? Other(string value, string after)
    {
        if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) || d > 1_000_000_000) return null;
        decimal? v = after switch { "%" or "percent" or "per cent" or "peratus" => d / 100, "million" or "mil" or "juta" => d * 1_000_000, "thousand" or "ribu" => d * 1000, _ => null };
        return v?.ToString("0.############", CultureInfo.InvariantCulture);
    }

    /// <summary>"Kumar 16 Mei Ling 4": Mei is a person here, and not the month of May. The same with May Lee and Mac.</summary>
    private static bool IsName(Match m, string text) => !m.Groups["y"].Success && m.Groups["name"].Value.ToLowerInvariant() is ("mei" or "may" or "mac" or "jan" or "dis") && m.Index + m.Length is var end && end == m.Groups["name"].Index + m.Groups["name"].Length
        && end + 2 < text.Length && text[end] == ' ' && char.IsUpper(text[end + 1]) && char.IsLower(text[end + 2]);

    private static Fact? DateOf(Match m)
    {
        int? Whole(string g) => m.Groups[g].Success && int.TryParse(m.Groups[g].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        var month = Whole("m") ?? (m.Groups["name"].Success ? MonthOf(m.Groups["name"].Value) : null);
        var (day, year) = (Whole("d"), Whole("y"));
        if (year < 100) year += 2000;
        return month is null or < 1 or > 12 || day is < 1 or > 31 ? null : Fact.Date(year, month, day, m.Value.Trim());
    }

    private static Fact? TimeOf(Match m)
    {
        var h = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
        var min = m.Groups["min"].Success ? int.Parse(m.Groups["min"].Value, CultureInfo.InvariantCulture) : 0;
        var half = m.Groups["half"].Value.ToLowerInvariant();
        if (h > 23 || min > 59) return null;
        if (half is "pagi" || half.StartsWith('a')) h = h == 12 ? 0 : h;
        else if (half == "malam" && h == 12) h = 0;
        else if (half.Length > 0 && h < 12 && !(half.StartsWith("tengah", StringComparison.Ordinal) && h < 11)) h += 12;
        return new Fact("time", string.Create(CultureInfo.InvariantCulture, $"{h}:{min:00}"), null, null, half.Length > 0 || h > 12 ? 1 : 0, m.Value.Trim());
    }

    private static int? MonthOf(string name)
    {
        var n = name.TrimEnd('.').ToLowerInvariant();
        foreach (var (i, names) in Months) if (names.Contains(n)) return i;
        return null;
    }

    private static readonly Dictionary<string, string> Numerals = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zero"] = "0", ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4", ["five"] = "5", ["six"] = "6", ["seven"] = "7", ["eight"] = "8", ["nine"] = "9", ["ten"] = "10", ["eleven"] = "11", ["twelve"] = "12",
        ["thirteen"] = "13", ["fourteen"] = "14", ["fifteen"] = "15", ["sixteen"] = "16", ["eighteen"] = "18", ["twenty"] = "20", ["thirty"] = "30", ["forty"] = "40", ["fifty"] = "50", ["sixty"] = "60", ["ninety"] = "90",
        ["first"] = "1", ["second"] = "2", ["third"] = "3", ["fourth"] = "4", ["fifth"] = "5", ["seventh"] = "7", ["tenth"] = "10", ["once"] = "1", ["twice"] = "2", ["half"] = "50",
        ["satu"] = "1", ["dua"] = "2", ["tiga"] = "3", ["empat"] = "4", ["lima"] = "5", ["enam"] = "6", ["tujuh"] = "7", ["lapan"] = "8", ["sembilan"] = "9", ["sepuluh"] = "10", ["pertama"] = "1", ["kedua"] = "2", ["ketiga"] = "3",
        ["setahun"] = "1", ["sebulan"] = "1", ["seminggu"] = "1", ["sehari"] = "1", ["ஒரு"] = "1", ["ஒன்று"] = "1", ["இரண்டு"] = "2", ["மூன்று"] = "3", ["நான்கு"] = "4", ["ஐந்து"] = "5",
    };
    private static readonly (int Number, string[] Names)[] Months =
    [
        (1, ["january", "jan", "januari", "ஜனவரி"]), (2, ["february", "feb", "februari", "பிப்ரவரி"]), (3, ["march", "mar", "mac", "மார்ச்"]), (4, ["april", "apr", "ஏப்ரல்"]), (5, ["may", "mei", "மே"]), (6, ["june", "jun", "ஜூன்"]),
        (7, ["july", "jul", "julai", "ஜூலை"]), (8, ["august", "aug", "ogos", "ogo", "ஆகஸ்ட்"]), (9, ["september", "sept", "sep", "செப்டம்பர்"]), (10, ["october", "oct", "oktober", "okt", "அக்டோபர்"]), (11, ["november", "nov", "நவம்பர்"]), (12, ["december", "dec", "disember", "dis", "டிசம்பர்"]),
    ];
    private static readonly (DayOfWeek Day, string[] Names)[] Days =
    [
        (DayOfWeek.Sunday, ["sunday", "ahad", "ஞாயிறு", "ஞாயிற்றுக்கிழமை"]), (DayOfWeek.Monday, ["monday", "isnin", "திங்கள்", "திங்கட்கிழமை"]), (DayOfWeek.Tuesday, ["tuesday", "selasa", "செவ்வாய்", "செவ்வாய்க்கிழமை"]), (DayOfWeek.Wednesday, ["wednesday", "rabu", "புதன்", "புதன்கிழமை"]),
        (DayOfWeek.Thursday, ["thursday", "khamis", "வியாழன்", "வியாழக்கிழமை"]), (DayOfWeek.Friday, ["friday", "jumaat", "வெள்ளி", "வெள்ளிக்கிழமை"]), (DayOfWeek.Saturday, ["saturday", "sabtu", "சனி", "சனிக்கிழமை"]),
    ];

    private const string Month = @"(?<name>january|januari|jan|february|februari|feb|march|mac|mar|april|apr|may|mei|june|jun|july|julai|jul|august|ogos|ogo|aug|september|sept|sep|october|oktober|oct|okt|november|nov|december|disember|dec|dis|ஜனவரி|பிப்ரவரி|மார்ச்|ஏப்ரல்|மே|ஜூன்|ஜூலை|ஆகஸ்ட்|செப்டம்பர்|அக்டோபர்|நவம்பர்|டிசம்பர்)";
    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"(?<![\d.,])(?<d>\d{1,2})(st|nd|rd|th|hb)?([ \t\u00A0]+of)?[ \t\u00A0\-]+" + Month + @"(?![\p{L}\p{M}])\.?(,?[ \t\u00A0\-]+(?<y>\d{4})(?!\d))?", How)] private static partial Regex DayMonth();
    [GeneratedRegex(@"(?<![\p{L}\p{M}])" + Month + @"\.?[ \t\u00A0]+(?<d>\d{1,2})(?![\d:.]*\d)(st|nd|rd|th)?(,?[ \t\u00A0]+(?<y>\d{4})(?!\d))?", How)] private static partial Regex MonthDay();
    [GeneratedRegex(@"(?<![\p{L}\p{M}])" + Month + @"\.?,?[ \t\u00A0]+(?<y>\d{4})(?!\d)", How)] private static partial Regex MonthYear();
    [GeneratedRegex(@"(?<!\d)(?<y>\d{4})-(?<m>\d{2})-(?<d>\d{2})(?!\d)", How)] private static partial Regex IsoDate();
    [GeneratedRegex(@"(?<![\d/.\-])(?<d>\d{1,2})[/.\-](?<m>\d{1,2})[/.\-](?<y>\d{4}|\d{2})(?![\d/.\-]*\d)", How)] private static partial Regex SlashDate();
    [GeneratedRegex(@"(?<![\d:.,])(?<h>\d{1,2})([:.](?<min>\d{2}))?[ \t\u00A0]*(?<half>a\.m\.|p\.m\.|am\b|pm\b|pagi\b|petang\b|malam\b|tengah[ \t\u00A0]?hari\b)", How)] private static partial Regex HalfTime();
    [GeneratedRegex(@"(?<![\d:.,])(?<h>\d{1,2}):(?<min>\d{2})(:\d{2})?(?![\d:])", How)] private static partial Regex PlainTime();
    [GeneratedRegex(@"(?<![\p{L}\p{M}\d])((rm|myr|usd|sgd|eur|gbp)\s?)?(?<before>\p{L}*-?)(?<body>\d+([.,:\-/–]\d+)*)(\s*(?<after>%|percent|per cent|peratus|million|mil\b|juta|thousand|ribu))?", How)] private static partial Regex NumberToken();
    [GeneratedRegex(@"^(us|idr|inr|x|no|pg|p|q)-?$|^-$", How)] private static partial Regex Unit();
    [GeneratedRegex(@"^[1-9]\d{0,2}[\-–][1-9]\d{0,2}$")] private static partial Regex Range();
    [GeneratedRegex(@"^\d{1,3}(,\d{3})+(\.\d+)?$")] private static partial Regex Thousands();
    [GeneratedRegex(@"^\d+\.\d+$")] private static partial Regex OneDot();
    [GeneratedRegex(@"[\p{L}\p{M}]+")] private static partial Regex AnyWord();
    /// <summary>"28 December 2026 (Saturday)": the same the other way round.</summary>
    [GeneratedRegex(@"(?<![\d.,])(?<rest>\d{1,2}(?:st|nd|rd|th|hb)?[ \t\u00A0]+" + Month + @"(?:,?[ \t\u00A0]+\d{4})?)[ \t\u00A0]*(?:\(|,[ \t\u00A0]*)(?<wd>sunday|monday|tuesday|wednesday|thursday|friday|saturday|ahad|isnin|selasa|rabu|khamis|jumaat|sabtu|ஞாயிற்றுக்கிழமை|திங்கட்கிழமை|செவ்வாய்க்கிழமை|புதன்கிழமை|வியாழக்கிழமை|வெள்ளிக்கிழமை|சனிக்கிழமை|ஞாயிறு|திங்கள்|செவ்வாய்|புதன்|வியாழன்|வெள்ளி|சனி)(?![\p{L}\p{M}])", How)] private static partial Regex DateWeekday();
    [GeneratedRegex(@"(?<![\p{L}\p{M}])(?<wd>sunday|monday|tuesday|wednesday|thursday|friday|saturday|ahad|isnin|selasa|rabu|khamis|jumaat|sabtu|ஞாயிற்றுக்கிழமை|திங்கட்கிழமை|செவ்வாய்க்கிழமை|புதன்கிழமை|வியாழக்கிழமை|வெள்ளிக்கிழமை|சனிக்கிழமை|ஞாயிறு|திங்கள்|செவ்வாய்|புதன்|வியாழன்|வெள்ளி|சனி),?[ \t\u00A0]+(the[ \t\u00A0]+)?(?<rest>\d[^\n]{4,24})", How)] private static partial Regex WeekdayDate();
}

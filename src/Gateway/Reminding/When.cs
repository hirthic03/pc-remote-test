using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>How something comes back: every so many of a unit, or on certain days of the week.</summary>
/// <param name="Unit">minute, hour, day, week, month or year.</param>
/// <param name="Days">Only for weeks: 0 is Sunday.</param>
/// <param name="Day">Only for months and years: the day of the month he meant, also when a short month has none.</param>
public sealed record Every(string Unit, int N = 1, IReadOnlyList<int>? Days = null, int Day = 0)
{
    /// <summary>The next time after a moment, on the clock of this PC.</summary>
    public DateTime Next(DateTime at, DateTime after)
    {
        if (Unit is "minute" or "hour")
        {
            var step = Unit == "hour" ? TimeSpan.FromHours(N) : TimeSpan.FromMinutes(N);
            return at > after ? at : at + step * (Math.Floor((after - at) / step) + 1);
        }
        for (var i = 0; i < 4000; i++)
        {
            if (at > after && (Days is null || Days.Contains((int)at.DayOfWeek))) return at;
            at = Unit switch
            {
                "day" => at.AddDays(N),
                "week" => Days is null ? at.AddDays(7 * N) : at.AddDays(1),
                "month" => Month(at, N),
                _ => Month(at, 12 * N),
            };
        }
        return at;
    }

    /// <summary>The 31st: in April it is the 30th, and in May the 31st again.</summary>
    private DateTime Month(DateTime at, int n)
    {
        var first = new DateTime(at.Year, at.Month, 1, at.Hour, at.Minute, 0).AddMonths(n);
        return first.AddDays(Math.Min(Day == 0 ? at.Day : Day, DateTime.DaysInMonth(first.Year, first.Month)) - 1);
    }
}

/// <summary>A moment that he named, and where it stands in his words.</summary>
/// <param name="At">Null when it is over, see Over.</param>
/// <param name="Guessed">He gave no time of day, so a usual one was taken.</param>
/// <param name="Over">He named a day or a time that is over already.</param>
/// <param name="Half">He said five and not whether in the morning or in the afternoon.</param>
/// <param name="OnlyToday">He said today and no time. Nobody can guess that.</param>
internal sealed record Moment(int Index, int Length, DateTime? At, Every? Every, bool Guessed, DateTime? Over = null, bool OnlyToday = false, bool HasDay = false, bool Half = false)
{
    public int End => Index + Length;
}

/// <summary>
/// Reads "tomorrow at 9", "in 20 minutes", "every Monday at 8.30", "esok pukul 9 pagi" and "நாளை காலை 9 மணிக்கு" out of his words. Code does it, because a small model gets one date in ten wrong, and a reminder on the wrong day is worse than none.
/// </summary>
internal static partial class When
{
    private static readonly Dictionary<string, int> Numbers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a"] = 1, ["an"] = 1, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9, ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["fifteen"] = 15, ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["forty five"] = 45, ["forty-five"] = 45, ["ninety"] = 90, ["other"] = 2, ["second"] = 2, ["third"] = 3, ["a couple of"] = 2,
        ["satu"] = 1, ["dua"] = 2, ["tiga"] = 3, ["empat"] = 4, ["lima"] = 5, ["enam"] = 6, ["tujuh"] = 7, ["lapan"] = 8, ["sembilan"] = 9, ["sepuluh"] = 10,
        ["ஒரு"] = 1, ["இரண்டு"] = 2, ["மூன்று"] = 3, ["நான்கு"] = 4, ["ஐந்து"] = 5, ["பத்து"] = 10,
    };
    private static readonly string[][] Weekdays =
    [
        ["sunday", "sun", "ahad", "ஞாயிற்றுக்கிழமை", "ஞாயிறு"], ["monday", "mon", "isnin", "திங்கட்கிழமை", "திங்கள்கிழமை", "திங்கள்"], ["tuesday", "tue", "tues", "selasa", "செவ்வாய்க்கிழமை", "செவ்வாய்"], ["wednesday", "wed", "rabu", "புதன்கிழமை", "புதன்"],
        ["thursday", "thu", "thur", "thurs", "khamis", "வியாழக்கிழமை", "வியாழன்"], ["friday", "fri", "jumaat", "வெள்ளிக்கிழமை", "வெள்ளி"], ["saturday", "sat", "sabtu", "சனிக்கிழமை", "சனி"],
    ];
    private static readonly string[][] Months =
    [
        ["january", "jan", "januari", "ஜனவரி"], ["february", "feb", "februari", "பிப்ரவரி"], ["march", "mar", "mac", "மார்ச்"], ["april", "apr", "ஏப்ரல்"], ["may", "mei", "மே"], ["june", "jun", "ஜூன்"], ["july", "jul", "julai", "ஜூலை"], ["august", "aug", "ogos", "ஆகஸ்ட்"],
        ["september", "sept", "sep", "செப்டம்பர்"], ["october", "oct", "oktober", "அக்டோபர்"], ["november", "nov", "நவம்பர்"], ["december", "dec", "disember", "டிசம்பர்"],
    ];
    private static int Weekday(string w) => Array.FindIndex(Weekdays, d => d.Contains(w.ToLowerInvariant()));
    private static int Month(string w) => Array.FindIndex(Months, d => d.Contains(w.ToLowerInvariant())) + 1;
    private static int? Count(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : Numbers.TryGetValue(Regex.Replace(s.Trim(), @"\s+", " "), out n) ? n : null;

    /// <summary>One thing that was read: a day, a time, a part of the day, or how often.</summary>
    private sealed record Bit(int Index, int Length, string Kind)
    {
        public DateOnly? Day { get; init; }
        public int Hour { get; init; } = -1;
        public int Minute { get; init; }
        /// <summary>am, pm, or empty when he did not say.</summary>
        public string Half { get; init; } = "";
        public TimeSpan? In { get; init; }
        public Every? Every { get; init; }
        /// <summary>Without a year, the day is over in this one.</summary>
        public bool Rolled { get; init; }
        /// <summary>"On Friday" said on a Friday evening is the next one.</summary>
        public bool Weekday { get; init; }
        public int End => Index + Length;
    }

    private static readonly string[][] Hours =
    [
        [], ["one", "satu", "ஒன்று", "ஒரு"], ["two", "dua", "இரண்டு", "ரெண்டு"], ["three", "tiga", "மூன்று", "மூணு"], ["four", "empat", "நான்கு", "நாலு"], ["five", "lima", "ஐந்து", "அஞ்சு"], ["six", "enam", "ஆறு"], ["seven", "tujuh", "ஏழு"], ["eight", "lapan", "எட்டு"], ["nine", "sembilan", "ஒன்பது", "ஒம்பது"], ["ten", "sepuluh", "பத்து"], ["eleven", "sebelas", "பதினொன்று", "பதினோரு", "பதினொரு"], ["twelve", "dua belas", "பன்னிரண்டு", "பன்னிரெண்டு"],
    ];
    private static readonly Dictionary<string, int> Minutes = new(StringComparer.OrdinalIgnoreCase) { ["fifteen"] = 15, ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["forty-five"] = 45, ["forty five"] = 45, ["fifty"] = 50, ["ten"] = 10, ["suku"] = 15, ["setengah"] = 30, ["lima belas"] = 15, ["tiga puluh"] = 30, ["empat puluh lima"] = 45 };

    /// <summary>"At nine thirty", "pukul sembilan pagi", "காலை ஒன்பது மணிக்கு": what is spoken often comes in words. A time is written with digits, and nothing else is touched.</summary>
    public static string Digits(string text)
    {
        text = DayWords(text);
        static int Hour(string w) => Array.FindIndex(Hours, h => h.Contains(Regex.Replace(w.ToLowerInvariant(), @"\s+", " ")));
        text = InWords().Replace(text, m => Hour(m.Groups["h"].Value) is > 0 and var h ? $"{m.Groups["lead"].Value}{h}{(m.Groups["m"].Success && Minutes.TryGetValue(Regex.Replace(m.Groups["m"].Value, @"\s+", " "), out var min) ? $":{min:00}" : "")}{m.Groups["tail"].Value}" : m.Value);
        return TamilHour().Replace(text, m => Hour(m.Groups["h"].Value) is > 0 and var h ? $"{h}{(m.Groups["half"].Success ? ":30" : "")} மணிக்கு" : m.Value);
    }

    /// <summary>"The twenty third of december" becomes "23 December", and "7 january" gets its large letter.</summary>
    public static string DayWords(string text)
    {
        static int? Day(string w)
        {
            var p = Regex.Replace(w.ToLowerInvariant(), @"[\s-]+", " ").Split(' ');
            var one = Array.IndexOf(First, p[^1]) is >= 0 and var i ? i + 1 : Array.IndexOf(Plain_, p[^1]) is >= 0 and var k ? k + 1 : p[^1] is "twentieth" or "twenty" ? 20 : p[^1] is "thirtieth" or "thirty" ? 30 : 0;
            var all = p.Length == 1 ? one : (p[0] == "twenty" ? 20 : 30) + one;
            return one > 0 && all <= 31 && (p.Length == 1 || one < 10) ? all : null;
        }
        static string Large(string m) => char.ToUpperInvariant(m[0]) + m[1..].ToLowerInvariant();
        text = WordThenMonth().Replace(text, m => Day(m.Groups["d"].Value) is { } d ? $"{d} {Large(m.Groups["m"].Value)}" : m.Value);
        text = MonthThenWord().Replace(text, m => Day(m.Groups["d"].Value) is { } d ? $"{d} {Large(m.Groups["m"].Value)}" : m.Value);
        return SmallMonth().Replace(text, m => m.Groups["n"].Value + Large(m.Groups["m"].Value));
    }
    private static readonly string[] First = ["first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth", "eleventh", "twelfth", "thirteenth", "fourteenth", "fifteenth", "sixteenth", "seventeenth", "eighteenth", "nineteenth"];
    private static readonly string[] Plain_ = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
    private const string Ones = "first|second|third|fourth|fifth|sixth|seventh|eighth|ninth", OnesPlain = "one|two|three|four|five|six|seven|eight|nine";
    private const string InLetters = "(?:twenty|thirty)[\\s-]+(?:" + Ones + "|" + OnesPlain + ")|twentieth|thirtieth|twenty|thirty|" + Ones + "|tenth|eleventh|twelfth|thirteenth|fourteenth|fifteenth|sixteenth|seventeenth|eighteenth|nineteenth|" + OnesPlain + "|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen";
    private const string MonthName = "january|february|march|april|may|june|july|august|september|october|november|december";
    [GeneratedRegex(@"\b(?:the\s+)?(?<d>" + InLetters + @")\s+(?:of\s+)?(?<m>" + MonthName + @")\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex WordThenMonth();
    [GeneratedRegex(@"\b(?<m>" + MonthName + @")\s+(?:the\s+)?(?<d>(?:twenty|thirty)[\s-]+(?:" + Ones + ")|twentieth|thirtieth|" + Ones + @"|tenth|eleventh|twelfth|thirteenth|fourteenth|fifteenth|sixteenth|seventeenth|eighteenth|nineteenth)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex MonthThenWord();
    [GeneratedRegex(@"(?<n>\b\d{1,2}(?:st|nd|rd|th)?\s+(?:of\s+)?)(?<m>" + MonthName + @")\b", RegexOptions.CultureInvariant)] private static partial Regex SmallMonth();

    /// <summary>Every moment that he names, in the order in which it stands there.</summary>
    public static List<Moment> Read(string text, DateTime now)
    {
        var bits = new List<Bit>();
        void Add(Bit? b) { if (b is not null && !bits.Any(o => b.Index < o.End && o.Index < b.End)) bits.Add(b); }
        // The longer and clearer forms come first. What they took, no other form reads again.
        foreach (Match m in EachDate().Matches(text)) Add(int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture) is >= 1 and <= 31 and var d ? new Bit(m.Index, m.Length, "every") { Every = new Every("month", 1, null, d), Day = Coming(now, d) } : null);
        foreach (Match m in Work().Matches(text)) Add(Repeats(m));
        foreach (Match m in Often().Matches(text)) Add(Repeats(m));
        foreach (Match m in Ahead().Matches(text)) Add(In(m, now));
        foreach (Match m in Iso().Matches(text)) Add(Date(m, now));
        foreach (Match m in DayMonth().Matches(text)) Add(Date(m, now));
        foreach (Match m in MonthDay().Matches(text)) Add(Date(m, now));
        foreach (Match m in Slashed().Matches(text)) Add(Date(m, now));
        foreach (Match m in Clock().Matches(text)) Add(Time(m));
        foreach (Match m in Spoken().Matches(text)) Add(Said(m));
        foreach (Match m in Named().Matches(text)) Add(Near(m, now));
        foreach (Match m in WeekdayWord().Matches(text)) Add(OnWeekday(m, now));
        foreach (Match m in OnlyDay().Matches(text)) Add(int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture) is >= 1 and <= 31 and var d ? new Bit(m.Index, m.Length, "day") { Day = Coming(now, d) } : null);
        foreach (Match m in PartOfDay().Matches(text)) Add(Part(m));
        // "Tomorrow 9", "Friday 4 to call him": a bare number right behind a day, with nothing behind it that it could count.
        foreach (var d in bits.Where(b => b.Kind == "day" && b.In is null).ToList())
            if (Bare().Match(text, d.End) is { Success: true } n && n.Index == d.End && int.Parse(n.Groups["h"].Value, CultureInfo.InvariantCulture) is >= 0 and <= 24 and var h) Add(new Bit(n.Groups["h"].Index, n.Groups["h"].Length, "time") { Hour = h });
        bits.Sort((a, b) => a.Index.CompareTo(b.Index));
        // "tomorrow at 9", "on Friday, 9 am": what stands side by side is one moment.
        var all = new List<Moment>();
        for (var i = 0; i < bits.Count;)
        {
            var one = new List<Bit> { bits[i++] };
            while (i < bits.Count && Glue().IsMatch(text[one[^1].End..bits[i].Index]) && Fits(one, bits[i])) one.Add(bits[i++]);
            // "at noon", "on Friday": the little word belongs to it.
            var from = Lead().Match(text[..one[0].Index]) is { Success: true } lead ? lead.Index + (lead.Value.Length - lead.Value.TrimStart().Length) : one[0].Index;
            if (Together(one, now, from, one[^1].End - from) is { } moment) all.Add(moment with { HasDay = one.Any(b => b.Day is not null), Half = one.Any(b => b is { Kind: "time", Half: "", Hour: >= 1 and <= 11 }) && one.All(b => b.Kind == "time" || b.Hour < 0) });
        }
        return all;
    }

    /// <summary>Two times or two days are two moments. A part of the day may stand beside a time: "9 in the evening".</summary>
    private static bool Fits(List<Bit> have, Bit more) => more.Kind switch
    {
        "time" => have.All(b => b.Kind != "time") && have.All(b => b.In is null || b.In.Value.TotalDays >= 1 || b.Day is not null),
        "part" => have.All(b => b.Kind != "part"),
        "day" => have.All(b => b.Kind is not ("day" or "in")) || have.Any(b => b.Kind == "day") && have.All(b => b.Kind != "in") && have.First(b => b.Kind == "day").Day == more.Day,
        "every" => have.All(b => b.Kind is not ("every" or "in")),
        _ => false,
    };

    private static Moment? Together(List<Bit> bits, DateTime now, int index, int length)
    {
        var (clock, part, often) = (bits.FirstOrDefault(b => b.Kind == "time"), bits.FirstOrDefault(b => b.Kind == "part") ?? bits.FirstOrDefault(b => b.Kind != "time" && b.Hour >= 0), bits.FirstOrDefault(b => b.Kind == "every")?.Every);
        var day = bits.FirstOrDefault(b => b.Day is not null);
        now = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0);
        if (bits.FirstOrDefault(b => b.In is not null) is { } ahead && ahead.Day is null) return new Moment(index, length, now + ahead.In!.Value, null, false);
        if (often is { Unit: "minute" or "hour" } && clock is null) return new Moment(index, length, often.Next(now, now), often, false);
        // The part of the day says which nine is meant.
        var half = clock is { Half.Length: > 0 } ? clock.Half : part is { Hour: >= 0 } ? part.Hour < 12 ? "am" : "pm" : "";
        var (hour, minute, guessed, open) = clock is not null ? (clock.Hour, clock.Minute, false, false) : part is not null ? (part.Hour, part.Minute, true, false) : (9, 0, true, false);
        if (clock is not null && hour <= 12)
        {
            if (half == "am") hour = hour == 12 ? 0 : hour;
            // "At 12 tonight" and "12 malam" are midnight.
            else if (half == "pm") hour = hour == 12 ? part is { Hour: >= 20 } ? 24 : 12 : hour + 12;
            // At five: nobody wants to be reminded at five in the morning without saying so.
            else if (hour is >= 1 and <= 6) hour += 12;
            else open = hour is >= 7 and <= 11;
        }
        DateTime On(DateOnly d) => d.ToDateTime(TimeOnly.MinValue).AddHours(hour).AddMinutes(minute);
        var today = DateOnly.FromDateTime(now);
        if (often is not null)
        {
            if (often.Days is { Count: > 0 } or null && day is null) { var first = On(today); return new Moment(index, length, often.Next(first, now), often, guessed); }
            var begin = On(day?.Day ?? today);
            return new Moment(index, length, often.Next(begin, now), often.Unit is "month" or "year" && often.Day == 0 ? often with { Day = begin.Day } : often, guessed);
        }
        if (day is null)
        {
            // Only a time: the next one. "At 9" said at two in the afternoon is nine in the evening.
            var at = On(today);
            if (at <= now && open && at.AddHours(12) > now) at = at.AddHours(12);
            if (clock is null && at <= now) return new Moment(index, length, null, null, guessed, at);
            return new Moment(index, length, at <= now ? at.AddDays(1) : at, null, guessed);
        }
        var then = On(day.Day!.Value);
        if (day.Day == today && clock is null && part is null) return new Moment(index, length, null, null, true, OnlyToday: true);
        if (then <= now && day.Day == today && open && then.AddHours(12) > now) then = then.AddHours(12);
        if (then <= now && day.Weekday) then = then.AddDays(7);
        // "On 20 December" said on the 24th: a whole year ahead is hardly what he means.
        if (then <= now || day.Rolled && then - now > TimeSpan.FromDays(300)) return new Moment(index, length, null, null, guessed, day.Rolled && then > now ? then.AddYears(-1) : then);
        return new Moment(index, length, then, null, guessed);
    }

    // ------------------------------------------------------------------ the pieces

    private static Bit? Repeats(Match m)
    {
        Every? e;
        if (m.Groups["days"].Success) e = new Every("week", 1, [.. WeekdayWord().Matches(m.Groups["days"].Value).Select(d => Weekday(d.Groups["wd"].Value)).Where(d => d >= 0).Distinct().Order()]);
        else if (m.Groups["work"].Success) e = new Every("week", 1, [1, 2, 3, 4, 5]);
        else if (m.Groups["end"].Success) e = new Every("week", 1, [0, 6]);
        else if (m.Groups["part"].Success) return new Bit(m.Index, m.Length, "every") { Every = new Every("day"), Hour = PartHour(m.Groups["part"].Value) };
        else
        {
            var unit = Unit(m.Groups["u"].Value);
            var n = m.Groups["n"].Success ? Count(m.Groups["n"].Value) ?? 1 : 1;
            if (n is < 1 or > 1000) return null;
            // More often than every five minutes is no reminder any more.
            if (unit == "minute" && n < 5) return null;
            e = new Every(unit, n);
        }
        return e.Days is { Count: 0 } ? null : new Bit(m.Index, m.Length, "every") { Every = e };
    }

    private static string Unit(string u) => u.ToLowerInvariant() switch
    {
        var w when w.StartsWith("mini", StringComparison.Ordinal) || w.StartsWith("minu", StringComparison.Ordinal) || w.StartsWith("நிமி", StringComparison.Ordinal) || w is "min" or "mins" or "m" or "mnt" => "minute",
        var w when w.StartsWith('h') && !w.StartsWith("hari", StringComparison.Ordinal) || w.StartsWith("jam", StringComparison.Ordinal) || w.StartsWith("மணி", StringComparison.Ordinal) || w == "sejam" => "hour",
        var w when w.StartsWith('d') || w.StartsWith("hari", StringComparison.Ordinal) || w.StartsWith("நா", StringComparison.Ordinal) || w.StartsWith("தின", StringComparison.Ordinal) => "day",
        var w when w.StartsWith('w') || w.StartsWith("ming", StringComparison.Ordinal) || w.StartsWith("வார", StringComparison.Ordinal) => "week",
        var w when w.StartsWith("mo", StringComparison.Ordinal) || w.StartsWith("bul", StringComparison.Ordinal) || w.StartsWith("மாத", StringComparison.Ordinal) => "month",
        _ => "year",
    };

    private static Bit? In(Match m, DateTime now)
    {
        var half = m.Groups["half"].Success;
        var n = half ? 0 : m.Groups["one"].Success ? 1 : Count(m.Groups["n"].Value);
        if (n is null or > 5000) return null;
        var unit = m.Groups["one"].Success ? Unit(m.Groups["one"].Value.ToLowerInvariant() switch { "sejam" => "jam", "sehari" => "hari", "seminggu" => "minggu", "sebulan" => "bulan", var o => o }) : Unit(m.Groups["u"].Value);
        if (half) return new Bit(m.Index, m.Length, "in") { In = TimeSpan.FromMinutes(30) };
        var today = DateOnly.FromDateTime(now);
        try
        {
            return unit switch
            {
                "minute" => new Bit(m.Index, m.Length, "in") { In = TimeSpan.FromMinutes(n.Value) },
                "hour" => new Bit(m.Index, m.Length, "in") { In = TimeSpan.FromHours(n.Value) + (m.Groups["and"].Success ? TimeSpan.FromMinutes(30) : m.Groups["n2"].Success ? TimeSpan.FromMinutes(Count(m.Groups["n2"].Value) ?? 0) : TimeSpan.Zero) },
                "day" => new Bit(m.Index, m.Length, "day") { Day = today.AddDays(n.Value) },
                "week" => new Bit(m.Index, m.Length, "day") { Day = today.AddDays(7 * n.Value) },
                "month" => new Bit(m.Index, m.Length, "day") { Day = today.AddMonths(n.Value) },
                _ => new Bit(m.Index, m.Length, "day") { Day = today.AddYears(n.Value) },
            };
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static Bit? Date(Match m, DateTime now)
    {
        var (d, mo) = (int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture), m.Groups["mo"].Success ? Month(m.Groups["mo"].Value) : int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture));
        var said = m.Groups["y"].Success;
        var y = said ? int.Parse(m.Groups["y"].Value, CultureInfo.InvariantCulture) : now.Year;
        if (y < 100) y += 2000;
        if (mo is < 1 or > 12 || y is < 2000 or > 2200 || d < 1) return null;
        // 29 February without a year is the next one there is.
        if (!said && mo == 2 && d == 29) while (!DateTime.IsLeapYear(y)) y++;
        if (d > DateTime.DaysInMonth(y, mo)) return null;
        var day = new DateOnly(y, mo, d);
        var over = !said && day < DateOnly.FromDateTime(now);
        return new Bit(m.Index, m.Length, "day") { Day = over ? day.AddYears(1) : day, Rolled = over };
    }

    private static DateOnly Coming(DateTime now, int d)
    {
        var today = DateOnly.FromDateTime(now);
        for (var m = new DateOnly(today.Year, today.Month, 1); ; m = m.AddMonths(1))
            if (d <= DateTime.DaysInMonth(m.Year, m.Month) && new DateOnly(m.Year, m.Month, d) is var day && day >= today) return day;
    }

    private static Bit? Time(Match m)
    {
        var (h, min) = (int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture), m.Groups["min"].Success ? int.Parse(m.Groups["min"].Value, CultureInfo.InvariantCulture) : 0);
        var word = (m.Groups["half"].Value + m.Groups["before"].Value).Trim().ToLowerInvariant().Replace(".", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        if (h > 24 || min > 59 || h == 24 && min > 0) return null;
        // "12 malam" is midnight at the end of that day.
        if (h == 12 && word is "malam" or "tengahmalam" or "இரவு") (h, word) = (h == 12 ? 24 : h, h == 12 ? "" : word);
        var half = word switch { "" => "", "am" or "pagi" or "காலை" or "அதிகாலை" => "am", _ => "pm" };
        return h > 12 && half == "am" ? null : new Bit(m.Index, m.Length, "time") { Hour = h, Minute = min, Half = h > 12 || h == 0 ? "" : half };
    }

    private static Bit? Said(Match m)
    {
        if (m.Groups["noon"].Success) return new Bit(m.Index, m.Length, "time") { Hour = 12, Half = "pm" };
        if (m.Groups["midnight"].Success) return new Bit(m.Index, m.Length, "time") { Hour = 24 };
        var h = Count(m.Groups["h"].Value) ?? 0;
        if (h is < 1 or > 12) return null;
        var half = m.Groups["ap"].Value.ToLowerInvariant() switch { "" => "", var a => a.StartsWith('a') ? "am" : "pm" };
        var min = m.Groups["past"].Value.ToLowerInvariant() switch { "half past" => 30, "quarter past" => 15, _ => -15 };
        return min > 0 ? new Bit(m.Index, m.Length, "time") { Hour = h, Minute = min, Half = half } : new Bit(m.Index, m.Length, "time") { Hour = h == 1 ? 12 : h - 1, Minute = 45, Half = half.Length > 0 && h == 12 ? half == "pm" ? "am" : "pm" : h == 1 && half.Length == 0 ? "pm" : half };
    }

    private static Bit? Near(Match m, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        // Monday is the first day of the week.
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        DateOnly? day = m.Groups["today"].Success || m.Groups["tonight"].Success || m.Groups["this"].Success ? today : m.Groups["tomorrow"].Success ? today.AddDays(1) : m.Groups["after"].Success ? today.AddDays(2)
            : m.Groups["nextweek"].Success ? m.Groups["nwd"].Success ? monday.AddDays(7 + (Weekday(m.Groups["nwd"].Value) + 6) % 7) : monday.AddDays(7)
            : m.Groups["nextmonth"].Success ? new DateOnly(today.Year, today.Month, 1).AddMonths(1)
            : m.Groups["weekend"].Success ? today.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? today : monday.AddDays(5)
            : m.Groups["monthend"].Success ? new DateOnly(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month)) : null;
        if (day is null) return null;
        // "Tonight" is a day and a part of it.
        return new Bit(m.Index, m.Length, "day") { Day = day, Hour = m.Groups["tonight"].Success ? 20 : m.Groups["this"].Success ? PartHour(m.Groups["this"].Value) : -1 };
    }

    private static Bit? OnWeekday(Match m, DateTime now)
    {
        var wd = Weekday(m.Groups["wd"].Value);
        if (wd < 0) return null;
        var today = DateOnly.FromDateTime(now);
        var ahead = (wd - (int)today.DayOfWeek + 7) % 7;
        // "Next Friday" is the one of the next week, also when this week still has a Friday.
        if (m.Groups["next"].Success) { var monday = today.AddDays(7 - ((int)today.DayOfWeek + 6) % 7); return new Bit(m.Index, m.Length, "day") { Day = monday.AddDays((wd + 6) % 7) }; }
        return new Bit(m.Index, m.Length, "day") { Day = today.AddDays(ahead), Weekday = true };
    }

    private static int PartHour(string p) => p.Trim().ToLowerInvariant() switch
    {
        "morning" or "pagi" or "காலை" or "காலையில்" => 9, "afternoon" or "after lunch" or "மதியம்" or "பிற்பகல்" => 14, "tengah hari" => 12, "petang" or "மாலை" or "மாலையில்" => 17, "evening" => 19, "night" or "malam" or "இரவு" or "இரவில்" => 21, _ => 9,
    };
    private static Bit? Part(Match m) => m.Groups["eod"].Success ? new Bit(m.Index, m.Length, "part") { Hour = 17 } : new Bit(m.Index, m.Length, "part") { Hour = PartHour(m.Groups["part"].Value) };

    // ------------------------------------------------------------------ the words

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Not = @"(?<![\p{L}\p{M}\d])", End = @"(?![\p{L}\p{M}\d])";
    private const string Wd = @"(?:sundays?|mondays?|tuesdays?|wednesdays?|thursdays?|fridays?|saturdays?|sun|mon|tues?|wed|thu(?:rs?)?|fri|sat|ahad|isnin|selasa|rabu|khamis|jumaat|sabtu|ஞாயிற்றுக்கிழமை|ஞாயிறு|திங்கட்கிழமை|திங்கள்கிழமை|திங்கள்|செவ்வாய்க்கிழமை|செவ்வாய்|புதன்கிழமை|புதன்|வியாழக்கிழமை|வியாழன்|வெள்ளிக்கிழமை|வெள்ளி|சனிக்கிழமை|சனி)";
    private const string Mo = @"(?<mo>january|february|march|april|may|june|july|august|september|october|november|december|jan|feb|mar|apr|jun|jul|aug|sept?|oct|nov|dec|januari|februari|mac|mei|julai|ogos|oktober|disember|ஜனவரி|பிப்ரவரி|மார்ச்|ஏப்ரல்|மே|ஜூன்|ஜூலை|ஆகஸ்ட்|செப்டம்பர்|அக்டோபர்|நவம்பர்|டிசம்பர்)";
    private const string Num = @"\d{1,4}|a couple of|an?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|fifteen|twenty|thirty|forty(?:[ -]five)?|ninety|satu|dua|tiga|empat|lima|enam|tujuh|lapan|sembilan|sepuluh|ஒரு|இரண்டு|மூன்று|நான்கு|ஐந்து|பத்து";
    private const string Parts = @"morning|afternoon|evening|night|pagi|tengah hari|petang|malam|காலையில்|காலை|மதியம்|பிற்பகல்|மாலையில்|மாலை|இரவில்|இரவு";

    [GeneratedRegex(Not + @"(?:(?:(?:on\s+)?(?:every|each)|setiap|tiap(?:-tiap)?)\s+(?:hari\s+)?(?<days>" + Wd + @"(?:\s*(?:,|and|&|dan)\s*(?:and\s+|dan\s+)?(?:hari\s+)?" + Wd + @")*)|on\s+(?<days>(?:mondays|tuesdays|wednesdays|thursdays|fridays|saturdays|sundays)(?:\s*(?:,|and|&)\s*(?:and\s+)?(?:mondays|tuesdays|wednesdays|thursdays|fridays|saturdays|sundays))*)|ஒவ்வொரு\s+(?<days>" + Wd + @")(?:யும்|ும்)?|setiap\s+hari\s+(?<work>bekerja|kerja)|(?:every|each)\s+(?<end>weekend)|(?:every|each)\s+(?<part>morning|afternoon|evening|night)|setiap\s+(?<part>pagi|petang|malam)|(?:every|each|setiap|tiap(?:-tiap)?)\s+(?:(?<n>\d{1,3}|other|second|third|two|three|four|five|six|ten|fifteen|twenty|thirty|dua|tiga|empat)\s+)?(?<u>min(?:ute|it)?s?|hours?|days?|weeks?|months?|years?|jam|hari|minggu|bulan|tahun)|ஒவ்வொரு\s+(?<u>நாளும்|நாள்|வாரமும்|வாரம்|மாதமும்|மாதம்|ஆண்டும்)|(?<u>தினமும்|தினசரி|daily|weekly|monthly|yearly|annually)|once\s+an?\s+(?<u>day|week|month|year))" + End, How)] private static partial Regex Often();
    [GeneratedRegex(Not + @"(?:on\s+(?<work>weekdays|work(?:ing)?\s*days)|(?:every|each)\s+(?<work>weekday|work(?:ing)?\s*day)|(?:every|each)\s+day\s+(?<work>from\s+monday\s+(?:to|till|until)\s+friday)|(?<work>(?:from\s+)?monday\s+(?:to|till|until|-)\s+friday))" + End, How)] private static partial Regex Work();

    [GeneratedRegex(Not + @"(?:(?:on\s+)?(?:the\s+)?(?<d>\d{1,2})(?:st|nd|rd|th|hb)?\s+(?:of\s+)?(?:every|each)\s+month|(?:every|each)\s+(?<d>\d{1,2})(?:st|nd|rd|th)(?:\s+of\s+the\s+month)?|(?:every|each)\s+month\s+on\s+(?:the\s+)?(?<d>\d{1,2})(?:st|nd|rd|th)?|(?:pada\s+)?(?<d>\d{1,2})\s*hb\s+setiap\s+bulan|setiap\s+(?<d>\d{1,2})\s*hb(?:\s+bulan)?)" + End, How)] private static partial Regex EachDate();

    [GeneratedRegex(Not + @"(?:(?:in|after|within)\s+(?:(?<half>half\s+an?)\s+(?<u>hour)|(?:about\s+|another\s+)?(?<n>" + Num + @")\s*(?<u>min(?:ute)?s?|hours?|hrs?|h|m|days?|weeks?|months?|years?)(?:\s+(?<and>and\s+a\s+half)|\s*(?:and\s+)?(?<n2>\d{1,2})\s*(?:min(?:ute)?s?|m))?)|(?:(?<half>half\s+an)\s+(?<u>hour)|(?<n>" + Num + @")\s*(?<u>min(?:ute)?s?|hours?|hrs?|days?|weeks?|months?))\s+(?:from\s+now|later|from\s+today)"
        + @"|(?:dalam\s+(?:masa\s+)?|selepas\s+)(?:(?<half>setengah)\s+(?<u>jam)|(?<one>sejam|sehari|seminggu|sebulan)|(?<n>" + Num + @")\s*(?<u>minit|jam|hari|minggu|bulan))(?:\s+lagi)?|(?:(?<half>setengah)\s+(?<u>jam)|(?<one>sejam|sehari|seminggu|sebulan)|(?<n>" + Num + @")\s*(?<u>minit|jam|hari|minggu|bulan))\s+lagi"
        + @"|(?<half>அரை)\s*(?<u>மணி)\s*நேரத்தில்|(?<n>" + Num + @")\s*(?:(?<u>நிமிட|நிமிஷ)\S*(?:ில்|ுக்குள்|ுக்குப்)(?:\s*பிறகு)?|(?<u>மணி)\s*நேரத்(?:தில்|துக்குள்|திற்குள்|துக்குப்\s*பிறகு)|(?<u>நாள|நாட்கள|நாட்கள்|வாரத்த|வாரங்கள|மாதத்த|மாதங்கள)ில்))" + End, How)] private static partial Regex Ahead();

    [GeneratedRegex(Not + @"(?<y>\d{4})-(?<m>\d{1,2})-(?<d>\d{1,2})" + End, How)] private static partial Regex Iso();
    [GeneratedRegex(Not + @"(?:(?:" + Wd + @")\s*,?\s+)?(?:the\s+)?(?<d>\d{1,2})\s*(?:st|nd|rd|th|hb)?\s*(?:of\s+)?[ -]?" + Mo + @"(?:ல்|இல்)?(?:\s*,?[ -]?\s*(?<y>\d{4}))?" + End, How)] private static partial Regex DayMonth();
    [GeneratedRegex(Not + @"(?:(?:" + Wd + @")\s*,?\s+)?" + Mo + @"\s+(?:the\s+)?(?<d>\d{1,2})(?:st|nd|rd|th|ஆம் தேதி|ம் தேதி)?(?:\s*,?\s*(?<y>\d{4}))?(?!\s*(?::|\.\d|am|pm|மணி))" + End, How)] private static partial Regex MonthDay();
    [GeneratedRegex(@"(?<![\d./-])(?<d>\d{1,2})(?<s>[/.-])(?<m>\d{1,2})\k<s>(?<y>\d{4}|\d{2})(?![\d/-])|(?<![\d./-])(?<d>\d{1,2})/(?<m>\d{1,2})(?![\d/-])", How)] private static partial Regex Slashed();

    /// <summary>A bare number is a time only behind "at" and its like. "12.30" may also be a price.</summary>
    [GeneratedRegex(Not + @"(?:(?:(?:at|by|around|about|before|pukul|jam|@)\s*)?(?<h>\d{1,2})(?:[:.](?<min>\d{2}))?\s*(?<half>a\.?\s?m\b\.?|p\.?\s?m\b\.?|pagi|tengah\s+hari|tengah\s+malam|petang|malam)|(?:(?:at|by|around|about|before|pukul|jam)\s+|@\s*)?(?<!\brm\s?)(?<h>\d{1,2}):(?<min>\d{2})(?:\s*(?:hrs|h))?|(?:at|by|around|pukul|jam)\s+(?<h>\d{1,2})\.(?<min>\d{2})|(?:at|pukul)\s+(?<h>[01]\d|2[0-3])(?<min>[0-5]\d)(?:\s*(?:hrs|h|hours))?|(?:at|by|around|pukul|jam|@)\s*(?<h>\d{1,2})(?:\s*o['’]?\s?clock)?(?!\s*(?:%|percent|st\b|nd\b|rd\b|th\b|hb\b|/|-\s?\d|[.,:]\d|days?\b|weeks?\b|hours?\b|min|months?\b|years?\b|people|pieces|km|kg|" + "(?:january|february|march|april|may|june|july|august|september|october|november|december|jan|feb|mar|apr|jun|jul|aug|sep|oct|nov|dec)\\b" + @"))|(?<h>\d{1,2})\s*o['’]?\s?clock|(?<before>அதிகாலை|காலை|மதியம்|பிற்பகல்|மாலை|இரவு)?\s*(?<h>\d{1,2})(?:[:.](?<min>\d{2}))?\s*மணி(?:க்கு|யளவில்)?)(?![\p{L}\p{M}\d])", How)] private static partial Regex Clock();
    [GeneratedRegex(Not + @"(?:(?:at\s+)?(?<noon>noon|midday|mid-day|lunch\s?time)|(?:at\s+)?(?<midnight>midnight|tengah\s+malam|நள்ளிரவு)|(?:at\s+)?(?<past>half past|quarter past|quarter to)\s+(?<h>\d{1,2}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)(?:\s*(?<ap>a\.?m\.?|p\.?m\.?))?)" + End, How)] private static partial Regex Spoken();

    [GeneratedRegex(Not + @"(?:(?<after>(?:the\s+)?day\s+after\s+(?:tomorrow|tmrw?)|lusa|நாளை\s*மறுநாள்|நாளை\s*மறுதினம்)|(?<tonight>tonight|tonite|malam\s+ini|இன்று\s+இரவு|இன்றிரவு)|this\s+(?<this>morning|afternoon|evening)|(?<this>pagi|petang|tengah\s+hari)\s+ini|(?<today>today|later\s+today|hari\s+ini|இன்றைக்கு|இன்று)|(?<tomorrow>tomorrow|tmrw?|tomorow|tommorow|tommorrow|esok|besok|keesokan|நாளைக்கு|நாளை)"
        + @"|(?:on\s+)?(?<nwd>" + Wd + @")\s*,?\s+(?<nextweek>next\s+week|minggu\s+depan|minggu\s+hadapan)|(?<nextweek>next\s+week|minggu\s+depan|minggu\s+hadapan|அடுத்த\s+வாரம்)(?:\s*,?\s+(?:on\s+)?(?<nwd>" + Wd + @"))?|(?<nextmonth>next\s+month|bulan\s+depan|bulan\s+hadapan|அடுத்த\s+மாதம்)|(?:this\s+|on\s+the\s+|at\s+the\s+)(?<weekend>weekend)|(?:at\s+the\s+)?(?<monthend>end\s+of\s+(?:the|this)\s+month|month[\s-]end|hujung\s+bulan(?:\s+ini)?))" + End, How)] private static partial Regex Named();
    [GeneratedRegex(Not + @"(?:(?<next>next|அடுத்த)\s+|(?:this|coming|this\s+coming|hari)\s+)?(?<wd>" + Wd + @")(?:\s+(?<next>depan|hadapan)|\s+ini)?" + End, How)] private static partial Regex WeekdayWord();
    [GeneratedRegex(Not + @"(?:on\s+the\s+(?<d>\d{1,2})(?:st|nd|rd|th)?|(?:by\s+)?the\s+(?<d>\d{1,2})(?:st|nd|rd|th)|(?:pada\s+)?(?<d>\d{1,2})\s*hb(?:\s+(?:ini|bulan\s+ini))?|(?<d>\d{1,2})\s*(?:ஆம்|ம்)\s*தேதி)" + End, How)] private static partial Regex OnlyDay();
    [GeneratedRegex(Not + @"(?:(?:in\s+the\s+|at\s+|during\s+the\s+|waktu\s+|sebelah\s+)?(?<part>" + Parts + @"|after\s+lunch)|(?<eod>end\s+of\s+(?:the\s+)?(?:work(?:ing)?\s*)?day|eod|close\s+of\s+business|cob))" + End, How)] private static partial Regex PartOfDay();

    private const string HourWords = @"one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|dua belas|satu|dua|tiga|empat|lima|enam|tujuh|lapan|sembilan|sepuluh|sebelas";
    private const string MinuteWords = @"fifteen|twenty|thirty|forty(?:[ -]five)?|fifty|ten|suku|setengah|lima belas|tiga puluh|empat puluh lima";
    [GeneratedRegex(Not + @"(?:(?<lead>(?:at|by|around|about|before|pukul|jam)\s+)(?<h>" + HourWords + @")(?:\s+(?<m>" + MinuteWords + @"))?(?!\s+(?:minutes?|hours?|days?|weeks?|months?|years?|people|percent|ringgit|minit|hari|orang|minggu|bulan)\b)(?<tail>)|(?<lead>)(?<h>" + HourWords + @")(?:\s+(?<m>" + MinuteWords + @"))?(?<tail>\s*(?:a\.?m\b|p\.?m\b|o['’]?\s?clock\b|pagi\b|petang\b|malam\b|tengah\s+hari\b|in\s+the\s+(?:morning|afternoon|evening)\b)))" + End, How)] private static partial Regex InWords();
    [GeneratedRegex(Not + @"(?<h>ஒன்று|ஒரு|இரண்டு|ரெண்டு|மூன்று|மூணு|நான்கு|நாலு|ஐந்து|அஞ்சு|ஆறு|ஏழு|எட்டு|ஒன்பது|ஒம்பது|பத்து|பதினொன்று|பதினோரு|பதினொரு|பன்னிரண்டு|பன்னிரெண்டு)(?<half>\s*அரை|ரை)?\s*மணி(?!\s*நேர)(?:க்கு|யளவில்)?", How)] private static partial Regex TamilHour();
    [GeneratedRegex(@"\G\s*,?\s+(?<h>\d{1,2})(?=\s*(?:$|[,;!?]|\.\s|\.$|(?:to|for|that|about|and|remind|untuk|ingatkan|supaya|dan)\b))", How)] private static partial Regex Bare();
    [GeneratedRegex(@"^\s*(?:(?:,|-|on|at|the|in|by|around|about|starting(?:\s+from)?|from|begin(?:ning)?|pada|pukul|jam|waktu|mulai|bermula)\s*)*$", How)] private static partial Regex Glue();
    [GeneratedRegex(@"(?:^|\s)(?:(?:starting(?:\s+from)?|beginning|from|for|on|at|by|around|about|before|pada|untuk|mulai|bermula)\s+)+$", How)] private static partial Regex Lead();
}

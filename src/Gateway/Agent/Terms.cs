using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>"Valid for 60 days from 1 December 2026": on which day that ends, code works out by the calendar. The small model only repeated the 60 days when he asked until what date exactly.</summary>
internal static partial class Terms
{
    /// <summary>He asks for a day, or how long something holds.</summary>
    public static bool Wanted(string question) => Until().IsMatch(question);

    public static IReadOnlyList<string> Facts(IEnumerable<(string From, string Text)> read)
    {
        var all = new List<string>();
        // What code worked out itself is no paper. Read once more, "12 months from 1 March on end on 28 February" gave a second and wrong day.
        read = [.. read.Where(r => r.From != Proof.WorkedOut)];
        foreach (var (from, text) in read)
            foreach (Match m in Span().Matches(text).Concat(Later().Matches(text)))
            {
                var said = m.Groups["rest"].Value;
                if (FactReader.Of(said).FirstOrDefault(f => f.Whole is not null) is not { Whole: { } start } date || said.IndexOf(date.Said, StringComparison.Ordinal) is < 0 or > 4) continue;
                // "From 1 December 2026 for 60 days": the number has to stand right behind that date.
                if (m.Groups["for"].Success && said[(said.IndexOf(date.Said, StringComparison.Ordinal) + date.Said.Length)..].Trim(' ', ',').Length > 0) continue;
                var n = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
                if (n is 0 or > 3700 || End(start, n, m.Groups["u"].Value) is not { } end) continue;
                // An agreement "from 1 April 2026 for 24 months" runs until 31 March 2028: its first day counts with it.
                var line = text[(text.LastIndexOf('\n', m.Index) + 1)..].Split('\n')[0];
                if (Unit(m.Groups["u"].Value) is "month" or "year" && Running().IsMatch(line) && !Buying().IsMatch(line)) end = end.AddDays(-1);
                all.Add($"{n} {Unit(m.Groups["u"].Value)}{(n == 1 ? "" : "s")} from {start.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} end on {end.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} ({from})");
            }
        // "The agreement starts on 1 March 2026 and runs for 12 months": the first day counts with it, so the last one is 28 February 2027.
        foreach (var (from, text) in read)
            foreach (Match m in Runs().Matches(text))
            {
                if (FactReader.Of(m.Groups["rest"].Value).Where(f => f.Whole is not null).ToList() is not [{ Whole: { } start }]) continue;
                var n = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
                if (n is 0 or > 3700 || End(start, n, m.Groups["u"].Value)?.AddDays(-1) is not { } end) continue;
                all.Add($"{n} {Unit(m.Groups["u"].Value)}{(n == 1 ? "" : "s")} from {start.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} on end on {end.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} ({from})");
            }
        // "Pay within 30 days", "24 months from the date of purchase": the day it counts from is the one day that the paper holds.
        foreach (var (from, text) in read)
        {
            // The day on which the file was changed stands above its words and is not meant.
            if (FactReader.Of(FileRow().Replace(Evidence.Body(text), "")).Select(f => f.Whole).OfType<DateOnly>().Distinct().ToList() is not [var day]) continue;
            foreach (Match m in OfPaper().Matches(text))
            {
                var n = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
                if (n is 0 or > 3700 || End(day, n, m.Groups["u"].Value) is not { } end) continue;
                all.Add($"{n} {Unit(m.Groups["u"].Value)}{(n == 1 ? "" : "s")} from {day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} end on {end.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} ({from})");
            }
        }
        return [.. all.Distinct().Take(6)];
    }
    [GeneratedRegex(@"(?m)^\s*\d+\.\s.+\(\d[^)\n]*\)\s*$")] private static partial Regex FileRow();
    [GeneratedRegex(@"\b(?:within|in|net|terms?\s*:|dalam(?:\s+(?:tempoh|masa))?)\s+" + Time + @"(?!\s+(?:before|after|of\s+(?:notice|leave)|from\s+\d))|" + TimeAgain + @"\s+(?:from|after|since|dari|daripada|selepas)\s+(?:the\s+|its\s+)?(?:date\s+of\s+|day\s+of\s+|tarikh\s+)?(?:purchase|delivery|issue|invoice|this\s+(?:letter|invoice|bill|offer|quotation)|signing|receipt|installation|buying|pembelian|penghantaran|invois|bil|surat\s+ini)\b", How)] private static partial Regex OfPaper();

    [GeneratedRegex(@"\b(?:runs?|running|agreement|tenancy|contract|lease|term|period|insurance|licen[cs]e|subscription|membership|perjanjian|kontrak|sewa\w*|tempoh|lesen|insurans)\b", How)] private static partial Regex Running();
    [GeneratedRegex(@"\b(?:warranty|guarantee|purchase|waranti|jaminan)\b", How)] private static partial Regex Buying();

    /// <summary>"When do they pay out the money for December?" "On the 5th of the following month." That is 5 January 2027.</summary>
    public static IReadOnlyList<string> Following(string question, IEnumerable<(string From, string Text)> read, DateOnly today)
    {
        if (Named_().Matches(question).Select(m => Watch.Month(m.Value)).OfType<int>().Distinct().ToList() is not [var month]) return [];
        // The month with that name that is nearest to today.
        var first = Enumerable.Range(today.Year - 1, 3).Select(y => new DateOnly(y, month, 1)).MinBy(d => Math.Abs(d.DayNumber - today.DayNumber)).AddMonths(1);
        return [.. read.Where(r => r.From != Proof.WorkedOut).SelectMany(r => NextMonth().Matches(r.Text).Select(m => (r.From, Said: m.Value.Trim(), Day: int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture))))
            .Where(x => x.Day is > 0 and < 32).Select(x => $"for {CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month)}, {x.Said} is {new DateOnly(first.Year, first.Month, Math.Min(x.Day, DateTime.DaysInMonth(first.Year, first.Month))).ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} ({x.From})").Distinct().Take(3)];
    }
    /// <summary>It says "the following month" and leaves it to him which one that is.</summary>
    public static string? Unnamed(IReadOnlyList<string> following, string answer) => following.Count == 0 || !SaysNext().IsMatch(answer) || FactReader.Of(answer).Any(a => a.Kind == "date" && a.Day is not null && following.Any(f => FactReader.Of(f[(f.LastIndexOf(" is ", StringComparison.Ordinal) + 4)..]).Any(d => a.StandsIn(d)))) ? null
        : $"The answer leaves it to him which day that is. {string.Join("; ", following)}. Give that day.";
    [GeneratedRegex(@"\p{L}{3,}")] private static partial Regex Named_();
    [GeneratedRegex(@"\bthe\s+(?<n>\d{1,2})(?:st|nd|rd|th)\s+(?:day\s+)?of\s+(?:the\s+)?(?:following|next)\s+month\b|\b(?<n>\d{1,2})\s?(?:hb|haribulan)\s+bulan\s+(?:berikutnya|depan)\b", How)] private static partial Regex NextMonth();
    [GeneratedRegex(@"\b(?:following|next)\s+month\b|\bbulan\s+(?:berikutnya|depan)\b", How)] private static partial Regex SaysNext();

    /// <summary>"By when do I have to tell her that we want to renew?" "Three months before the end", and the end stands two lines above it: 31 May 2027.</summary>
    public static IReadOnlyList<string> Early(string question, IEnumerable<(string From, string Text)> read)
    {
        if (!Latest().IsMatch(question)) return [];
        var all = new List<string>();
        foreach (var (from, text) in read.Where(r => r.From != Proof.WorkedOut))
        {
            // The one day on which it ends: said so, or worked out from its beginning.
            var ends = Ends_().Matches(text).Select(m => FactReader.Of(m.Groups["rest"].Value).FirstOrDefault(f => f.Whole is not null)?.Whole).OfType<DateOnly>()
                .Concat(Facts([(from, text)]).Select(f => Counted().Match(f)).Where(m => m.Success).SelectMany(m => FactReader.Of(m.Groups["end"].Value)).Select(f => f.Whole).OfType<DateOnly>()).Distinct().ToList();
            if (ends is not [var end]) continue;
            foreach (Match m in Before().Matches(text))
            {
                var n = int.TryParse(m.Groups["n"].Value, out var d) ? d : Array.IndexOf(Figures, m.Groups["n"].Value.ToLowerInvariant()) + 1;
                if (n is 0 or > 400 || End(end, -n, m.Groups["u"].Value) is not { } day) continue;
                // One month before 31 August is the 31st of July, and three before the last of a month are the last of a month.
                if (Unit(m.Groups["u"].Value) == "month" && end.AddDays(1).Day == 1) day = new DateOnly(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month));
                all.Add($"{n} {Unit(m.Groups["u"].Value)}{(n == 1 ? "" : "s")} before {end.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} is {day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} ({from})");
            }
        }
        return [.. all.Distinct().Take(4)];
    }
    private static readonly string[] Figures = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];

    /// <summary>"At least 30 days before 14 February 2027": whatever the paper looks like, the counting is left to him.</summary>
    public static string? Behind(string question, string answer)
    {
        if (!Latest().IsMatch(question) && !Until().IsMatch(question)) return null;
        var days = FactReader.Of(answer).Select(f => f.Whole).OfType<DateOnly>().ToHashSet();
        foreach (Match m in BeforeDay().Matches(answer))
        {
            var n = int.TryParse(m.Groups["n"].Value, out var d) ? d : Array.IndexOf(Figures, m.Groups["n"].Value.ToLowerInvariant()) + 1;
            if (n is 0 or > 400 || FactReader.Of(m.Groups["rest"].Value).FirstOrDefault(f => f.Whole is not null)?.Whole is not { } last || End(last, m.Groups["after"].Success ? n : -n, m.Groups["u"].Value) is not { } day || days.Contains(day)) continue;
            return $"{n} {Unit(m.Groups["u"].Value)}{(n == 1 ? "" : "s")} {(m.Groups["after"].Success ? "after" : "before")} {last.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} is {day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}";
        }
        return null;
    }
    [GeneratedRegex(@"\b(?<n>\d{1,3}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\s+(?<u>days?|weeks?|months?|hari|minggu|bulan)\s+(?:before|prior\s+to|sebelum|(?<after>after|from|selepas|dari))\s+(?:the\s+)?(?<rest>[^\n.;]{6,30})", How)] private static partial Regex BeforeDay();

    /// <summary>He asks for the last day on which he still can, and the answer gives him the months.</summary>
    public static string? Uncounted(IReadOnlyList<string> early, string answer) =>
        early.Count == 0 || FactReader.Of(answer).Any(a => a.Whole is { } w && early.Any(f => EarlyDay().Match(f) is { Success: true } m && FactReader.Of(m.Groups["end"].Value).Any(d => d.Whole == w))) ? null
        : $"The answer leaves the counting to him. {string.Join("; ", early)}. Give that date as well.";
    [GeneratedRegex(@"^\d+ \w+ before .+? is (?<end>\d+ \w+ \d{4})", RegexOptions.CultureInvariant)] private static partial Regex EarlyDay();
    [GeneratedRegex(@"\b(?:by\s+when|when\b[^?.]{0,40}\b(?:latest|at\s+the\s+latest|tell|renew|cancel|give\s+notice|terminate|have\s+to|must)|until\s+when\b[^?.]{0,40}\b(?:tell|renew|cancel|terminate|notice)|how\s+(?:late|early)|latest\s+(?:day|date)|last\s+day\s+to|deadline\s+(?:to|for)|selewat-lewatnya|paling\s+lewat|bila\b[^?.]{0,40}\b(?:perlu|mesti|kena))\b", How)] private static partial Regex Latest();
    [GeneratedRegex(@"\b(?:ends?|expires?|terminates?|runs\s+(?:out|until)|valid\s+until|valid\s+from\s+[^\n]{6,24}?\s+to|period\s*:\s*[^\n]{6,24}?\s+to|end\s+date|tamat|berakhir|luput)\b\s*(?:on|at|:|pada|with|by)?\s*(?<rest>[^\n.;]{4,30})", How)] private static partial Regex Ends_();
    [GeneratedRegex(@"\b(?<n>\d{1,3}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\s*(?:\(\d+\)\s*)?(?:calendar\s+)?(?<u>days?|weeks?|months?|hari|minggu|bulan)['’]?s?\s+(?:(?:written|prior)\s+)?(?:notice\s+)?(?:before|prior\s+to|sebelum)\s+(?:the\s+|its\s+|this\s+)?(?:end|expir\w+|terminat\w+|(?:agreement|tenancy|contract|lease)\s+(?:ends|expires)|tamat|ia\s+tamat|berakhir)", How)] private static partial Regex Before();

    /// <summary>Said to the model before it answers.</summary>
    public static string Hint(IReadOnlyList<string> facts) => facts.Count == 0 ? "" : $" The PC has worked out by the calendar: {string.Join("; ", facts)}. Give that date, and not only the number of days.";

    /// <summary>The answer speaks of the 60 days and leaves it to him to count.</summary>
    public static string? Fault(IReadOnlyList<string> facts, string answer)
    {
        foreach (var f in facts)
            if (Counted().Match(f) is { Success: true } m && Regex.IsMatch(answer, $@"(?<!\d){m.Groups["n"].Value}\s*(?:-\s*)?(?:days?|weeks?|months?|years?|hari|minggu|bulan|tahun|நாள்|நாட்கள்|வார|மாத)", How, TimeSpan.FromSeconds(1)) && FactReader.Of(m.Groups["end"].Value) is [var end] && !FactReader.Of(answer).Any(a => a.Kind == "date" && a.Day is not null && a.StandsIn(end)))
                return $"The answer leaves the counting to him. {f}. Give that date.";
        // "Until 1 March 2027", and the last day is 28 February: it counted by itself, and one day too far.
        foreach (var f in facts)
            if (Counted().Match(f) is { Success: true } m && FactReader.Of(m.Groups["end"].Value) is [{ Whole: { } last }] && FactReader.Of(answer).Select(a => a.Whole).OfType<DateOnly>().ToList() is { Count: > 0 } days && !days.Contains(last) && days.Any(d => Math.Abs(d.DayNumber - last.DayNumber) <= 3))
                return $"The day in the answer is not right. {f}. Give that date.";
        return null;
    }

    /// <summary>"Valid for 60 days from 1 December 2026" in a list of dates: code puts the day behind it, (30 January 2027). Told to do it itself, the small model wrote the same once more.</summary>
    public static string Filled(string text)
    {
        foreach (var m in Span().Matches(text).Reverse())
        {
            var rest = m.Groups["rest"];
            if (FactReader.Of(rest.Value).FirstOrDefault(f => f.Whole is not null) is not { Whole: { } start } date || rest.Value.IndexOf(date.Said, StringComparison.Ordinal) is not (>= 0 and <= 4 and var at)) continue;
            var n = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
            if (n is 0 or > 3700 || End(start, n, m.Groups["u"].Value) is not { } end) continue;
            var behind = rest.Index + at + date.Said.Length;
            // Whoever has written the day already, on that line, needs no second one.
            var line = text[(text.LastIndexOf('\n', m.Index) + 1)..].Split('\n')[0];
            if (FactReader.Of(line).Any(d => d.Whole == end)) continue;
            // "19 January 2027 (60 days from 1 December 2026)": it counted by itself, and wrongly. The one other day on that line is the one it meant.
            if (FactReader.Of(line).Where(d => d.Whole is not null && d.Whole != start).DistinctBy(d => d.Whole).ToList() is [{ } wrong] && text.IndexOf(wrong.Said, text.LastIndexOf('\n', m.Index) + 1, StringComparison.Ordinal) is >= 0 and var there)
            {
                text = string.Concat(text.AsSpan(0, there), end.ToString("d MMMM yyyy", CultureInfo.InvariantCulture), text.AsSpan(there + wrong.Said.Length));
                continue;
            }
            text = text.Insert(behind, $" ({end.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)})");
        }
        return text;
    }

    /// <summary>"2. Offer Maju (19 January 2027)" further down in the same text: a day that it made up, beside the paper whose day code knows.</summary>
    /// <param name="read">Every day that stands in what was read.</param>
    public static string Mended(IReadOnlyList<string> facts, string text, IReadOnlySet<DateOnly> read)
    {
        var papers = facts.Select(f => f[(f.LastIndexOf('(') + 1)..].TrimEnd(')')).ToList();
        for (var i = 0; i < facts.Count; i++)
        {
            // Two different terms in one paper: then nobody knows which one the line means.
            if (papers.Count(p => p == papers[i]) > 1 || PaperNames.Own(papers[i]).Count == 0 || Counted().Match(facts[i]) is not { Success: true } m || FactReader.Of(m.Groups["end"].Value).FirstOrDefault(d => d.Whole is not null) is not { Whole: { } end }) continue;
            text = string.Join('\n', text.Split('\n').Select(l => PaperNames.Speaks(l, papers[i]) && FactReader.Of(l).Where(d => d.Whole is not null).ToList() is [{ Whole: { } day } one] && day != end && !read.Contains(day) ? l.Replace(one.Said, end.ToString("d MMMM yyyy", CultureInfo.InvariantCulture), StringComparison.Ordinal) : l));
        }
        return text;
    }

    /// <summary>He wants the days written into a file. "Valid until 31 January 2027" was written there, and 60 days from 1 December end on the 30th.</summary>
    /// <param name="files">The facts, each with the paper it comes from in brackets.</param>
    public static string? Unwritten(IReadOnlyList<string> files, string text)
    {
        foreach (var f in files)
            if (Counted().Match(f) is { Success: true } m && FactReader.Of(m.Groups["end"].Value).FirstOrDefault(d => d.Whole is not null) is { Whole: { } end } && !FactReader.Of(text).Any(d => d.Whole == end)
                && (Regex.IsMatch(text, $@"(?<!\d){m.Groups["n"].Value}\s*(?:-\s*)?(?:days?|weeks?|months?|years?|hari|minggu|bulan|tahun)", How, TimeSpan.FromSeconds(1)) || PaperNames.Speaks(text, f[(f.LastIndexOf('(') + 1)..].TrimEnd(')'))))
                return $"The PC has worked out by the calendar: {f}. Write exactly that date, and no other one. Use the same tool again with the whole text.";
        return null;
    }

    private static string Unit(string u) => u.ToLowerInvariant()[0] switch { 'd' or 'h' => "day", 'w' => "week", 'b' => "month", 't' or 'y' => "year", _ => u.StartsWith("mi", StringComparison.OrdinalIgnoreCase) ? "week" : "month" };
    private static DateOnly? End(DateOnly start, int n, string u)
    {
        try { return Unit(u) switch { "day" => start.AddDays(n), "week" => start.AddDays(7 * n), "month" => start.AddMonths(n), _ => start.AddYears(n) }; }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Time = @"(?<![\d.,])(?<n>\d{1,4})\)?\s*(?:calendar\s+)?(?<u>days?|weeks?|months?|years?|hari|minggu|bulan|tahun)\b";
    private const string TimeAgain = @"(?<![\d.,])(?<n>\d{1,4})\)?\s*(?:calendar\s+)?(?<u>days?|weeks?|months?|years?|hari|minggu|bulan|tahun)\b";
    [GeneratedRegex(Time + @"\s+(?:(?:starting|counted|beginning|bermula|dikira)\s+)?(?:from|after|since|as\s+(?:of|from)|starting|dari|daripada|selepas|bermula|mulai)\s+(?<rest>[^\n]{4,40})", How)] private static partial Regex Span();
    [GeneratedRegex(@"\b(?:from|since|starting|as of|dated|dari|mulai|bermula)\s+(?<rest>[^\n]{6,24}?)\s*,?\s+(?<for>for|selama)\s+(?:a\s+(?:period|term)\s+of\s+|tempoh\s+)?" + Time, How)] private static partial Regex Later();
    [GeneratedRegex(@"\b(?:starts?|started|begins?|began|commenc\w+|effective|runs?|bermula|mula|berkuat ?kuasa)\s+(?:on\s+|from\s+|pada\s+|dari\s+)?(?<rest>[^\n.;]{6,24}?)\s*,?\s+(?:and|dan)?\s*(?:it\s+)?(?:will\s+|shall\s+)?(?:run|last|continue|stand|hold|remain|is|be|berjalan|berlangsung|sah|adalah)\w*\s+(?:valid\s+|in\s+force\s+|in\s+effect\s+)?(?:for|selama|untuk)\s+(?:a\s+(?:period|term)\s+of\s+|tempoh\s+)?" + Time, How)] private static partial Regex Runs();
    [GeneratedRegex(@"^(?<n>\d+) \w+ from .+? end on (?<end>\d+ \w+ \d{4})", RegexOptions.CultureInvariant)] private static partial Regex Counted();
    [GeneratedRegex(@"\b(?:valid\w*|validity|until|till|expir\w*|ends?|ending|deadline|due|longer|longest|shorter|shortest|sooner|earlier|later|last day|dates?|when|sah|tamat|luput|bila|tarikh|hingga|sehingga|tempoh|warranty|guarantee|waranti|jaminan|still\s+(?:valid|under|covered|good))\b|எப்போது|வரை|தேதி|முடிய", How)] private static partial Regex Until();
}

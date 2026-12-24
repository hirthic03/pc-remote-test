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
        foreach (var (from, text) in read)
            foreach (Match m in Span().Matches(text).Concat(Later().Matches(text)))
            {
                var said = m.Groups["rest"].Value;
                if (FactReader.Of(said).FirstOrDefault(f => f.Whole is not null) is not { Whole: { } start } date || said.IndexOf(date.Said, StringComparison.Ordinal) is < 0 or > 4) continue;
                // "From 1 December 2026 for 60 days": the number has to stand right behind that date.
                if (m.Groups["for"].Success && said[(said.IndexOf(date.Said, StringComparison.Ordinal) + date.Said.Length)..].Trim(' ', ',').Length > 0) continue;
                var n = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
                if (n is 0 or > 3700 || End(start, n, m.Groups["u"].Value) is not { } end) continue;
                all.Add($"{n} {Unit(m.Groups["u"].Value)}{(n == 1 ? "" : "s")} from {start.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} end on {end.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} ({from})");
            }
        return [.. all.Distinct().Take(6)];
    }

    /// <summary>Said to the model before it answers.</summary>
    public static string Hint(IReadOnlyList<string> facts) => facts.Count == 0 ? "" : $" The PC has worked out by the calendar: {string.Join("; ", facts)}. Give that date, and not only the number of days.";

    /// <summary>The answer speaks of the 60 days and leaves it to him to count.</summary>
    public static string? Fault(IReadOnlyList<string> facts, string answer)
    {
        foreach (var f in facts)
            if (Counted().Match(f) is { Success: true } m && Regex.IsMatch(answer, $@"(?<!\d){m.Groups["n"].Value}\s*(?:-\s*)?(?:days?|weeks?|months?|years?|hari|minggu|bulan|tahun|நாள்|நாட்கள்|வார|மாத)", How, TimeSpan.FromSeconds(1)) && FactReader.Of(m.Groups["end"].Value) is [var end] && !FactReader.Of(answer).Any(a => a.Kind == "date" && a.Day is not null && a.StandsIn(end)))
                return $"The answer leaves the counting to him. {f}. Give that date.";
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
            text = text.Insert(behind, $" ({end.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)})");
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
    [GeneratedRegex(Time + @"\s+(?:(?:starting|counted|beginning|bermula|dikira)\s+)?(?:from|after|since|as\s+(?:of|from)|starting|dari|daripada|selepas|bermula|mulai)\s+(?<rest>[^\n]{4,40})", How)] private static partial Regex Span();
    [GeneratedRegex(@"\b(?:from|since|starting|as of|dated|dari|mulai|bermula)\s+(?<rest>[^\n]{6,24}?)\s*,?\s+(?<for>for|selama)\s+(?:a\s+(?:period|term)\s+of\s+|tempoh\s+)?" + Time, How)] private static partial Regex Later();
    [GeneratedRegex(@"^(?<n>\d+) \w+ from .+? end on (?<end>\d+ \w+ \d{4})", RegexOptions.CultureInvariant)] private static partial Regex Counted();
    [GeneratedRegex(@"\b(?:valid\w*|validity|until|till|expir\w*|ends?|ending|deadline|due|longer|longest|shorter|shortest|sooner|earlier|later|last day|dates?|when|sah|tamat|luput|bila|tarikh|hingga|sehingga|tempoh)\b|எப்போது|வரை|தேதி|முடிய", How)] private static partial Regex Until();
}

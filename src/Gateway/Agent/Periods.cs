using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// "Do we do boat trips in January?" The paper says "No trips from 10 January to 28 February", and the answer was a plain no. Until the 9th there are trips. Which part of a month lies in such a time, code sees by the calendar.
/// </summary>
internal static partial class Periods
{
    /// <param name="Text">What the PC has worked out, in words.</param>
    /// <param name="Edges">The days of which one has to be named, because only a part of the month is meant. Empty when all of it is, or when he asks for one day.</param>
    internal sealed record Part(string Text, IReadOnlyList<DateOnly> Edges);

    public static IReadOnlyList<Part> Of(string question, IEnumerable<(string From, string Text)> read, DateOnly today)
    {
        if (!Whether().IsMatch(question)) return [];
        var past = Was().IsMatch(question);
        int Near(int month) => past ? month <= today.Month ? today.Year : today.Year - 1 : month >= today.Month ? today.Year : today.Year + 1;
        (DateOnly From, DateOnly To)? asked = null;
        var one = false;
        if (FactReader.Of(question).Where(f => f.Kind == "date" && f.Day is not null && f.Month is not null).ToList() is [var d]) { one = true; if ((d.Whole ?? Date(Near(d.Month!.Value), d.Month!.Value, d.Day!.Value)) is { } day) asked = (day, day); }
        else if (InMonth().Matches(question).Select(m => (Month: Watch.Month(m.Groups["m"].Value), Year: m.Groups["y"].Value)).Where(m => m.Month is not null).ToList() is [var m])
        {
            var first = new DateOnly(int.TryParse(m.Year, out var y) ? y : Near(m.Month!.Value), m.Month!.Value, 1);
            asked = (first, first.AddMonths(1).AddDays(-1));
        }
        if (asked is not { } his) return [];
        var all = new List<Part>();
        foreach (var (from, text) in read.Where(r => r.From != Proof.WorkedOut))
        {
            var spans = Spans(text, his.From.Year).ToList();
            // Without a year it comes again every year, and for one day the nearest of them counts.
            if (one) { all.AddRange(spans.GroupBy(s => s.Said).Select(g => new Part($"{Say(his.From)} lies {(g.Any(s => his.From >= s.From && his.From <= s.To) ? "inside" : "outside")} \"{g.Key}\" ({from})", []))); continue; }
            foreach (var (said, a, b) in spans)
            {
                if (b < his.From || a > his.To) continue;
                var (first, last) = (a > his.From ? a : his.From, b < his.To ? b : his.To);
                var month = his.From.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
                if (first == his.From && last == his.To) { all.Add(new($"all of {month} lies inside \"{said}\" ({from})", [])); continue; }
                var free = new List<string>();
                if (first > his.From) free.Add(Days(his.From, first.AddDays(-1)));
                if (last < his.To) free.Add(Days(last.AddDays(1), his.To));
                all.Add(new($"\"{said}\" ({from}) covers only {Days(first, last)}. Outside of it: {string.Join(" and ", free)}", [.. new[] { first, last, first.AddDays(-1), last.AddDays(1) }.Where(x => x >= his.From && x <= his.To && x != his.From && x != his.To)]));
            }
        }
        // Many times in the papers: which one he means is for the model to say.
        return all.Count > 3 ? [] : [.. all.DistinctBy(p => p.Text)];
    }

    /// <summary>The answer speaks of the whole month, and only a part of it is meant.</summary>
    public static string? Fault(IReadOnlyList<Part> parts, string answer) => parts.Where(p => p.Edges.Count > 0).ToList() is { Count: > 0 } some && !FactReader.Of(answer).Any(a => a.Kind == "date" && some.Any(p => p.Edges.Any(e => a.Day == e.Day && a.Month == e.Month)))
        ? $"The answer speaks of the whole month. {string.Join("; ", some.Select(p => p.Text))}. Say until when and from when." : null;

    /// <summary>"From 10 January to 28 February", with or without a year, in the year that fits.</summary>
    private static IEnumerable<(string Said, DateOnly From, DateOnly To)> Spans(string text, int year)
    {
        foreach (var line in text.Split('\n').Where(l => l.Length < 400))
        {
            var days = FactReader.Of(line).Where(f => f.Kind == "date" && f.Day is not null && f.Month is not null).ToList();
            if (days.Count is < 2 or > 6) continue;
            for (var i = 0; i + 1 < days.Count; i++)
            {
                var (a, b) = (days[i], days[i + 1]);
                var at = line.IndexOf(a.Said, StringComparison.Ordinal);
                var next = at < 0 ? -1 : line.IndexOf(b.Said, at + a.Said.Length, StringComparison.Ordinal);
                if (next < 0 || !Until().IsMatch(line[(at + a.Said.Length)..next])) continue;
                foreach (var y in a.Year is { } own ? [own] : b.Year is { } its ? [its, its - 1] : new[] { year, year - 1 })
                {
                    if (Date(y, a.Month!.Value, a.Day!.Value) is not { } from || (b.Whole ?? Date(from.Year, b.Month!.Value, b.Day!.Value)) is not { } to) continue;
                    if (to < from) { if (b.Year is not null) continue; to = to.AddYears(1); }
                    // Longer than a year is no time of this kind.
                    if (to.DayNumber - from.DayNumber > 366) continue;
                    yield return (line[at..(next + b.Said.Length)], from, to);
                    if (a.Year is not null || b.Year is not null) break;
                }
            }
        }
    }

    private static DateOnly? Date(int y, int m, int d) => m is > 0 and < 13 && d > 0 && y is > 1900 and < 2200 && d <= DateTime.DaysInMonth(y, m) ? new DateOnly(y, m, d) : null;
    private static string Say(DateOnly d) => d.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
    private static string Days(DateOnly a, DateOnly b) => a == b ? Say(a) : $"{a.Day} to {Say(b)}";

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"^\W*(?:(?:and|so|but|ok(?:ay)?|hi|hey|dan)[\s,]+)*(?:do|does|did|is|are|was|were|can|could|will|would|may|shall|has|have|ada(?:kah)?|boleh(?:kah)?|buka(?:kah)?|apakah)\b|\b(?:open|closed|buka|tutup)\b", How)] private static partial Regex Whether();
    [GeneratedRegex(@"\b(?:did|was|were|had)\b", How)] private static partial Regex Was();
    [GeneratedRegex(@"\b(?:in|during|for|throughout|pada|dalam|bulan)\s+(?:bulan\s+)?(?<m>\p{L}{3,9})\b(?:\s+(?<y>20\d{2}))?", How)] private static partial Regex InMonth();
    [GeneratedRegex(@"^\s*(?:to|until|till|through|up\s+to|and|–|—|-|hingga|sampai|sehingga|dan)\s*(?:the\s+)?$", How)] private static partial Regex Until();
}

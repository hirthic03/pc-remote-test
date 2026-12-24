using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <param name="From">Where it was read: a file, or what was looked at.</param>
/// <param name="Rounded">A meter or a calculation, where "63 percent" is a fair word for 63.4. A paper is never rounded.</param>
/// <param name="Shown">What was carried out stands in the chat already and is not shown a second time.</param>
/// <param name="Result">A sum or a count of days that was made for this very question. It says more about its last number than any other line.</param>
public sealed record Quote(string From, string Text, bool Rounded = false, bool Shown = true, bool Result = false);

/// <summary>
/// The AI is not believed, it is checked. Every number, amount, date and time in an answer must stand in what was read, or in the owner's own words.
/// This is plain code: it compares, and it copies the lines out of the text itself. The model has no hand in it.
/// </summary>
/// <param name="Found">How many facts of the answer stand in what was read.</param>
/// <param name="Missing">Facts of the answer that stand nowhere. The model worked them out, or they are wrong.</param>
/// <param name="Lines">The lines that hold the facts, copied letter by letter. Without a fact, the lines that come closest.</param>
public sealed partial record Proof(int Found, IReadOnlyList<string> Missing, IReadOnlyList<Quote> Lines)
{
    private const int MostLines = 4, MostLetters = 240;
    public const string WorkedOut = "Worked out by the PC";

    /// <summary>For an answer without looking: the owner is told that nothing stands behind it.</summary>
    public static JsonObject Own() => new() { ["found"] = 0, ["own"] = true, ["missing"] = new JsonArray(), ["lines"] = new JsonArray() };

    public JsonObject ToJson() => new()
    {
        ["found"] = Found, ["own"] = false, ["missing"] = new JsonArray([.. Missing.Select(m => (JsonNode)m)]),
        ["lines"] = new JsonArray([.. Lines.Select(l => (JsonNode)new JsonObject { ["from"] = l.From, ["text"] = l.Text })]),
    };

    private sealed record Line(Quote From, string Text, List<Fact> Facts, string Bare, string? Head);

    /// <param name="read">What was read, each with the place it came from.</param>
    /// <param name="asked">What the owner wrote himself.</param>
    /// <param name="now">The clock that stood beside the question. Today's date is no fact out of a file.</param>
    public static Proof Of(string answer, IReadOnlyList<Quote> read, string asked, DateTimeOffset now)
    {
        answer = Marks().Replace(answer, "");
        var said = FactReader.Of(ListMark().Replace(answer, "")).Distinct().ToList();
        var his = FactReader.Of(asked).Concat(FactReader.InWords(asked)).ToList();
        var lines = read.SelectMany(LinesOf).ToList();
        bool In(Fact f, Line l) => f.Kind == "code" ? l.Bare.Contains(f.Value, StringComparison.Ordinal) : l.Facts.Any(o => f.StandsIn(o, l.From.Rounded));
        // How many things a list holds is counted here, and so is today.
        var free = read.SelectMany(r => { var n = r.Text.Split('\n').Count(l => Numbered().IsMatch(l)); return n > 0 ? [n] : Array.Empty<int>(); }).Append(now.Year).Select(n => Fact.Number(n.ToString(CultureInfo.InvariantCulture), ""))
            .Append(Fact.Date(now.Year, now.Month, now.Day, "")).Append(Fact.Date(now.Year, now.Month, null, "")).ToList();

        var (missing, proven) = (new List<string>(), new List<Fact>());
        foreach (var f in said)
        {
            if (lines.Any(l => In(f, l))) proven.Add(f);
            else if (!his.Any(o => f.StandsIn(o)) && !(f.Kind == "code" && FactReader.Bare(asked).Contains(f.Value, StringComparison.Ordinal)) && !free.Any(o => f.StandsIn(o))) missing.Add(f.Said);
        }
        foreach (var (text, day, date) in FactReader.Weekdays(answer)) if (date.DayOfWeek != day) missing.Add($"{FactReader.Of(text)[0].Said} (it is a {date.DayOfWeek})");

        // For each fact the line that speaks most of what question and answer speak of, so that a "7" is shown beside the right name.
        var topic = Topic(asked + " " + answer);
        var best = proven.Select(f => (Fact: (Fact?)f, Line: lines.Where(l => In(f, l)).GroupBy(l => Distance(f, l)).OrderBy(g => g.Key).First().MaxBy(l => (proven.Count(p => In(p, l)) * 2) + Topic(l.Text).Count(topic.Contains))!)).ToList();
        if (best.Count == 0) best = [.. Near(answer, asked, lines).Select(l => ((Fact?)null, l))];
        var quotes = new List<Quote>();
        // What proves most comes first.
        foreach (var (fact, line) in best.OrderByDescending(b => proven.Count(p => In(p, b.Line))))
            if (line.From.Shown && quotes.Count < MostLines && !quotes.Any(q => q.From == line.From.From && (fact is null ? q.Text.EndsWith(line.Text, StringComparison.Ordinal) : Holds(q, line, fact)))) quotes.Add(new Quote(line.From.From, (line.Head is { } head ? Cut(head, 0) + "\n" : "") + Cut(line.Text, fact is null ? 0 : Math.Max(0, line.Text.IndexOf(line.Facts.FirstOrDefault(o => fact.StandsIn(o, line.From.Rounded))?.Said ?? fact.Said, StringComparison.OrdinalIgnoreCase)))));
        return new Proof(proven.Count, [.. missing.Distinct().Take(6)], quotes);
    }

    /// <summary>
    /// Which line is the best proof. First the sum for its own result, then what stands in a file, then the line with the name and size of a file, then an order of values,
    /// and last how a search went: "16 files were looked into" proves nothing about 16 days of leave.
    /// </summary>
    private static int Distance(Fact f, Line l) => !l.From.Shown ? 4 : l.From.From == WorkedOut ? l.From.Result && f.Kind == "number" && l.Facts.LastOrDefault() is { } last && f.StandsIn(last, l.From.Rounded) ? 0 : 3 : FileLine().IsMatch(l.Text) ? 2 : 1;

    /// <summary>The lines of one piece. A row of a table knows its headings, because "2380 | 2026-12-05" alone does not say what the date is.</summary>
    private static IEnumerable<Line> LinesOf(Quote r)
    {
        var (head, cells) = ((string?)null, -1);
        foreach (var raw in r.Text.Split('\n'))
        {
            var l = ListMark().Replace(raw, "").Trim();
            if (l.Length == 0) continue;
            var now = l.Count(c => c == '|');
            var row = now > 0 ? RowNumber().Replace(l, "") : l;
            var facts = new List<Fact>([.. FactReader.Of(row), .. FactReader.InWords(row)]);
            var own = now > 0 && now == cells ? head : null;
            // The first row of a table is its heading if it holds no figures.
            if (now != cells) (head, cells) = (now > 0 && !facts.Any(f => f.Kind is "number" or "date" && f.Said.Any(char.IsAsciiDigit)) ? row : null, now);
            yield return new Line(r, row, facts, FactReader.Bare(row), own);
        }
    }

    /// <summary>Is the fact already to be seen in a quote of the same line?</summary>
    private static bool Holds(Quote q, Line line, Fact f) => line.Text.Contains(q.Text.Split('\n')[^1].Trim('…', ' '), StringComparison.Ordinal) && (f.Kind == "code" ? FactReader.Bare(q.Text).Contains(f.Value, StringComparison.Ordinal) : FactReader.Of(q.Text).Concat(FactReader.InWords(q.Text)).Any(o => f.StandsIn(o, line.From.Rounded)));

    /// <summary>An answer without any number still says something. Then the lines that speak of the same are shown.</summary>
    private static IEnumerable<Line> Near(string answer, string asked, List<Line> lines)
    {
        var (fresh, his) = (Topic(answer), Topic(asked));
        return lines.Where(l => l.From.Shown && !FileLine().IsMatch(l.Text)).Select(l => (Line: l, Hits: Topic(l.Text) is var t ? t.Count(fresh.Contains) + t.Count(his.Contains) : 0)).Where(x => x.Hits >= 2).OrderByDescending(x => x.Hits).DistinctBy(x => x.Line.Text).Take(2).Select(x => x.Line);
    }

    private static HashSet<string> Topic(string text) => LongWord().Matches(text).Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>A long line is cut around the fact, between two words.</summary>
    private static string Cut(string s, int at)
    {
        if (s.Length <= MostLetters) return s;
        var from = Math.Clamp(at - (MostLetters / 2), 0, s.Length - MostLetters);
        var to = from + MostLetters;
        if (from > 0) { var space = s.IndexOf(' ', from); if (space >= 0 && space < at) from = space + 1; }
        if (to < s.Length) { var space = s.LastIndexOf(' ', to - 1); if (space > at + 40) to = space; }
        return $"{(from > 0 ? "… " : "")}{s[from..to]}{(to < s.Length ? " …" : "")}";
    }

    /// <summary>What the calendar says about the dates in a text.</summary>
    internal static IReadOnlyList<string> Calendar(string text, DateOnly today, int most = 4) => [.. FactReader.Of(text).Select(f => f.Whole ?? Nearest(f, today)).OfType<DateOnly>().Distinct().Take(most).Select(d => (d.DayNumber - today.DayNumber) switch
    {
        0 => Day(d) + " is today.",
        1 => Day(d) + " is tomorrow, 1 day from today.",
        > 0 and var n => $"{Day(d)} is {n} days from today.",
        var n => $"{Day(d)} was {-n} {(n == -1 ? "day" : "days")} ago, so that day is over.",
    })];
    /// <summary>"Before 5 January" without a year means the one that is nearest.</summary>
    private static DateOnly? Nearest(Fact f, DateOnly today) => f is not { Kind: "date", Year: null, Month: { } m, Day: { } d } || d is < 1 or > 31 || m is < 1 or > 12 ? null
        : new[] { today.Year - 1, today.Year, today.Year + 1 }.Where(y => d <= DateTime.DaysInMonth(y, m)).Select(y => new DateOnly(y, m, d)).OrderBy(x => Math.Abs(x.DayNumber - today.DayNumber)).Cast<DateOnly?>().FirstOrDefault();
    private static string Day(DateOnly d) => d.ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"[*_`#]+")] private static partial Regex Marks();
    [GeneratedRegex(@"(?m)^\s*\d{1,3}[.)]\s+")] private static partial Regex ListMark();
    [GeneratedRegex(@"\((\d+ (bytes|KB)|[\d.]+ (MB|GB)), [^()]*\)(, (the whole file|part \d+ of \d+))?:?$")] private static partial Regex FileLine();
    [GeneratedRegex(@"^\d+: ")] private static partial Regex RowNumber();
    [GeneratedRegex(@"^\s*\d+\.\s")] private static partial Regex Numbered();
    [GeneratedRegex(@"[\p{L}\p{M}]{4,}")] private static partial Regex LongWord();
}

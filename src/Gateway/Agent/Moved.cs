using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// "The survey boat cannot come on 5 January. New date: 12 January 2027." The small model read this and wrote that the boat comes on 5 January. A day that a paper itself takes back is known to code, and an answer that still gives it is sent back.
/// </summary>
/// <param name="Line">The words of the paper.</param>
internal sealed partial record Moved(Fact Old, Fact New, string Line)
{
    public static IReadOnlyList<Moved> Of(IEnumerable<string> texts)
    {
        var all = new List<Moved>();
        foreach (var text in texts)
            foreach (var raw in text.Split('\n'))
            {
                if (raw.Length > 600 || !Speaks().IsMatch(raw)) continue;
                var days = FactReader.Of(raw).Where(f => f.Kind == "date" && f.Day is not null).Select(f => (Fact: f, At: raw.IndexOf(f.Said, StringComparison.Ordinal))).Where(f => f.At >= 0).OrderBy(f => f.At).ToList();
                for (var i = 0; i + 1 < days.Count; i++)
                {
                    var (a, b) = (days[i], days[i + 1]);
                    var (before, between) = (raw[Math.Max(0, a.At - 70)..a.At], raw[Math.Min(b.At, a.At + a.Fact.Said.Length)..b.At]);
                    if (between.Length > 90) continue;
                    // "Not on 5 January. New date: 12 January", "moved from 5 January to 7 January", "on 12 January instead of 5 January"
                    if (Off().IsMatch(before) && Anew().IsMatch(between) || From().IsMatch(before) && To().IsMatch(between)) Add(a.Fact, b.Fact, raw);
                    else if (Instead().IsMatch(between)) Add(b.Fact, a.Fact, raw);
                }
            }
        return all;

        void Add(Fact old, Fact anew, string line) { if (!(old.Month == anew.Month && old.Day == anew.Day) && all.Count < 8) all.Add(new Moved(old, anew, line.Trim())); }
    }

    /// <summary>The answer gives the day that no longer holds, and not the new one.</summary>
    public string? Fault(string question, string answer)
    {
        var said = FactReader.Of(answer).Where(f => f.Kind == "date" && f.Day is not null).ToList();
        // He speaks of the old day himself: "why not on 5 January?"
        if (!said.Any(Is(Old)) || said.Any(Is(New)) || FactReader.Of(question).Any(Is(Old))) return null;
        return $"{Old.Said} no longer holds. The paper says: \"{PathRules.Cut(Line)}\" So it is {New.Said}. Give that day.";
        static Func<Fact, bool> Is(Fact d) => f => f.Month == d.Month && f.Day == d.Day && (f.Year is null || d.Year is null || f.Year == d.Year);
    }

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(?:can(?:not|['’]t)|not|no longer|won['’]?t|mov\w+|postpon\w+|shift\w*|chang\w+|reschedul\w+|delay\w*|brought forward|instead|cancel\w*|tidak|tak|bukan|pindah\w*|ubah|diubah|tangguh\w*|ditangguh\w*|ganti)\b|மாற்ற|முடியாது|ஒத்தி", How)] private static partial Regex Speaks();
    [GeneratedRegex(@"\b(?:can(?:not|['’]t)|not|no longer|won['’]?t|cancel\w*|tidak|tak|bukan)\b[^\n]*$|முடியாது[^\n]*$", How)] private static partial Regex Off();
    [GeneratedRegex(@"\b(?:new\s+(?:date|day|time)|now|instead|but|moved?\s+to|postponed\s+(?:to|until)|rather|tarikh\s+bahr?u|baharu|sebaliknya|tetapi)\b|புதிய", How)] private static partial Regex Anew();
    [GeneratedRegex(@"\b(?:mov\w+|postpon\w+|shift\w*|chang\w+|reschedul\w+|delay\w*|brought\s+forward|pindah\w*|ubah|diubah|tangguh\w*|ditangguh\w*)\b[^\n]*\b(?:from|dari|daripada)\s+(?:the\s+|\p{L}+day,?\s+)?$", How)] private static partial Regex From();
    [GeneratedRegex(@"^[^\n]{0,40}\b(?:to|until|ke|kepada)\b", How)] private static partial Regex To();
    [GeneratedRegex(@"\b(?:instead\s+of|and\s+not(?:\s+on)?|not\s+on|bukan|ganti)\s+(?:on\s+|the\s+)?$", How)] private static partial Regex Instead();
}

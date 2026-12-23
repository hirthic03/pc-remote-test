using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// "Which is cheaper", "who owes the most", "who took more than 8 days": the model only lists the values, and code does the comparing.
/// Left to itself, the small model once named the dearer offer as the cheaper one, and once forgot one of two people.
/// </summary>
/// <param name="Text">The order in words, for the model and for the owner.</param>
/// <param name="Winner">The one he asks for, if the question says which end he means.</param>
/// <param name="Must">Everyone who is more or less than the number in his question.</param>
/// <param name="All">All names that were compared.</param>
internal sealed partial record Ranking(string Text, string? Winner, IReadOnlyList<string> Must, IReadOnlyList<string> All)
{
    public const int Most = 20;
    /// <summary>One line for each: a name, then = and a value. Without brackets and quotes, or the small model writes its actions in between.</summary>
    public const string Shape = "root ::= line (\"\\n\" line){0,19}\nline ::= [^=\\n{}\":/\\\\<>\\[\\] ] [^=\\n{}\":/\\\\<>\\[\\]]{0,50} \" = \" [^=\\n{}\"]{1,40}";

    /// <summary>A word that only says which end he means, such as "latest" or "paling".</summary>
    public static bool IsOrderWord(string word) => Order().IsMatch(word) || Time().IsMatch(word) || Quantity().IsMatch(word) || High().IsMatch(word) || Low().IsMatch(word);

    public static bool AsksFor(string question) => Order().IsMatch(question) || Turn().IsMatch(question);

    /// <summary>
    /// "date" when he asks who comes first in time, "amount" when he asks for more or less, null when it can be both.
    /// Asked "which customer has to pay first", the small model once listed the amounts, and the smallest debt won over the earliest day.
    /// </summary>
    public static string? Wanted(string question) => (Time().IsMatch(question), Quantity().IsMatch(question)) switch { (true, false) => "date", (false, true) => "amount", _ => null };

    /// <summary>Null when a value was not read, when they are not of one kind or not of the kind he asks for, or when the list may be cut off.</summary>
    /// <param name="most">So many rows and more may be cut off. A table that code has read is never cut off.</param>
    /// <param name="today">"Next" is the first day that is not over yet.</param>
    public static Ranking? Of(string question, string listed, IReadOnlyList<ChatLine> lines, DateOnly? today = null, int most = Most)
    {
        var wanted = Wanted(question);
        var rows = listed.Split('\n').Select(l => l.Split(" = ", 2)).Where(p => p.Length == 2).Select(p => (Name: Tame(p[0]), Value: Tame(p[1]))).Where(p => p.Name.Length > 0).Distinct()
            // The small model likes to begin with a sentence.
            .SkipWhile(p => FactReader.Of(p.Value).Count == 0).ToList();
        if (rows.Count < 2 || rows.Count >= most) return null;
        var texts = Checker.Reads(lines).Select(r => r.Text).ToList();
        var read = texts.SelectMany(t => FactReader.Of(t).Concat(FactReader.InWords(t))).ToList();
        // A name that stands nowhere, not even in his own words, is no name.
        texts.AddRange(lines.Where(l => l.Who == "you").Select(l => l.Text));
        texts.Add(question);
        if (rows.Any(v => Word().Matches(v.Name) is { Count: > 0 } own && !own.Any(w => texts.Any(t => t.Contains(w.Value, StringComparison.OrdinalIgnoreCase))))) return null;
        var known = rows.Select(v => (v.Name, v.Value, Fact: FactReader.Of(v.Value) is [var one] ? one : null)).ToList();
        if (rows.Any(v => v.Value.StartsWith('-')) || known.Any(v => v.Fact is null || !read.Any(o => v.Fact.StandsIn(o)))) return null;
        var names = known.Select(v => v.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string Row((string Name, string Value, Fact? Fact) v) => $"{v.Name}: {v.Value}";
        if (known.All(v => v.Fact!.Whole is not null))
        {
            if (wanted == "amount") return null;
            var dates = known.OrderBy(v => v.Fact!.Whole).ToList();
            if (today is { } now && Coming().IsMatch(question)) dates.RemoveAll(v => v.Fact!.Whole < now);
            if (dates.Count == 0) return null;
            if (dates.Count == 1) return new Ranking($"the only one that is still to come: {Row(dates[0])}", dates[0].Name, [], names) { Question = question };
            return new Ranking("the earliest first: " + InShort(dates.Select(Row)), Alone(question, dates, (a, b) => a.Fact!.Whole == b.Fact!.Whole), [], names) { Question = question };
        }
        if (wanted == "date") return null;
        // Two weeks and ten days, or ringgit and dollars, cannot be put in order like that.
        if (known.Any(v => v.Fact!.Amount is null) || rows.Select(v => Unit().Replace(v.Value, "").ToLowerInvariant()).Where(u => u.Length > 0).Distinct().Count() > 1) return null;
        var sorted = known.OrderBy(v => v.Fact!.Amount).ToList();
        var text = "the smallest first: " + InShort(sorted.Select(Row));
        if (Limit().Match(question) is { Success: true } m && FactReader.Of(m.Groups["n"].Value) is [{ Amount: { } limit }])
        {
            var (more, even) = (m.Groups["more"].Success, m.Groups["even"].Success);
            var must = sorted.Where(v => (more ? v.Fact!.Amount > limit : v.Fact!.Amount < limit) || even && v.Fact!.Amount == limit).Select(v => v.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (must.Count > 15) return null;
            return new Ranking($"{text}. {m.Value.Trim()}: {(must.Count == 0 ? "none of them" : string.Join(" and ", must))}", null, must, names);
        }
        return new Ranking(text, Alone(question, sorted, (a, b) => a.Fact!.Amount == b.Fact!.Amount), [], names) { Question = question };
    }

    /// <summary>A long order is shown by its two ends.</summary>
    private static string InShort(IEnumerable<string> rows) => rows.ToList() is { Count: > 12 } l ? $"{string.Join("; ", l.Take(4))}; and so on, {l.Count} in all, up to {string.Join("; ", l.TakeLast(4))}" : string.Join("; ", rows);

    /// <summary>The first or the last in the order, whichever he asks for. Null when that is not clear or when two are equal.</summary>
    private static string? Alone(string question, List<(string Name, string Value, Fact? Fact)> sorted, Func<(string Name, string Value, Fact? Fact), (string Name, string Value, Fact? Fact), bool> equal)
    {
        var (low, high) = (Low().IsMatch(question), High().IsMatch(question));
        if (Least().IsMatch(question)) (low, high) = (true, false);
        if (low == high) return null;
        return low ? equal(sorted[0], sorted[1]) ? null : sorted[0].Name : equal(sorted[^1], sorted[^2]) ? null : sorted[^1].Name;
    }

    /// <summary>What is wrong with an answer, said to the model. Null when it names whom it should.</summary>
    public string? Fault(string answer)
    {
        if (Must.Where(n => Place(answer, n) < 0).ToList() is { Count: > 0 } left) return $"The answer leaves out {string.Join(" and ", left)}. The PC has compared the values: {Text}.";
        if (Winner is null || Mark(Winner) is null) return null;
        var mine = Place(answer, Winner);
        // Whoever is named first in an answer like "Maju is cheaper than Binaan Jaya" is the one it means.
        return mine < 0 || All.Where(n => !n.Equals(Winner, StringComparison.OrdinalIgnoreCase)).Any(n => Place(answer, n) is >= 0 and var p && p < mine) ? $"The PC has compared the values: {Text}. So the one he asks for is {Winner}. Begin with that name."
            // "Bengkel Jaya, Klinik Damai dan Restoran Selera have to pay first": he asked for one.
            : Alongside(answer, Winner, mine) is { } others && !Several().IsMatch(Question) ? $"The PC has compared the values: {Text}. He asks for one, and that is {Winner} alone. Do not name {others} beside it." : null;
    }

    /// <summary>His question, to know whether he asks for one or for several.</summary>
    public string Question { get; init; } = "";
    /// <summary>The next name, when it stands right beside the winner as if both were meant.</summary>
    private string? Alongside(string answer, string winner, int mine)
    {
        var next = All.Where(n => !n.Equals(winner, StringComparison.OrdinalIgnoreCase)).Select(n => (Name: n, At: Place(answer, n))).Where(n => n.At > mine).OrderBy(n => n.At).FirstOrDefault();
        if (next.Name is null || Mark(next.Name) is null) return null;
        var between = Word().Replace(answer[mine..next.At], m => winner.Contains(m.Value, StringComparison.OrdinalIgnoreCase) || next.Name.Contains(m.Value, StringComparison.OrdinalIgnoreCase) ? "" : m.Value);
        return Beside().IsMatch(between) ? next.Name : null;
    }

    /// <summary>Where a name stands in an answer. Only a word counts that no other name has. A name without one is taken as found, so that nothing is claimed about it.</summary>
    private int Place(string answer, string name) => Mark(name) is not { } marks ? 0 : marks.Select(w => answer.IndexOf(w, StringComparison.OrdinalIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
    private List<string>? Mark(string name)
    {
        var others = All.Where(n => !n.Equals(name, StringComparison.OrdinalIgnoreCase)).SelectMany(n => Word().Matches(n).Select(m => m.Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Word().Matches(name).Select(m => m.Value).Where(w => !others.Contains(w)).ToList() is { Count: > 0 } own ? own : null;
    }

    /// <summary>These words may have come out of a file, so nothing of them can end the brackets they stand in.</summary>
    internal static string Tame(string? s) => new string([.. (s ?? "").Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '.' or ',' or '&' or '/' or ':' or '%' || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)]).Trim(' ', '.', ',', ':', '-', '/') is var t && s?.TrimStart().StartsWith('-') == true && t.Length > 0 && char.IsAsciiDigit(t[0]) ? "-" + t : t;

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(cheap(er|est)?|expensive|dearer|dearest|costl(y|ier|iest)|most|least|high(er|est)|low(er|est)|big(ger|gest)|larg(er|est)|small(er|est)|long(er|est)|short(er|est)|earl(ier|iest)|soon(er|est)|better price|best price|(more|less|fewer|older|newer) than|(more|less|fewer|older|newer)\b.*\bor|(over|above|under|below)\s+(rm\s*)?\d|which .*\b(first|last)|murah|mahal|paling|ter(tinggi|rendah|besar|kecil|murah|mahal|awal|lama)|lebih|kurang (dari|daripada)|rank|sort|compare|banding)\b|மலிவ|அதிக|குறைந்த", How)] private static partial Regex Order();
    [GeneratedRegex(@"\b((?<more>more than|over|above|(?<even>at least)|lebih( daripada| dari)?)|(less than|fewer than|under|below|(?<even>at most)|kurang( daripada| dari)?))\s+(?<n>(rm\s*)?\d[\d,.]*\d|\d)", How)] private static partial Regex Limit();
    [GeneratedRegex(@"\b(cheap(er|est)?|least|less(?! than)|fewer(?! than)|low(er|est)|small(er|est)|short(er|est)|earl(ier|iest)|soon(er|est)|next|oldest|better price|best price|first|murah|dahulu|dulu|seterusnya|ter(rendah|kecil|murah|awal))\b|மலிவ|குறைந்த|முதலில்|அடுத்த", How)] private static partial Regex Low();
    [GeneratedRegex(@"\b(expensive|dearer|dearest|costl(y|ier|iest)|most|high(er|est)|big(ger|gest)|larg(er|est)|long(er|est)|last|latest|newest|most recent|more(?! than)|mahal|banyak|ter(tinggi|besar|mahal|akhir|kini))\b|அதிக|கடைசி", How)] private static partial Regex High();
    [GeneratedRegex(@"\b(least|less) (expensive|costly)\b|\bpaling (murah|rendah|kecil|sedikit|awal)\b", How)] private static partial Regex Least();
    /// <summary>"Which one comes first". "Last month" is only a time.</summary>
    [GeneratedRegex(@"\b(which|who|whose|siapa\w*|mana)\b.*\b(first|next(?! (month|week|year|\w+day))|last(?! (month|week|year|night|time|\w+day))|latest|oldest|newest|most recent|dahulu|dulu|terawal|terakhir|terkini|seterusnya)\b|(எது|எந்த|யார்).*(முதலில்|கடைசி|அடுத்த)", How)] private static partial Regex Turn();
    [GeneratedRegex(@"\bnext\b|\bseterusnya\b|\bupcoming\b|\bakan datang\b|அடுத்த", How)] private static partial Regex Coming();
    [GeneratedRegex(@"\b(first|earl(y|ier|iest)|soon(er|est)?|next(?! (month|week|year|\w+day))|last(?! (month|week|year|night|time|\w+day))|latest|old(er|est)|new(er|est)|recent(ly)?|before|after|due|expir\w*|ends?|begins?|starts?|overdue|dahulu|dulu|awal|terawal|akhir|terakhir|lewat|luput|tamat|terkini|seterusnya)\b|முதலில்|முதல்|கடைசி|விரைவ|அடுத்த", How)] private static partial Regex Time();
    [GeneratedRegex(@"\b(cheap\w*|expensive|dear(er|est)|cost\w*|price\w*|most|least|more|less|fewer|high\w*|low(er|est)|big\w*|larg\w*|small\w*|owes?|much|many|amount|total|murah|mahal|banyak|sedikit|harga|kos|jumlah|rendah|tinggi|besar|kecil|lebih|kurang|ter(murah|mahal|rendah|tinggi|besar|kecil|banyak))\b|மலிவ|குறை|அதிக|விலை|எவ்வளவு", How)] private static partial Regex Quantity();
    [GeneratedRegex(@"^[\s,;*“”""'-]*(?:and|dan|serta|&|மற்றும்)?[\s,;*“”""'-]*$", How)] private static partial Regex Beside();
    [GeneratedRegex(@"\b(?:two|three|four|five|both|all|each|\d+|dua|tiga|empat|lima|kedua-dua|semua|setiap|customers|companies|suppliers|offers|people|ones|bills|invoices|items|files|siapa-siapa|mana-mana)\b|இரண்டு|மூன்று|எல்லா", How)] private static partial Regex Several();
    [GeneratedRegex(@"[^\p{L}%]+")] private static partial Regex Unit();
    [GeneratedRegex(@"[\p{L}\p{M}\d]{3,}")] private static partial Regex Word();
}

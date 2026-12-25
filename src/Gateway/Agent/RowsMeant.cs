using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// "How many classes does Ms Pauline have?", "is room B free on Tuesday?" The small model saw the whole timetable and counted six, and read room A as room B. What he names stands in the cells of the table, so code picks the rows.
/// </summary>
/// <param name="File">The file with the table.</param>
/// <param name="With">What he named, each with its column: "day Tuesday", "room B".</param>
/// <param name="Rows">The rows that have all of it.</param>
/// <param name="Each">When no row has all of it: the rows for each thing alone.</param>
internal sealed partial record RowsMeant(string File, IReadOnlyList<string> With, IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<(string With, IReadOnlyList<IReadOnlyList<string>> Rows)> Each, int All)
{
    private const int Most = 12;

    public static RowsMeant? Of(string question, IReadOnlyList<ChatLine> lines)
    {
        if (Of(question, question, lines) is { } named) return named;
        // "How much is left to pay for her?" Who she is stands in the question before it.
        return Pointing().IsMatch(question) && lines.Where(l => l.Who == "you").Select(l => l.Text).ToList() is { Count: > 1 } said && said[^1] == question ? Of(said[^2], question, lines) : null;
    }
    private static RowsMeant? Of(string names, string question, IReadOnlyList<ChatLine> lines)
    {
        RowsMeant? found = null;
        foreach (var t in Tables.Of(lines, earlier: true).Where(t => t.Rows.Count is >= 3 and <= 300))
        {
            if (In(names, t) is not { } one) continue;
            // Two tables that both speak of it, such as two months: nothing is said about one of them alone.
            if (found is not null) return null;
            found = one with { Question = question };
        }
        return found;
    }
    [GeneratedRegex(@"\b(?:her|hers|she|him|his|he|they|them|their|it|its|that\s+one|this\s+one|dia|beliau|mereka|itu)\b|nya\b", How)] private static partial Regex Pointing();

    internal static RowsMeant? In(string question, Table t)
    {
        var picks = new List<(string With, Func<IReadOnlyList<string>, bool> Is)>();
        for (var c = 0; c < t.Head.Count; c++)
        {
            var at = c;
            var cells = t.Rows.Select(r => r[at]).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var named = cells.Where(v => Names(question, t.Head[at], v, cells)).ToList();
            // A word that stands in every row picks nothing.
            if (named.Count == 0 || t.Rows.All(r => named.Contains(r[at], StringComparer.OrdinalIgnoreCase))) continue;
            picks.Add(($"{t.Head[at]} {string.Join(" or ", named.Take(4))}", r => named.Contains(r[at], StringComparer.OrdinalIgnoreCase)));
        }
        var there = There(question, t);
        if (there is { } then) picks.Add(then);
        var month = Month(question, t);
        if (month is { } inside) picks.Add(inside);
        var limited = Limit(question, t);
        if (limited is { } limit) picks.Add(limit);
        if (picks.Count is 0 or > 4) return null;
        // The same name in two columns, such as who has the morning and who has the afternoon: one of them is enough.
        var same = picks.Count > 1 && picks.Select(p => p.With[(p.With.LastIndexOf(' ') + 1)..]).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;
        if (same) return null;
        var rows = t.Rows.Where(r => picks.All(p => p.Is(r))).ToList();
        if (rows.Count > Most) return null;
        return new($"{t.File}{(t.Sheet.Length > 0 && !t.File.Contains(t.Sheet, StringComparison.OrdinalIgnoreCase) ? $", {t.Sheet}" : "")}", [.. picks.Select(p => p.With)], rows,
            rows.Count == 0 && picks.Count > 1 ? [.. picks.Select(p => (p.With, (IReadOnlyList<IReadOnlyList<string>>)[.. t.Rows.Where(p.Is).Take(6)]))] : [], t.Rows.Count) { Head = t.Head, Question = question, Sure = limited is not null || month is not null || there is not null, Rest = [.. t.Rows.Where(r => !rows.Contains(r))], Others = limited is null && month is null ? [] : [.. t.Rows.Where(r => !rows.Contains(r)).Select(Called).OfType<string>().Except(rows.Select(Called).OfType<string>(), StringComparer.OrdinalIgnoreCase)] };
    }
    /// <summary>A number, a day or a month decides, and not only a name.</summary>
    public bool Sure { get; private init; }
    private IReadOnlyList<IReadOnlyList<string>> Rest { get; init; } = [];
    /// <summary>What is about to be written holds a row that is not meant, or leaves one out: "everyone who arrives in January", and two who come in December were in the file.</summary>
    public string? Unfit(string text) => Sure ? new DueRows($"with {string.Join(" and ", With)}", Rows, Rest, false).Unfit(text) : null;

    /// <summary>The same text with exactly the rows that are meant.</summary>
    public string? Filled(string text) => !Sure || Tables.Refilled(text, Head, Rows) is not { } whole || Unfit(whole) is not null ? null : whole;

    /// <summary>"Everyone who arrives in January", "what is due in December?": the rows with a day in that month, in the column that he speaks of.</summary>
    private static (string With, Func<IReadOnlyList<string>, bool> Is)? Month(string question, Table t)
    {
        // "In Documents" is no month.
        if (InMonth().Matches(question).Where(x => Watch.Month(x.Groups["m"].Value) is not null).ToList() is not [var m]) return null;
        var month = Watch.Month(m.Groups["m"].Value)!.Value;
        var days = Enumerable.Range(0, t.Head.Count).Where(c => t.Rows.All(r => r[c].Length == 0 || Tables.Day(r, c) is not null) && t.Rows.Any(r => Tables.Day(r, c) is not null)).ToList();
        if (days.Count == 0) return null;
        var stay = Tables.Stay(t.Head, t.Rows);
        int? column = stay is var (from, to) ? Arrives().IsMatch(question) ? from : Leaves().IsMatch(question) ? to : null : days is [var only] ? only : days.Where(c => Word().Matches(t.Head[c]).Any(w => w.Value.Length > 2 && Glossary.Whole(w.Value, question))).ToList() is [var named] ? named : null;
        if (column is not { } at) return null;
        var year = int.TryParse(m.Groups["y"].Value, out var y) ? y : (int?)null;
        return ($"{t.Head[at]} in {CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month)}{(year is null ? "" : $" {year}")}", r => Tables.Day(r, at) is { } d && d.Month == month && (year is null || d.Year == year));
    }
    [GeneratedRegex(@"\b(?:in|during|for|within|pada|dalam|untuk|bulan)\s+(?:bulan\s+)?(?<m>\p{L}{3,9})\b(?:\s+(?<y>20\d{2}))?", How)] private static partial Regex InMonth();
    [GeneratedRegex(@"\b(?:arriv\w*|check\w*\s?-?in|com(?:e|es|ing)|start\w*|begin\w*|tiba|masuk|datang|mula)\b", How)] private static partial Regex Arrives();
    [GeneratedRegex(@"\b(?:leav(?:e|es|ing)|depart\w*|check\w*\s?-?out|end|ends|keluar|balik|tamat)\b", How)] private static partial Regex Leaves();

    /// <summary>"Who is in the house on 31 December?", "is Hibiscus free on 2 January?": whoever came before that day and leaves after it.</summary>
    private static (string With, Func<IReadOnlyList<string>, bool> Is)? There(string question, Table t)
    {
        if (Coming().IsMatch(question) || Tables.Stay(t.Head, t.Rows) is not var (from, to) || FactReader.Of(question).Where(f => f.Kind == "date" && f.Day is not null && f.Month is not null).ToList() is not [var said]) return null;
        // "31 December" without a year: the one that fits to the days in the table.
        var years = t.Rows.SelectMany(r => new[] { Tables.Day(r, from)?.Year, Tables.Day(r, to)?.Year }).OfType<int>().Distinct().Order().ToList();
        var days = said.Whole is { } whole ? [whole] : years.Where(y => said.Day <= DateTime.DaysInMonth(y, said.Month!.Value)).Select(y => new DateOnly(y, said.Month!.Value, said.Day!.Value)).ToList();
        var night = Tables.Overnight(t.Head);
        bool Is(IReadOnlyList<string> r, DateOnly d) => Tables.Day(r, from) is { } a && Tables.Day(r, to) is { } b && a <= d && (night ? d < b : d <= b);
        if (days.Count == 0) return null;
        var day = days.FirstOrDefault(d => t.Rows.Any(r => Is(r, d)), days.MinBy(d => t.Rows.Min(r => Math.Abs((Tables.Day(r, from)?.DayNumber ?? 0) - d.DayNumber))));
        return ($"there on {day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}", r => Is(r, day));
    }
    [GeneratedRegex(@"\b(?:arriv\w*|leav\w*|depart\w*|check\w*\s?-?(?:in|out)|com(?:e|es|ing)|book\w*\s+on|starts?|begins?|ends?|due|tiba|keluar|masuk)\b", How)] private static partial Regex Coming();

    /// <summary>"Who failed, if you need 50 to pass?", "which invoices are over RM 5,000?": the rows on that side of the number.</summary>
    private static (string With, Func<IReadOnlyList<string>, bool> Is)? Limit(string question, Table t)
    {
        var (way, m) = Fails().Match(question) is { Success: true } f ? ("below", f) : Passes().Match(question) is { Success: true } p ? ("at least", p) : Side().Match(question) is { Success: true } s ? (s.Groups["under"].Success ? "below" : s.Groups["over"].Success ? "above" : s.Groups["least"].Success ? "at least" : "at most", s) : ("", Match.Empty);
        if (!m.Success || Tables.Of(m.Groups["n"].Value.TrimEnd(',', '.')) is not { } n) return null;
        // The columns with numbers in them: the one that he names, else the only one, else those of which every row has just one, such as marks in different subjects.
        var numbers = Enumerable.Range(0, t.Head.Count).Where(c => t.Rows.All(r => r[c].Length == 0 || Tables.Of(r[c]) is not null) && t.Rows.Any(r => r[c].Length > 0) && !NoAmount().IsMatch(t.Head[c])).ToList();
        var his = Word().Matches(question).Select(w => w.Value.TrimEnd('s')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mine = numbers.Where(c => Word().Matches(t.Head[c]).Select(w => w.Value).Any(w => w.Length > 2 && !AgentPrompts.IsSmallWord(w) && his.Contains(w.TrimEnd('s')))).ToList();
        if (mine.Count == 0 && m.Groups["money"].Success) mine = [.. numbers.Where(c => Money().IsMatch(t.Head[c]))];
        if (mine.Count == 0) mine = numbers;
        // Pieces, the price of one and what they come to: the last is meant.
        if (mine.Count > 1 && t.Head[^1].Contains(" × ", StringComparison.Ordinal) && mine.Contains(t.Head.Count - 1)) mine = [t.Head.Count - 1];
        if (mine.Count == 0 || mine.Count > 1 && t.Rows.Any(r => mine.Count(c => r[c].Length > 0) != 1)) return null;
        bool Is(decimal v) => way switch { "below" => v < n, "above" => v > n, "at least" => v >= n, _ => v <= n };
        return ($"{string.Join(" or ", mine.Take(5).Select(c => t.Head[c]))} {way} {Calculator.Number(n)}", r => mine.Any(c => Tables.Of(r[c]) is { } v && Is(v)));
    }
    private const string N = @"(?<money>RM|MYR|USD|\$)?\s*(?<n>(?>\d[\d,]*(?:\.\d+)?))";
    [GeneratedRegex(@"\b(?:fail\w*|gagal|did\s+not\s+pass|not\s+passed)\b[^?\n]{0,60}?\b(?:need|needs|with|under|below|pass\w*|mark|minimum|perlu|lulus)\b\D{0,20}" + N, How)] private static partial Regex Fails();
    [GeneratedRegex(@"\b(?:who|which|how\s+many|siapa|berapa)\b[^?\n]{0,40}\b(?:pass|passed|passes|lulus)\b[^?\n]{0,60}?\b(?:need|needs|with|mark|minimum|perlu)\b\D{0,20}" + N, How)] private static partial Regex Passes();
    [GeneratedRegex(@"\b(?:(?<under>under|below|less\s+than|fewer\s+than|lower\s+than|smaller\s+than|cheaper\s+than|kurang\s+(?:dari|daripada)|(?:di\s+)?bawah)|(?<over>over|above|more\s+than|higher\s+than|bigger\s+than|greater\s+than|exceed\w*|lebih\s+(?:dari|daripada)|melebihi)|(?<least>at\s+least|minimum\s+of|sekurang-kurangnya)|(?:at\s+most|up\s+to|maximum\s+of|selebih-lebihnya))\s+" + N + @"(?!\s*(?:%|per\s?cent|days?|weeks?|months?|years?|hours?|minutes?|hari|minggu|bulan|tahun|jam))", How)] private static partial Regex Side();
    [GeneratedRegex(@"^\W*(?:no|nos|id|ref|code|kod|year|tahun|phone|tel|telefon|form|class|grade|kelas|tingkatan|row|room|postcode|poskod)\W*$|\b(?:number|nombor|no\.|phone|telefon)", How)] private static partial Regex NoAmount();
    [GeneratedRegex(@"\b(?:RM|MYR|USD|amount|total|price|fee|cost|salary|value|jumlah|harga|yuran|gaji)\b", How)] private static partial Regex Money();

    /// <summary>When a number decides who is meant: what the other rows are called. "Emir failed. Benjamin failed as well, because he has no mark." He did not.</summary>
    private IReadOnlyList<string> Others { get; init; } = [];
    private static string? Called(IReadOnlyList<string> row) => row.FirstOrDefault(c => c.Length > 2 && c.Any(char.IsLetter) && Sums.IsPaid(c) is null);
    private IReadOnlyList<string> Head { get; init; } = [];
    private string Question { get; init; } = "";

    /// <summary>Does he name what stands in this cell?</summary>
    private static bool Names(string question, string head, string cell, List<string> all)
    {
        if (Sums.IsPaid(cell) is not null) return false;
        // "Room B", "form 5": so short a word counts only behind the name of its column.
        if (cell.Length < 3 || cell.All(ch => char.IsDigit(ch))) return Regex.IsMatch(question, $@"\b{Regex.Escape(head)}s?\s+{Regex.Escape(cell)}(?![\p{{L}}\d])", How, TimeSpan.FromSeconds(1));
        if (!cell.Any(char.IsLetter)) return false;
        if (Glossary.Whole(cell, question)) return true;
        // "Siva" for "Mr Siva", "Tuesday" for "Tuesday 29 December". A word that several cells have in common names none of them.
        return Word().Matches(cell) is { Count: <= 5 } words && words.Select(w => w.Value).Any(w => (w.Length >= 4 || w.Length == 3 && char.IsUpper(w[0]) && question.Contains(w, StringComparison.Ordinal)) && !AgentPrompts.IsSmallWord(w) && Watch.Month(w) is null && Glossary.Whole(w, question) && all.Count(o => Glossary.Whole(w, o)) == 1);
    }

    private string Say(IEnumerable<IReadOnlyList<string>> rows) => string.Join("; ", rows.Select(r => string.Join(", ", r.Select((v, i) => (v, i)).Where(x => x.v.Length > 0).Select(x => Bare(x.i) ? $"{Head[x.i]} {x.v}" : x.v))));
    /// <summary>A bare number says nothing without the name of its column.</summary>
    private bool Bare(int column) => Rows.Concat(Each.SelectMany(e => e.Rows)).All(r => r[column].Length < 3 || !r[column].Any(char.IsLetter)) && Head[column].Length > 0;

    /// <summary>"How much is left to pay for her after the deposit?" The table has the price of all nights and the deposit, and both models gave the price as what is left.</summary>
    private List<(IReadOnlyList<string> Row, decimal All, decimal Paid, decimal Left)> Open()
    {
        return Left_().IsMatch(Question) && !Head.Any(h => Left_().IsMatch(h)) ? Paying() : [];
    }
    /// <summary>For each row: the whole price, what was paid before, and the rest.</summary>
    private List<(IReadOnlyList<string> Row, decimal All, decimal Paid, decimal Left)> Paying()
    {
        var before = Enumerable.Range(0, Head.Count).Where(c => Before().IsMatch(Head[c]) && Rows.Concat(Rest).All(r => r[c].Length == 0 || Tables.Of(r[c]) is not null) && Rows.Concat(Rest).Any(r => r[c].Length > 0)).ToList();
        var product = Head.Count > 0 && Head[^1].Contains(" × ", StringComparison.Ordinal) ? Head.Count - 1 : -1;
        var whole = product >= 0 ? [product] : Enumerable.Range(0, Head.Count).Where(c => !before.Contains(c) && Altogether().IsMatch(Head[c]) && Rows.All(r => Tables.Of(r[c]) is not null)).ToList();
        if (before is not [var b] || whole is not [var w]) return [];
        var all = Rows.Where(r => Tables.Of(r[w]) is not null).Select(r => (r, All: Tables.Of(r[w])!.Value, Paid: Tables.Of(r[b]) ?? 0)).Select(x => (x.r, x.All, x.Paid, x.All - x.Paid)).ToList();
        return all.Count == Rows.Count && all.All(x => x.Item4 >= 0) ? all : [];
    }
    /// <summary>What the one row comes to altogether, when there is a column for it or it was worked out.</summary>
    public decimal? Price
    {
        get
        {
            if (Rows is not [var r]) return null;
            var c = Head.Count > 0 && Head[^1].Contains(" × ", StringComparison.Ordinal) ? Head.Count - 1 : Enumerable.Range(0, Head.Count).Where(c => Altogether().IsMatch(Head[c]) && !Before().IsMatch(Head[c]) && Tables.Of(r[c]) is not null).ToList() is [var one] ? one : -1;
            return c < 0 ? null : Tables.Of(r[c]);
        }
    }
    /// <summary>"What does she have to pay altogether?" 1,080 for the nights, and the small model put the deposit of 300 on top. A deposit is a part of the price.</summary>
    private (decimal All, decimal Paid)? Within_ => Rows.Count == 1 && !Left_().IsMatch(Question) && Pays().IsMatch(Question) && Paying() is [{ Paid: > 0 } p] ? (p.All, p.Paid) : null;
    [GeneratedRegex(@"\b(?:pay|pays|costs?|price|totals?|altogether|owes?|charge\w*|bayar|jumlah|harga|kos)\b", How)] private static partial Regex Pays();
    private string LeftOver => Within_ is var (all, paid) ? $". The whole price is {Calculator.Number(all)}, and what was paid before, {Calculator.Number(paid)}, is a part of it and not on top" : Open() is { Count: > 0 } open ? $". What is left to pay: {string.Join("; ", open.Select(o => $"{(open.Count > 1 ? Called(o.Row) + " " : "")}{Calculator.Number(o.All)} - {Calculator.Number(o.Paid)} = {Calculator.Number(o.Left)}"))}{(open.Count > 1 ? $"; together {Calculator.Number(open.Sum(o => o.Left))}" : "")}" : "";
    [GeneratedRegex(@"\b(?:left|remain\w*|balance|outstanding|still\s+(?:to\s+pay|open|owes?|has\s+to\s+pay)|after\s+the\s+deposit|baki|tinggal|selebihnya)\b", How)] private static partial Regex Left_();
    [GeneratedRegex(@"\b(?:deposits?|advance|down\s*payment|paid\s+(?:already|so\s+far|in\s+advance)|already\s+paid|cengkeram|wang\s+pendahuluan)\b", How)] private static partial Regex Before();
    [GeneratedRegex(@"\b(?:total|amount|sum|price|fee|cost|jumlah|harga|yuran)\b", How)] private static partial Regex Altogether();

    public string Text => Rows.Count > 0
        ? $"In {File}, with {string.Join(" and ", With)} there {(Rows.Count == 1 ? "is exactly 1 row" : $"are exactly {Rows.Count} rows")}: {Say(Rows)}{LeftOver}"
        : $"In {File}, no row has {string.Join(" and ", With)} together{(Each.Count == 0 ? "" : $". {string.Join(". ", Each.Select(e => $"With {e.With}: {(e.Rows.Count == 0 ? "none" : Say(e.Rows))}"))}")}";
    public string Hint => $"The PC has gone through every row of the table. {Text}. Take the answer from these rows and from no others.";

    /// <summary>He asks how many there are, and the answer gives another number. Or he asks whether something is free, and it is told the wrong way round.</summary>
    public string? Fault(string answer)
    {
        if (Within_ is var (price, before) && FactReader.Of(answer).Any(f => f.Amount == price + before) && FactReader.Of(answer).All(f => f.Amount != price)) return $"{Text}. So it is {Calculator.Number(price)} altogether. Give that number.";
        if (Open() is { Count: > 0 } open && MuchLeft().IsMatch(Question) && FactReader.Of(answer).All(f => f.Amount != open.Sum(o => o.Left)) && (open.Count == 1 || open.Any(o => FactReader.Of(answer).All(f => f.Amount != o.Left))))
            return $"{Text}. {(open.Count == 1 ? $"So {Calculator.Number(open[0].Left)} is left to pay" : "He asks for what is left to pay")}, and not the whole price. Give that number.";
        if (Free().IsMatch(Question) && With.Count > 1 && (Busy().IsMatch(answer) ? true : Idle().IsMatch(answer) ? false : (bool?)null) is { } busy && busy != Rows.Count > 0)
            return $"{Text}. So by this table it is {(Rows.Count > 0 ? "NOT free" : "FREE")}. Say that."; 
        if (Asks().IsMatch(Question) && Others.Count > 0 && Sentences().Split(answer).Where(s => !Fine().IsMatch(s)).Any(s => Others.Any(o => s.Contains(o, StringComparison.OrdinalIgnoreCase))))
            return $"{Text}. The others are not meant, also when a cell of theirs is empty. Name only {(Rows.Count == 0 ? "that there is none" : string.Join(" and ", Rows.Select(Called)))}.";
        if (Asks().IsMatch(Question) && Others.Count > 0 && Rows.Count is > 0 and <= 8 && Rows.Select(Called).OfType<string>().Any(n => !answer.Contains(n.Split(' ')[0], StringComparison.OrdinalIgnoreCase))) return $"{Text}. Name all of them.";
        if (!HowMany().IsMatch(Question) || Rows.Count == 0 || Counts() || Open().Count > 0) return null;
        return FactReader.Of(answer).Concat(FactReader.InWords(answer)).Any(f => f.Amount == Rows.Count) ? null : $"{Text}. So there are {Rows.Count}. Give that number.";
    }
    /// <summary>"How many hours did she work" is asked of a column with that name, and not of the number of rows.</summary>
    private bool Counts() => HowMany().Match(Question).Groups["n"].Value.TrimEnd('s') is { Length: > 2 } n && Head.Any(h => h.Contains(n, StringComparison.OrdinalIgnoreCase)) || MuchOf().IsMatch(Question);

    [GeneratedRegex(@"\b(?:how\s+much|what(?:['’]s|\s+is|\s+does|\s+do)|berapa)\b", How)] private static partial Regex MuchLeft();
    [GeneratedRegex(@"\b(?:who|which|whose|siapa|yang\s+mana|mana)\b|யார்|எந்த", How)] private static partial Regex Asks();
    [GeneratedRegex(@"(?<=[.!?;\n])\s+|\n")] private static partial Regex Sentences();
    [GeneratedRegex(@"\b(?:(?:did|do|does|is|are|was|were|has|have|had|can)\s+not|passed|passes|others?|the\s+rest|tidak|bukan|lulus)\b|n['’]t\b", How)] private static partial Regex Fine();
    [GeneratedRegex(@"\b(?:free|available|vacant|empty|open\s+slot|kosong|lapang)\b", How)] private static partial Regex Free();
    [GeneratedRegex(@"\b(?:not|n['’]t|tidak|tak)\s+(?:\p{L}+\s+)?(?:free|available|vacant|empty|kosong|lapang)\b|^\s*(?:no|tidak)\b(?![^.\n]{0,60}\b(?:class|lesson|booking|entry|row)\b)", How)] private static partial Regex Busy();
    [GeneratedRegex(@"\b(?:free|available|vacant|empty|kosong|lapang)\b|^\s*(?:yes|ya)\b", How)] private static partial Regex Idle();
    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\p{L}[\p{L}\p{M}'’-]*")] private static partial Regex Word();
    [GeneratedRegex(@"\b(?:how\s+many|berapa(?:\s+(?:banyak|kali|orang))?)\s+(?<n>\p{L}+)", How)] private static partial Regex HowMany();
    [GeneratedRegex(@"\bhow\s+many\s+(?:(?:more|less|fewer)\s+)?(?:days?|hours?|minutes?|weeks?|months?|kg|kilos?|litres?|pieces?|units?|boxes|ringgit|percent|points?|marks?|eggs?|books?|copies)\b|\bberapa\s+(?:hari|jam|minggu|bulan|tahun|ringgit|harga|jumlah|keping|biji|baki|bayaran|kos|gaji|yuran|sewa|deposit|hutang|duit|wang|lama)\b", How)] private static partial Regex MuchOf();
}

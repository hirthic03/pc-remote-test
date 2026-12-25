using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// "Write a list of the invoices that are overdue." The small model wrote down all that were unpaid, and two of them were not even due. Which rows of a table are overdue, unpaid or paid, code sees by the calendar and by the column for it.
/// </summary>
internal sealed partial record DueRows(string What, IReadOnlyList<IReadOnlyList<string>> In, IReadOnlyList<IReadOnlyList<string>> Out, bool Narrower)
{
    public static DueRows? Of(string question, IReadOnlyList<ChatLine> lines, DateOnly today)
    {
        var free = Orders.Mask(question);
        if (Low_(question, free, lines) is { } low) return low;
        var over = Over().IsMatch(free);
        var (open, paid) = (Sums.SpeaksOfOpen(free), Sums.SpeaksOfPaid(free));
        if (!over && open == paid || Never().IsMatch(free)) return null;
        DueRows? found = null;
        foreach (var t in Tables.Of(lines).Where(t => t.Rows.Count <= 300))
        {
            var state = Enumerable.Range(0, t.Head.Count).Where(c => Sums.SaysIfPaid(t.Head[c]) && t.Rows.All(r => Sums.IsPaid(r[c]) is not null)).ToList();
            // "November paid" and "December paid": the one whose month he names.
            if (state.Count > 1) state = [.. state.Where(c => t.Head[c].Split(' ').Any(w => w.Length > 2 && !Sums.SaysIfPaid(w) && Glossary.Whole(w, question)))];
            var due = Enumerable.Range(0, t.Head.Count).Where(c => DueName().IsMatch(t.Head[c]) && t.Rows.All(r => r[c].Length == 0 || Day(r[c]) is not null)).ToList();
            if (over ? due.Count != 1 : state.Count != 1) continue;
            if (state.Count > 1) return null;
            // Two tables that both could be meant: then it is not clear.
            if (found is not null) return null;
            bool Is(IReadOnlyList<string> r) => over ? Day(r[due[0]]) is { } d && d < today && (state.Count == 0 || Sums.IsPaid(r[state[0]]) == false) : Sums.IsPaid(r[state[0]]) == paid;
            var rows = t.Rows.Where(r => !r.Any(c => Total().IsMatch(c))).ToList();
            // "The unpaid ones of Perdana", "over RM 3,000": what else he wants is not looked at here, only that no wrong row comes in.
            var narrower = More().IsMatch(free) || rows.SelectMany(r => r).Where(c => c.Any(char.IsLetter) && Day(c) is null && Sums.IsPaid(c) is null).SelectMany(c => c.Split(' ')).Any(w => w.Length > 3 && Glossary.Whole(w, free));
            found = new(over ? $"overdue today, {today.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}" : paid ? "paid" : "not paid", [.. rows.Where(Is)], [.. rows.Where(r => !Is(r))], narrower) { Head = t.Head };
        }
        return found;
    }

    /// <summary>"Which things in stock do I have to order now?" The list says how much there is and below what he orders. The small model named one thing too few and one too many.</summary>
    private static DueRows? Low_(string question, string free, IReadOnlyList<ChatLine> lines)
    {
        if (!Buys().IsMatch(free)) return null;
        DueRows? found = null;
        foreach (var t in Tables.Of(lines).Where(t => t.Rows.Count <= 300))
        {
            var least = Enumerable.Range(0, t.Head.Count).Where(c => Least().IsMatch(t.Head[c]) && t.Rows.All(r => r[c].Length == 0 || Tables.Of(r[c]) is not null)).ToList();
            var there = Enumerable.Range(0, t.Head.Count).Where(c => !least.Contains(c) && There().IsMatch(t.Head[c]) && t.Rows.All(r => r[c].Length == 0 || Tables.Of(r[c]) is not null)).ToList();
            if (least is not [var l] || there is not [var h]) continue;
            if (found is not null) return null;
            var below = Below().IsMatch(t.Head[l]);
            bool Is(IReadOnlyList<string> r) => Tables.Of(r[h]) is { } n && Tables.Of(r[l]) is { } m && (below ? n < m : n <= m);
            found = new($"{(below ? "below" : "at or below")} the number in \"{t.Head[l]}\"", [.. t.Rows.Where(Is)], [.. t.Rows.Where(r => !Is(r))], false) { Strict = true };
        }
        return found;
    }
    private IReadOnlyList<string> Head { get; init; } = [];
    /// <summary>The same text with exactly the rows that are meant.</summary>
    public string? Filled(string text) => Narrower || Tables.Refilled(text, Head, In) is not { } whole || Unfit(whole) is not null ? null : whole;
    /// <summary>Also a row that is named and not meant is a fault.</summary>
    public bool Strict { get; init; }

    private static string Say(IEnumerable<IReadOnlyList<string>> rows) => string.Join("; ", rows.Take(20).Select(r => string.Join(", ", r)));
    public string Hint => In.Count == 0 ? $"The PC has looked at every row: none of them is {What}." : $"The PC has looked at every row. {char.ToUpperInvariant(What[0])}{What[1..]} are exactly these {In.Count}: {Say(In)}. All others are not.";

    /// <summary>What is about to be written holds a row that is not meant, or leaves one out. Null when it fits, or when nothing of the table is in it.</summary>
    public string? Unfit(string text)
    {
        var (there, wrong) = (new HashSet<IReadOnlyList<string>>(), new List<IReadOnlyList<string>>());
        foreach (var l in text.ReplaceLineEndings("\n").Split('\n').Where(l => l.Trim().Length > 0))
        {
            // Which row does this line speak of? The one that it has the most cells of, and its name among them.
            var best = In.Concat(Out).Select(r => (Row: r, Same: r.Count(c => c.Length > 1 && Stands(c, l)), Name: r.Any(c => c.Any(char.IsLetter) && c.Length > 2 && Sums.IsPaid(c) is null && Stands(c, l)))).Where(x => x.Name && x.Same >= 2).ToList();
            if (best.Count == 0) continue;
            var most = best.Max(b => b.Same);
            var mine = best.Where(b => b.Same == most).Select(b => b.Row).ToList();
            // Two rows that look the same in what was written: then the one that is meant counts.
            if (mine.FirstOrDefault(In.Contains) is { } good) there.Add(good); else wrong.Add(mine[0]);
        }
        if (there.Count + wrong.Count == 0) return null;
        var left = Narrower ? [] : In.Where(r => !there.Contains(r)).ToList();
        if (wrong.Count == 0 && left.Count == 0) return null;
        return $"{(wrong.Count > 0 ? $"These are not {What}, and he does not want them: {Say(wrong)}. " : "")}{(left.Count > 0 ? $"Left out: {Say(left)}. " : "")}{Hint} Write only those, with the same tool again.";
    }

    /// <summary>He asks which ones, and one of them is not named.</summary>
    public string? Fault(string answer)
    {
        if (Narrower || !Which().IsMatch(answer.Length > 0 ? Asked : "") || In.Count > 12) return null;
        if (In.Count == 0) return No().IsMatch(answer) ? null : Hint;
        if (!In.All(r => Called(r) is not { } n || Stands(n, answer))) return Hint;
        return Strict && Sentences().Split(answer).Where(s => !Fine().IsMatch(s)).Any(s => Out.Any(r => Called(r) is { } n && !In.Any(i => Called(i) == n) && Stands(n, s))) ? Hint : null;
    }
    public string Asked { get; init; } = "";
    /// <summary>The same, said to the owner.</summary>
    public string Seen => In.Count == 0 ? $"none of the rows is {What}" : $"{What} are {Say(In)}";

    /// <summary>What a row is called: its first cell with words in it.</summary>
    private static string? Called(IReadOnlyList<string> row) => row.FirstOrDefault(c => c.Any(char.IsLetter) && c.Length > 2 && Sums.IsPaid(c) is null && Day(c) is null && !Code().IsMatch(c)) ?? row.FirstOrDefault(c => c.Length > 2 && Day(c) is null && c.Any(char.IsLetter));
    /// <summary>INV-0139 is a number and no name.</summary>
    [GeneratedRegex(@"^[\p{L}]{0,6}[-\s/]?\d[\d/-]*$")] private static partial Regex Code();
    [GeneratedRegex(@"(?<=[.!?;\n])\s+|\n")] private static partial Regex Sentences();
    [GeneratedRegex(@"\b(?:not|no|enough|above|sufficient|plenty|still|other|fine|cukup|tidak|belum|masih)\b|n['’]t\b", How)] private static partial Regex Fine();
    [GeneratedRegex(@"\b(?:re-?order\w*|order|buy|purchase|stock\s+up|re-?stock\w*|(?:run\w*|getting)\s+(?:low|out|short)|low\s+(?:on|in|stock)|top\s+up|refill|pesan|beli|order\s+lagi|kehabisan|hampir\s+habis)\b", How)] private static partial Regex Buys();
    [GeneratedRegex(@"\b(?:(?:re-?)?order\s+(?:when|if|at|level|point|below|under)|min(?:imum)?(?:\s+(?:stock|level|qty|quantity))?|safety\s+stock|least|(?:paras|stok)\s+minimum|minima)\b", How)] private static partial Regex Least();
    [GeneratedRegex(@"\b(?:below|under|less\s+than|bawah)\b", How)] private static partial Regex Below();
    [GeneratedRegex(@"^\W*(?:in\s+stock|stock|on\s+hand|in\s+hand|qty|quantity|available|left|there|have|balance|current(?:\s+stock)?|stok|baki|kuantiti)\W*$", How)] private static partial Regex There();

    private static bool Stands(string cell, string line)
    {
        if (line.Contains(cell, StringComparison.OrdinalIgnoreCase)) return true;
        return FactReader.Of(cell) is [var f] && f.Said.Length >= cell.Trim().Length - 4 && FactReader.Of(line).Any(o => o.StandsIn(f));
    }
    private static DateOnly? Day(string cell) => FactReader.Of(cell) is [{ Whole: { } d }] ? d : null;

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(?:overdue|past\s+due|over\s+due|too\s+late|late\s+(?:payments?|invoices?|bills?|payers?)|(?:invoices?|bills?|payments?)\s+(?:that|which)\s+are\s+late|lewat|tertunggak|melepasi\s+tarikh)\b", How)] private static partial Regex Over();
    [GeneratedRegex(@"\b(?:not|n['’]t|never|belum|tidak|tak)\s+(?:yet\s+)?(?:overdue|late|lewat)\b", How)] private static partial Regex Never();
    [GeneratedRegex(@"\b(?:no|none|not|nothing|tiada|tidak|belum|takde)\b|n['’]t\b|இல்லை", How)] private static partial Regex No();
    [GeneratedRegex(@"^\s*(?:due|due\s+(?:date|by|on)|date\s+due|pay(?:able|ment)?\s+(?:by|before|due|date)|to\s+be\s+paid\s+by|deadline|tarikh\s+(?:akhir|bayar\w*|tamat)|bayar\s+sebelum|perlu\s+dibayar)\s*$", How)] private static partial Regex DueName();
    [GeneratedRegex(@"^\s*(?:(?:grand |sub-?)?totals?|sum|jumlah(?: besar)?|மொத்தம்)\s*:?\s*$", How)] private static partial Regex Total();
    [GeneratedRegex(@"\b(?:over|above|below|under|more than|less than|at least|at most|except|without|only the|since|after|before|between|top \d+|first|last|next|this|oldest|biggest|largest|smallest|kecuali|lebih|kurang)\b|\d", How)] private static partial Regex More();
    [GeneratedRegex(@"\b(?:which|who|what|list|name|show|yang\s+mana|siapa|apa|senarai)\b|யார்|எந்த", How)] private static partial Regex Which();
}

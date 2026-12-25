using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// "A csv with all expenses, sorted from the biggest to the smallest": the small model wrote 560, 312.5, 2400, 2400, 189 and called it sorted. Rows are put in order by code, and code looks whether one is missing.
/// </summary>
internal static partial class Rows
{
    /// <summary>The same rows in the order that he wants. Null when they are in that order already, or when it is not clear which column decides.</summary>
    public static string? Sorted(string order, string text)
    {
        var free = Orders.Mask(order);
        if (!Sorts().IsMatch(free) || Block(text) is not { } b) return null;
        var (up, down) = (Up().Match(free), Down().Match(free));
        // "From the biggest to the smallest" begins with the biggest.
        bool? falls = up.Success && down.Success ? down.Index < up.Index : up.Success ? false : down.Success ? true : null;
        var width = b.Rows[0].Cells.Length;
        List<decimal?> Amounts(int c) => [.. b.Rows.Select(r => Amount(r.Cells[c]))];
        List<DateOnly?> Dates(int c) => [.. b.Rows.Select(r => FactReader.Of(r.Cells[c]) is [{ Whole: { } d }] ? d : (DateOnly?)null)];
        var dates = Enumerable.Range(0, width).Where(c => Dates(c).All(d => d is not null)).ToList();
        var numbers = Enumerable.Range(0, width).Where(c => !dates.Contains(c) && Amounts(c).All(a => a is not null)).ToList();
        var named = b.Head is null ? [] : Enumerable.Range(0, width).Where(c => By().Match(free) is { Success: true } by && b.Head[c].Length > 1 && by.Groups["w"].Value.Contains(b.Head[c], StringComparison.OrdinalIgnoreCase)).ToList();
        int column;
        if (named.Count == 1) column = named[0];
        else if (ByDate().IsMatch(free) && dates.Count == 1) column = dates[0];
        else if (ByName().IsMatch(free) && Enumerable.Range(0, width).Where(c => !dates.Contains(c) && !numbers.Contains(c)).ToList() is { Count: > 0 } letters) column = letters[0];
        else if (falls is not null && !ByDate().IsMatch(free) && (numbers.Count == 1 ? numbers : [.. numbers.Where(c => b.Head is not null && Money().IsMatch(b.Head[c]))]) is [var one]) column = one;
        else return null;
        // Without a word about it, dates and names begin with the first, and for amounts it is not clear.
        if (falls is null && numbers.Contains(column)) return null;
        IEnumerable<(string Line, string[] Cells)> sorted = dates.Contains(column) ? Keyed(r => Dates(column)[r]!.Value.DayNumber) : numbers.Contains(column) ? Keyed(r => Amounts(column)[r]!.Value)
            : falls == true ? b.Rows.OrderByDescending(r => r.Cells[column], StringComparer.CurrentCultureIgnoreCase) : b.Rows.OrderBy(r => r.Cells[column], StringComparer.CurrentCultureIgnoreCase);
        var lines = sorted.Select(r => r.Line).ToList();
        if (lines.SequenceEqual(b.Rows.Select(r => r.Line))) return null;
        var all = text.ReplaceLineEndings("\n").Split('\n');
        lines.CopyTo(all, b.From);
        return string.Join('\n', all);

        IEnumerable<(string, string[])> Keyed(Func<int, decimal> key) { var at = b.Rows.Select((r, i) => (r, Key: key(i))); return (falls == true ? at.OrderByDescending(x => x.Key) : at.OrderBy(x => x.Key)).Select(x => x.r); }
    }

    /// <summary>"Soonest first": lines with one day in each, such as "2. Offer Maju - 30 January 2027". Code puts them in order and keeps the numbers in front in theirs.</summary>
    public static string? ByDay(string order, string text)
    {
        var free = Orders.Mask(order);
        if (!Soonest().IsMatch(free)) return null;
        var (all, changed) = (text.ReplaceLineEndings("\n").Split('\n'), false);
        // "30 January 2027 (60 days from 1 December 2026)": the day from which it is counted is not the day.
        DateOnly? Day(string l) => FactReader.Of(CountedFrom().Replace(l, " ")).Where(f => f.Kind == "date").ToList() is [{ Whole: { } d }] ? d : null;
        for (var i = 0; i < all.Length; i++)
        {
            var end = i;
            while (end < all.Length && Day(all[end]) is not null) end++;
            if (end - i < 2) continue;
            var rows = all[i..end];
            var sorted = Latest().IsMatch(free) ? rows.OrderByDescending(r => Day(r)!.Value).ToArray() : rows.OrderBy(r => Day(r)!.Value).ToArray();
            if (!sorted.SequenceEqual(rows))
            {
                changed = true;
                var numbered = rows.All(r => Front().IsMatch(r));
                for (var n = 0; n < rows.Length; n++) all[i + n] = numbered ? Front().Match(rows[n]).Value + Front().Replace(sorted[n], "") : sorted[n];
            }
            i = end;
        }
        return changed ? string.Join('\n', all) : null;
    }
    [GeneratedRegex(@"\b(?:soonest|earliest|nearest|next|oldest|newest|latest)\s+(?:ones?\s+|date\s+|day\s+)?(?:first|on top|at the top)\b|\b(?:by|in)\s+(?:the\s+)?(?:order\s+of\s+)?(?:date|day)s?(?:\s+order)?\b|\bchronological\w*|\b(?:ikut|mengikut)\s+tarikh\b|\b(?:paling|yang)\s+awal\s+(?:dahulu|dulu)\b", How)] private static partial Regex Soonest();
    [GeneratedRegex(@"\b(?:newest|latest)\s+(?:ones?\s+|date\s+|day\s+)?(?:first|on top|at the top)\b", How)] private static partial Regex Latest();
    [GeneratedRegex(@"\(?\d+\s*(?:calendar\s+)?(?:days?|weeks?|months?|years?|hari|minggu|bulan|tahun)\s+(?:from|after|since|dari|daripada|selepas)\s+[^,;)\n]*\)?", How)] private static partial Regex CountedFrom();
    [GeneratedRegex(@"^\s*\d{1,3}[.)]\s+")] private static partial Regex Front();

    /// <summary>He wants all of them, and rows of the table that was read are not in what is about to be written. Null when nothing is missing, or when he named a condition.</summary>
    public static string? Missing(string order, string text, IReadOnlyList<ChatLine> lines)
    {
        var free = Orders.Mask(order);
        if (!All().IsMatch(free) || Condition().IsMatch(free) || Block(text) is not { Rows.Count: >= 2 } b) return null;
        var tables = Tables.Of(lines).Where(t => t.Rows.Count <= 200).ToList();
        if (tables.Any(t => Named(t.Sheet, order)) ) tables = [.. tables.Where(t => Named(t.Sheet, order))];
        static string Bare(string s) => FactReader.Bare(s);
        var there = b.Rows.Select(r => (Bare: Bare(r.Line), Amounts: r.Cells.Select(Amount).OfType<decimal>().ToHashSet())).ToList();
        bool In(IReadOnlyList<string> row) => row.Where(c => c.Any(char.IsLetter) && FactReader.Of(c).Count == 0).OrderByDescending(c => c.Length).FirstOrDefault() is { } name && row.Select(Amount).OfType<decimal>().ToList() is { Count: > 0 } sums
            && there.Any(t => t.Bare.Contains(Bare(name), StringComparison.Ordinal) && sums.Any(t.Amounts.Contains));
        // Only the tables from which rows were taken over at all.
        foreach (var file in tables.GroupBy(t => t.File))
        {
            var rows = file.SelectMany(t => Own(t).Select(r => (t.Sheet, Row: r, In: In(r)))).ToList();
            if (!rows.Any(r => r.In) || rows.All(r => r.In)) continue;
            // The same thing twice, such as the rent of two months, has to be there twice.
            return $"Not all are in it. Missing: {string.Join("; ", rows.Where(r => !r.In).Take(12).Select(r => $"{(r.Sheet.Length > 0 ? r.Sheet + ": " : "")}{string.Join(", ", r.Row)}"))}. He wants all of them.";
        }
        foreach (var file in tables.GroupBy(t => t.File).Select(g => g.Sum(t => Own(t).Count)))
            if (tables.Select(t => t.File).Distinct().Count() == 1 && b.Rows.Count < file && b.Rows.Count >= 2 && b.Rows.All(r => tables.SelectMany(t => t.Rows).Any(x => x.Select(Amount).OfType<decimal>().Any(a => r.Cells.Select(Amount).Contains(a))))) return $"The table has {file} rows, and you wrote {b.Rows.Count}. He wants all of them, also those that look the same in two months.";
        return null;
    }
    /// <summary>"Mark December as paid for Benjamin." The AI put a second row for Benjamin below the table and said that it is done. The row that is there has to be changed.</summary>
    public static string? There(string order, string file, string text, IReadOnlyList<ChatLine> lines)
    {
        if (Path.GetExtension(file).ToLowerInvariant() is not (".xlsx" or ".csv") || Adds().IsMatch(Orders.Mask(order))) return null;
        var tables = Tables.Of(lines).Where(t => t.File.Equals(file.TrimEnd('/', '\\').Split('/', '\\')[^1], StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var l in text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            var cells = l.Contains('|', StringComparison.Ordinal) ? l.Trim('|').Split('|') : l.Contains('\t', StringComparison.Ordinal) ? l.Split('\t') : l.Split(',');
            var mine = cells.Select(c => c.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var t in tables)
                if (t.Rows.FirstOrDefault(r => r.FirstOrDefault(c => c.Length > 3 && c.Any(char.IsLetter)) is { } name && mine.Contains(name) && r.Count(c => c.Length > 1 && mine.Contains(c)) >= 2) is { } row)
                {
                    // What code worked out itself stands in no file.
                    var real = string.Join(file.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? "," : " | ", t.Head[^1].Contains(" × ", StringComparison.Ordinal) ? row.Take(row.Count - 1) : row);
                    return $"There is a row for that already: \"{real}\". He wants this row to be different, and no second one. Use edit_file: find is that row, and replace is the same row with the new cell in it.";
                }
        }
        return null;
    }
    [GeneratedRegex(@"\b(?:add|append|insert|enter|new\s+(?:row|line|entry)|another|put\s+in|log|record|tambah\w*|masukkan|baris\s+baru)\b|சேர்", How)] private static partial Regex Adds();

    /// <summary>The rows without the one that adds them up.</summary>
    private static List<IReadOnlyList<string>> Own(Table t) => [.. t.Rows.Where(r => !r.Any(c => Total().IsMatch(c)))];
    [GeneratedRegex(@"^\s*(?:(?:grand |sub-?)?totals?|sum|jumlah(?: besar)?|மொத்தம்)\s*:?\s*$", How)] private static partial Regex Total();
    private static bool Named(string sheet, string order) => sheet.Length > 2 && order.Contains(sheet, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ rows in a text

    private sealed record Found(int From, string[]? Head, List<(string Line, string[] Cells)> Rows);

    /// <summary>The one table in a text that is about to be written: lines with the same number of cells.</summary>
    private static Found? Block(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        foreach (var mark in new[] { '\t', '|', ';', ',' })
        {
            var cells = lines.Select(l => Cells(l, mark)).ToList();
            for (var i = 0; i < lines.Length; i++)
            {
                if (cells[i].Length < 2) continue;
                var end = i;
                while (end < lines.Length && cells[end].Length == cells[i].Length) end++;
                if (end - i < 3) { i = end; continue; }
                // A second table in the same text: then it is not clear which one he means.
                if (cells.Skip(end).Count(c => c.Length > 1) > 1) return null;
                var at = i;
                string[]? head = null;
                if (cells[at].All(c => FactReader.Of(c).Count == 0)) { head = cells[at]; at++; }
                // The line of strokes below the heading of a table in Markdown
                if (at < end && cells[at].All(c => c.Length > 0 && c.All(x => x is '-' or ':' or ' '))) at++;
                return end - at < 2 ? null : new Found(at, head, [.. Enumerable.Range(at, end - at).Select(n => (lines[n], cells[n]))]);
            }
        }
        return null;
    }

    private static string[] Cells(string line, char mark)
    {
        var (all, one, quoted) = (new List<string>(), new System.Text.StringBuilder(), false);
        foreach (var c in line.Trim())
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (c == mark && !quoted) { all.Add(one.ToString().Trim()); one.Clear(); } else one.Append(c);
        }
        all.Add(one.ToString().Trim());
        // "| a | b |"
        if (mark == '|' && all.Count > 2 && all[0].Length == 0 && all[^1].Length == 0) all = all[1..^1];
        return [.. all];
    }

    private static decimal? Amount(string cell) => Figure().Match(cell) is { Success: true } m && decimal.TryParse(m.Groups["n"].Value.Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var d) ? d : null;

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"^\s*(?:RM|MYR|USD|SGD|EUR|\$|€)?\s*(?<n>-?\d[\d,]*(?:\.\d+)?)\s*$", How)] private static partial Regex Figure();
    [GeneratedRegex(@"\b(?:sort\w*|ordered|in (?:the )?order|arranged?|ranked|ascending|descending|alphabetical\w*|(?:biggest|largest|highest|smallest|lowest|cheapest|newest|oldest|latest|earliest|dearest|most expensive) (?:one )?(?:first|on top|at the top|to)|disusun|susun\w*|ikut (?:tarikh|jumlah|harga|nama|turutan)|mengikut \p{L}+)\b|வரிசை", How)] private static partial Regex Sorts();
    [GeneratedRegex(@"\b(?:biggest|largest|highest|most expensive|dearest|newest|latest|most recent|descending|high to low|big to small|terbesar|tertinggi|termahal|terbaru|besar ke(?:pada)? kecil)\b", How)] private static partial Regex Down();
    [GeneratedRegex(@"\b(?:smallest|lowest|cheapest|oldest|earliest|ascending|low to high|small to big|terkecil|terendah|termurah|terlama|kecil ke(?:pada)? besar)\b", How)] private static partial Regex Up();
    [GeneratedRegex(@"\b(?:by|ikut|mengikut)\s+(?<w>(?:the\s+)?[\p{L} ]{2,30})", How)] private static partial Regex By();
    [GeneratedRegex(@"\b(?:by|in order of|ikut|mengikut)\s+(?:the\s+)?(?:date|day|time|tarikh)\b|\b(?:newest|oldest|latest|earliest|most recent|terbaru|terlama|chronological\w*)\b", How)] private static partial Regex ByDate();
    [GeneratedRegex(@"\balphabetical\w*|\b(?:by|ikut|mengikut)\s+(?:the\s+)?(?:name|nama)\b|\ba to z\b", How)] private static partial Regex ByName();
    [GeneratedRegex(@"\b(?:RM|MYR|USD|SGD|amount|price|total|sum|cost|value|jumlah|harga|nilai|kos)\b", How)] private static partial Regex Money();
    [GeneratedRegex(@"\b(?:all|every|each|both|whole|complete|semua|setiap|kesemua\w*|kedua-dua)\b|அனைத்து|எல்லா", How)] private static partial Regex All();
    [GeneratedRegex(@"\b(?:over|above|below|under|more than|less than|at least|at most|except|excluding|without|only|not|bigger than|smaller than|since|after|before|between|that (?:are|is|were|was|have|has)|which (?:are|is|were|was|have|has)|top \d+|first \d+|last \d+|kecuali|tanpa|lebih|kurang|hanya|sahaja|yang)\b", How)] private static partial Regex Condition();
}

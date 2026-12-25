using System.Text.RegularExpressions;
using System.Text.Json.Nodes;

namespace PcRemote.Gateway;

/// <summary>A table out of a file that was read to its end, with the names of its columns.</summary>
internal sealed record Table(string File, string Sheet, IReadOnlyList<string> Head, IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>
/// "Which customer has to pay first" is a question to a table, and code reads tables better than any model. When it is clear which column holds the names and which one decides, the model is not even asked.
/// As soon as anything is not clear, this gives nothing, and the model lists the values as before.
/// </summary>
internal static partial class Tables
{
    private const int MostRows = 300;

    /// <summary>The tables that were read for the newest question. A file that was read only in part is left out: the row that decides may stand in the rest.</summary>
    /// <param name="earlier">When nothing was read for the newest question, also what was read for the one before it.</param>
    public static IReadOnlyList<Table> Of(IReadOnlyList<ChatLine> lines, bool earlier = false)
    {
        var last = lines.Select((l, i) => (l, i)).LastOrDefault(x => x.l.Who == "you").i;
        var all = new List<Table>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // "And how much is left for her?" Nothing is read again for that. Then the tables of the question before it are meant.
        if (earlier && !lines.Skip(last + 1).Any(l => l.Who == "did" && l.Data?.Contains("\"read_file\"", StringComparison.Ordinal) == true)) last = lines.Take(last).Select((l, i) => (l, i)).LastOrDefault(x => x.l.Who == "you" && lines.Skip(x.i + 1).Any(l => l.Who == "did" && l.Data?.Contains("\"read_file\"", StringComparison.Ordinal) == true), (l: null!, i: -1)).i;
        foreach (var l in lines.Skip(last + 1).Where(l => l.Who == "did" && l.Data is not null))
        {
            if (JsonNode.Parse(l.Data!) is not JsonObject d || d["tool"]?.GetValue<string>() != "read_file" || d["call"]?["file"]?.ToString() is not { } path || d["result"]?.GetValue<string>() is not { } text) continue;
            if (text.StartsWith("Not done.", StringComparison.Ordinal) || !text.Split('\n')[0].EndsWith("the whole file):", StringComparison.Ordinal) && !text.Split('\n')[0].EndsWith(", the whole file:", StringComparison.Ordinal) || !seen.Add(path)) continue;
            var file = path.Split('\\', '/')[^1];
            var csv = file.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
            var (sheet, head, rows) = ("", (string[]?)null, new List<IReadOnlyList<string>>());
            var (by, broken, wide) = ('\0', false, 0);
            // Only a table that is whole may say "these are all the rows". A line in between ended it, and the rows below it were missing without a word.
            void Cut() { if (wide > 0) all.RemoveAt(all.Count - 1); wide = 0; }
            void Close() { if (head is not null) wide = 0; if (head is not null && rows.Count >= 2) { var (names, all_) = Widened(head, rows); all.Add(new Table(file, sheet, names, all_)); wide = head.Length; } (head, rows) = (null, []); }
            foreach (var raw in Evidence.Body(text).Split('\n'))
            {
                if (Sheet().Match(raw) is { Success: true } m) { Close(); (sheet, wide) = (m.Groups[1].Value, 0); continue; }
                var row = RowNumber().Replace(raw, "");
                if (csv && by == '\0' && row.Trim().Length > 0) by = Sums.Mark(row);
                // A cell with a line break in it: the rest of it stands in the next line.
                if (csv && row.Count(c => c == '"') % 2 == 1) broken = true;
                var cells = csv ? [.. Sums.Cells(row, by)] : row.Split(" | ").Select(c => c.Trim()).ToArray();
                if (cells.Length < 2) { Close(); continue; }
                // Empty cells at the end of a row are not shown at all: "Aina Sofea | 78" below a heading of four.
                if (head is not null && cells.Length < head.Length) cells = [.. cells, .. Enumerable.Repeat("", head.Length - cells.Length)];
                if (head is not null && cells.Length == head.Length) { rows.Add(cells); continue; }
                Close();
                // The first row names the columns only if it holds no figures. "December paid" and "January" are names of columns too, but not all of them can be months.
                if (cells.All(c => c.Length > 0) && cells.All(c => FactReader.Of(c).Count == 0 || !c.Any(char.IsDigit)) && cells.Any(c => FactReader.Of(c).Count == 0)) (head, wide) = (cells, 0);
                else if (cells.Length >= wide) Cut();
            }
            Close();
            if (broken) all.RemoveAll(t => t.File == file);
        }
        return all;
    }

    /// <summary>
    /// He wants certain rows in a new file, and the small model leaves one out. When every column of its own heading is one of the table, code writes the rows itself. Null when that is not clear.
    /// </summary>
    internal static string? Refilled(string text, IReadOnlyList<string> head, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count < 2 || rows.Count == 0) return null;
        var bars = lines[0].Contains(" | ", StringComparison.Ordinal);
        var by = bars ? '|' : Sums.Mark(lines[0]);
        var names = Sums.Cells(lines[0], by).Select(c => c.Trim()).ToList();
        if (names.Count < 2 || names.Any(n => n.Length == 0 || n.Any(char.IsDigit))) return null;
        var columns = new List<int>();
        foreach (var n in names)
        {
            var words = Words().Matches(n).Select(w => w.Value).ToList();
            var same = Enumerable.Range(0, head.Count).Where(c => head[c].Trim().Equals(n, StringComparison.OrdinalIgnoreCase)).ToList();
            if (same.Count == 0) same = [.. Enumerable.Range(0, head.Count).Where(c => words.Count > 0 && words.All(w => Words().Matches(head[c]).Any(h => h.Value.Equals(w, StringComparison.OrdinalIgnoreCase))))];
            if (same is not [var one] || columns.Contains(one)) return null;
            columns.Add(one);
        }
        string Cell(string v) => !bars && (v.Contains(by) || v.Contains('"')) ? $"\"{v.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : v;
        var between = bars ? " | " : by.ToString();
        // What stands around the rows, such as a line of thanks, is not lost by accident: then it is left to the model.
        return lines.Skip(1).Any(l => Sums.Cells(l, by).Count != names.Count) ? null : string.Join('\n', rows.Select(r => string.Join(between, columns.Select(c => Cell(c < r.Count ? r[c] : "")))).Prepend(lines[0]));
    }

    /// <summary>The table with what can be worked out for every row: the nights between two days, and what so many of something come to.</summary>
    internal static (IReadOnlyList<string> Head, IReadOnlyList<IReadOnlyList<string>> Rows) Widened(IReadOnlyList<string> head, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        if (Between_(head, rows) is { } b)
        {
            rows = [.. rows.Select(r => (IReadOnlyList<string>)[.. r, .. Enumerable.Repeat("", Math.Max(0, head.Count - r.Count)), Day(r, b.From) is { } from && Day(r, b.To) is { } to && to >= from ? Calculator.Number(to.DayNumber - from.DayNumber + (b.Name == "Days" ? 1 : 0)) : ""])];
            head = [.. head, b.Name];
        }
        if (Product(head, rows) is { } p)
        {
            rows = [.. rows.Select(r => (IReadOnlyList<string>)[.. r, Times(r, p) is { } m ? Calculator.Number(m) : ""])];
            head = [.. head, p.Name];
        }
        return (head, rows);
    }
    /// <summary>The two columns that say from when until when.</summary>
    internal static (int From, int To)? Stay(IReadOnlyList<string> head, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        bool Days(int c) => rows.All(r => c >= r.Count || r[c].Length == 0 || Day(r, c) is not null) && rows.Any(r => Day(r, c) is not null);
        var from = Enumerable.Range(0, head.Count).Where(c => Comes().IsMatch(head[c]) && Days(c)).ToList();
        var to = Enumerable.Range(0, head.Count).Where(c => Goes().IsMatch(head[c]) && Days(c)).ToList();
        return from is [var a] && to is [var b] && a != b ? (a, b) : null;
    }
    internal static bool Overnight(IReadOnlyList<string> head) => head.Contains("Nights");
    internal static DateOnly? Day(IReadOnlyList<string> row, int column) => column < row.Count && FactReader.Of(row[column]) is [{ Whole: { } d }] ? d : null;
    /// <summary>"Arrives" and "Leaves", with a price per night: the small model counted five nights from 27 December to 2 January.</summary>
    private static (int From, int To, string Name)? Between_(IReadOnlyList<string> head, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        if (Stay(head, rows) is not var (a, b) || head.Any(h => Many().IsMatch(h) && NightOrDay().IsMatch(h))) return null;
        // Nights are counted between the days, and days with both ends. Which of the two it is, the price or the words say.
        return head.Any(h => Nightly().IsMatch(h)) || Guest().IsMatch(head[a]) ? (a, b, "Nights") : head.Any(h => Daily().IsMatch(h)) ? (a, b, "Days") : null;
    }
    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"^\W*(?:arriv\w*|check-?\s?in|from|start\w*|begin\w*|first\s+day|pick-?up|tiba|masuk|mula|dari)\b", How)] private static partial Regex Comes();
    [GeneratedRegex(@"^\W*(?:leav\w*|depart\w*|check-?\s?out|until|till|to|end\w*|last\s+day|return\w*|keluar|balik|tamat|hingga|sehingga)\b", How)] private static partial Regex Goes();
    [GeneratedRegex(@"\b(?:arriv\w*|check-?\s?in|tiba|masuk)\b", How)] private static partial Regex Guest();
    [GeneratedRegex(@"\b(?:nights?|nightly|malam|semalam)\b", How)] private static partial Regex Nightly();
    [GeneratedRegex(@"\b(?:(?:per|a|each)\s+day|daily|sehari)\b", How)] private static partial Regex Daily();
    [GeneratedRegex(@"\b(?:nights?|days?|malam|hari)\b", How)] private static partial Regex NightOrDay();

    /// <summary>
    /// "Pieces" and "Price each": what one row comes to stands in no column. Without it the prices of single pieces were added up, and three cakes at RM 38 were a debt of RM 38.
    /// </summary>
    /// <returns>The two columns, and what the one that is worked out is called. Null when there is a column with the amount already, or when it is not clear.</returns>
    internal static (int Count, int Price, string Name)? Product(IReadOnlyList<string> head, IEnumerable<IReadOnlyList<string>> rows)
    {
        bool All(int c) => rows.All(r => c >= r.Count || r[c].Length == 0 || Of(r[c]) is not null) && rows.Any(r => c < r.Count && Of(r[c]) is not null);
        var price = Enumerable.Range(0, head.Count).Where(c => One().IsMatch(head[c]) && All(c)).ToList();
        if (price is not [var p]) return null;
        var count = Enumerable.Range(0, head.Count).Where(c => c != p && Many().IsMatch(head[c]) && All(c)).ToList();
        // Persons and nights, and a price per night: the nights are meant.
        if (count.Count > 1) count = [.. count.Where(c => Words().Matches(head[c]).Select(w => w.Value.TrimEnd('s')).Any(w => w.Length > 1 && Words().Matches(head[p]).Any(x => x.Value.TrimEnd('s').Equals(w, StringComparison.OrdinalIgnoreCase))))];
        if (count is not [var n] || Enumerable.Range(0, head.Count).Any(c => c != p && c != n && Whole().IsMatch(head[c]) && All(c))) return null;
        return (n, p, $"{head[n]} × {head[p]}");
    }
    [GeneratedRegex(@"\p{L}+")] private static partial Regex Words();
    internal static decimal? Times(IReadOnlyList<string> row, (int Count, int Price, string Name) p) => p.Count < row.Count && p.Price < row.Count && Of(row[p.Count]) is { } n && Of(row[p.Price]) is { } m ? n * m : null;
    internal static decimal? Of(string cell) => Figure().Match(cell) is { Success: true } m && decimal.TryParse(m.Groups["n"].Value.Replace(",", "", StringComparison.Ordinal), System.Globalization.NumberStyles.AllowDecimalPoint | System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
    [GeneratedRegex(@"^\s*(?:RM|MYR|USD|SGD|EUR|\$|€)?\s*(?<n>-?\d[\d,]*(?:\.\d+)?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Figure();
    [GeneratedRegex(@"\b(?:each|apiece|per\s+(?:piece|unit|hour|day|night|kg|litre|box|item|head|person)|unit\s+(?:price|cost)|(?:hourly|daily|nightly)\s+rate|rate|(?:harga|kos)\s+(?:se)?(?:unit|biji|jam|hari|sekotak))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex One();
    [GeneratedRegex(@"^\W*(?:(?:no\.?|number|total)\s+of\s+)?(?:pieces?|pcs|qty|quantity|units?|count|hours?(?:\s+worked)?|days?|nights?|kg|kilos?|litres?|boxes|cartons?|items?|people|persons?|kuantiti|bilangan|unit|jam|hari|malam|orang)\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Many();
    [GeneratedRegex(@"\b(?:total|amount|sum|sub-?total|value|jumlah|amaun)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Whole();

    /// <summary>The names and the values that decide, as "name = value" lines. Null when it is not wholly clear which ones are meant.</summary>
    public static string? Listed(string question, IReadOnlyList<ChatLine> lines)
    {
        if (Ranking.Wanted(question) is not { } wanted) return null;
        var language = AgentPrompts.Language(question);
        var words = Agent.Telling(question).Where(w => !Ranking.IsOrderWord(w)).Select(w => Glossary.English(w, language) is { } english ? new[] { w, english } : [w]).ToList();
        string? found = null;
        foreach (var t in Of(lines).Where(t => t.Rows.Count <= MostRows))
        {
            if (Listed(question, wanted, words, t) is not { } one) continue;
            // Two tables that both could be meant: then it is not clear.
            if (found is not null) return null;
            found = one;
        }
        return found;
    }

    private static string? Listed(string question, string wanted, List<string[]> words, Table t)
    {
        bool Says(string text, string[] word) => word.Any(w => text.Contains(w.Length > 5 ? w[..Math.Max(4, w.Length - 2)] : w.Length > 3 ? w[..Math.Max(3, w.Length - 1)] : w, StringComparison.OrdinalIgnoreCase));
        var columns = Enumerable.Range(0, t.Head.Count).ToList();
        List<string> Cells(int c) => [.. t.Rows.Select(r => r[c])];
        // Who or what is compared: the column that the question names, else the first one that holds a different name in every row.
        var names = columns.Where(c => Cells(c) is var cells && cells.All(x => x.Length > 1 && x.Count(char.IsLetter) >= 2 && !x.Contains('=')) && cells.Distinct(StringComparer.OrdinalIgnoreCase).Count() == cells.Count).ToList();
        if (names.Count == 0) return null;
        var name = names.Where(c => words.Any(w => Says(t.Head[c], w))).DefaultIfEmpty(names[0]).First();
        // What decides: the one column of dates or of numbers. With several, the one that the question names.
        var values = columns.Where(c => c != name && Cells(c).All(x => FactReader.Of(x) is [var f] && (wanted == "date" ? f.Whole is not null : f.Whole is null && f.Amount is not null && !x.Any(char.IsLetter) || wanted == "amount" && Money().IsMatch(x))) && !NoAmount().IsMatch(t.Head[c])).ToList();
        // "The biggest order": what it comes to decides, and not the price of one piece.
        if (wanted == "amount" && Product(t.Head.Take(t.Head.Count - 1).ToList(), t.Rows) is { } product && values.Contains(t.Head.Count - 1) && product.Name == t.Head[^1]) values = values.Where(c => c != product.Price && c != t.Head.Count - 1 && words.Any(w => Says(t.Head[c], w))).ToList() is { Count: 1 } said ? said : [t.Head.Count - 1];
        if (values.Count > 1) values = [.. values.Where(c => words.Any(w => Says(t.Head[c], w)))];
        if (values.Count != 1) return null;
        // Every word that carries something must have a place. "Which customer in Melaka" cannot be answered by all the customers.
        var place = $"{t.File} {t.Sheet} {t.Head[name]} {t.Head[values[0]]}";
        var open = words.Where(w => !Says(place, w)).ToList();
        var rows = t.Rows.ToList();
        if (open.Count > 0)
        {
            // Or it is one of the names: "Aisyah or Kumar". Then only those are compared.
            var named = rows.Where(r => open.Any(w => Says(r[name], w))).ToList();
            if (named.Count < 2 || open.Any(w => !named.Any(r => Says(r[name], w)))) return null;
            rows = named;
        }
        var money = Ringgit().IsMatch(t.Head[values[0]]);
        return string.Join('\n', rows.Select(r => $"{r[name]} = {(money && !r[values[0]].Contains("RM", StringComparison.OrdinalIgnoreCase) ? "RM " : "")}{r[values[0]]}"));
    }

    [GeneratedRegex(@"^\[sheet (.+)\]$")] private static partial Regex Sheet();
    [GeneratedRegex(@"^\d+: ")] private static partial Regex RowNumber();
    [GeneratedRegex(@"^(RM|MYR)?\s?-?\d[\d,]*(\.\d+)?$", RegexOptions.IgnoreCase)] private static partial Regex Money();
    [GeneratedRegex(@"\b(RM|MYR|ringgit|amount|jumlah|harga|price|balance|baki)\b", RegexOptions.IgnoreCase)] private static partial Regex Ringgit();
    /// <summary>Numbers that name something and measure nothing.</summary>
    [GeneratedRegex(@"^\W*(no|nos|id|ref|code|kod|bil|year|tahun|phone|tel|telefon|postcode|poskod|row|invoice|invois|account|akaun)\W*$|\b(number|nombor|no\.)", RegexOptions.IgnoreCase)] private static partial Regex NoAmount();
}

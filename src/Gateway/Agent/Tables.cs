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
    public static IReadOnlyList<Table> Of(IReadOnlyList<ChatLine> lines)
    {
        var last = lines.Select((l, i) => (l, i)).LastOrDefault(x => x.l.Who == "you").i;
        var all = new List<Table>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in lines.Skip(last + 1).Where(l => l.Who == "did" && l.Data is not null))
        {
            if (JsonNode.Parse(l.Data!) is not JsonObject d || d["tool"]?.GetValue<string>() != "read_file" || d["call"]?["file"]?.ToString() is not { } path || d["result"]?.GetValue<string>() is not { } text) continue;
            if (text.StartsWith("Not done.", StringComparison.Ordinal) || !text.Split('\n')[0].EndsWith("the whole file):", StringComparison.Ordinal) && !text.Split('\n')[0].EndsWith(", the whole file:", StringComparison.Ordinal) || !seen.Add(path)) continue;
            var file = path.Split('\\', '/')[^1];
            var csv = file.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
            var (sheet, head, rows) = ("", (string[]?)null, new List<IReadOnlyList<string>>());
            void Close()
            {
                if (head is not null && rows.Count >= 2) all.Add(Product(head, rows) is { } p ? new Table(file, sheet, [.. head, p.Name], [.. rows.Select(r => (IReadOnlyList<string>)[.. r, Times(r, p) is { } m ? Calculator.Number(m) : ""])]) : new Table(file, sheet, head, rows));
                (head, rows) = (null, []);
            }
            foreach (var raw in Evidence.Body(text).Split('\n'))
            {
                if (Sheet().Match(raw) is { Success: true } m) { Close(); sheet = m.Groups[1].Value; continue; }
                var row = RowNumber().Replace(raw, "");
                var cells = csv ? row.Contains('"') ? [row] : row.Split(',') : row.Split(" | ");
                cells = [.. cells.Select(c => c.Trim())];
                if (cells.Length < 2) { Close(); continue; }
                if (head is not null && cells.Length == head.Length) { rows.Add(cells); continue; }
                Close();
                // The first row names the columns only if it holds no figures.
                if (cells.All(c => c.Length > 0) && cells.All(c => FactReader.Of(c).Count == 0)) head = cells;
            }
            Close();
        }
        return all;
    }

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
        if (count is not [var n] || Enumerable.Range(0, head.Count).Any(c => c != p && c != n && Whole().IsMatch(head[c]) && All(c))) return null;
        return (n, p, $"{head[n]} × {head[p]}");
    }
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

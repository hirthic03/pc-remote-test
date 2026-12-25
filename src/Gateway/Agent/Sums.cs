using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// The tables in his files are added up by code, sheet by sheet and column by column, before an AI says a word about them.
/// Asked for the total of two months and how much of it was rent, the small model added up the rent and called it the total. A sum that nobody labelled proves nothing.
/// </summary>
internal static partial class Sums
{
    private sealed record Sheet(string Name, IReadOnlyList<string> Head, IReadOnlyList<IReadOnlyList<string>> Rows);
    private sealed record Column(Sheet Of, string Name, IReadOnlyList<(decimal Amount, string Row, bool? Paid)> Cells) { public decimal Sum => Cells.Sum(c => c.Amount); }

    /// <summary>What the tables give, each in words of its own, or nothing when there is no table with numbers to add.</summary>
    /// <param name="files">Files that were read to their end, with their words.</param>
    /// <param name="asked">What he wrote, so that the months and things that he names are added up as well.</param>
    public static List<string> Facts(IEnumerable<(string Name, string Text)> files, string asked)
    {
        var all = new List<string>();
        // "Oct.csv" and "Nov.csv" with the same heading are one table in two parts, as if they were two sheets of one workbook.
        // Without that, "how many hours did she work in October and November?" was 118: the small model took the 40 of November twice.
        var read = files.Select(f => (Name: f.Name, Sheets: Read(f.Name, f.Text))).ToList();
        var parts = read.Where(r => r.Sheets is [{ Name: "", Head.Count: > 1 }]).GroupBy(r => string.Join('|', r.Sheets[0].Head).ToUpperInvariant()).Where(g => g.Count() > 1).ToList();
        var tables = read.Where(r => !parts.Any(g => g.Any(p => p.Name == r.Name))).Select(r => (r.Name, r.Sheets))
            .Concat(parts.Select(g => (Name: "these files", Sheets: g.Select(p => p.Sheets[0] with { Name = Path.GetFileNameWithoutExtension(p.Name) }).ToList())));
        foreach (var (name, sheets) in tables)
        {
            var columns = sheets.SelectMany(Numbers).ToList();
            if (columns.Count is 0 or > 40) continue;
            if (Over(sheets, asked) is { Count: > 0 } over)
            {
                all.AddRange(over);
                if (over.Any(o => o.StartsWith(Theirs, StringComparison.Ordinal))) continue;
            }
            foreach (var same in columns.GroupBy(c => c.Name.ToUpperInvariant()))
            {
                var list = same.ToList();
                var what = list[0].Name.Length > 0 ? $"column {list[0].Name}" : "the numbers";
                // "How much in November, not counting the rent?" Then only that is given, or the small model takes the sum with the rent in it.
                if (Without(list, asked) is { Count: > 0 } left)
                {
                    var wide = Excluding().Replace(asked, " ");
                    var some = list.Where(c => !left.Any(w => Named(c.Of.Name, w))).ToList();
                    if (some.Where(c => Named(c.Of.Name, wide)).ToList() is { Count: > 0 } those) some = those;
                    var sums = some.Select(c => (c, Sum: c.Cells.Where(x => !left.Any(w => Has(x.Row, w))).Sum(x => x.Amount))).ToList();
                    var tail = $"{what}, without {string.Join(" and ", left.Select(w => $"\"{w}\""))}";
                    foreach (var (c, sum) in sums.Take(14)) all.Add($"{Place(c.Of, name)}, {tail}: {Say(sum)}");
                    if (sums.Count > 1) all.Add($"{(sums.Count == 2 ? $"{sums[0].c.Of.Name} and {sums[1].c.Of.Name}" : $"All {sums.Count} sheets")} together, {tail}: {Say(sums.Sum(s => s.Sum))}");
                    continue;
                }
                // "How much do Klinik Damai and Bengkel Jaya owe together?" There are three in the table, and the small model took the sum of all three.
                if (Picked(list, asked) is { Count: > 1 } picked)
                {
                    var some = list.Where(c => Named(c.Of.Name, asked)).ToList() is { Count: > 0 } those ? those : list;
                    var sums = some.Select(c => (c, Sum: c.Cells.Where(x => picked.Any(p => p.Rows.Contains(x.Row))).Sum(x => x.Amount), Any: c.Cells.Any(x => picked.Any(p => p.Rows.Contains(x.Row))))).Where(s => s.Any).ToList();
                    var who = $"{(Together().IsMatch(asked) ? "Only " : "")}{string.Join(" and ", picked.Select(p => $"\"{p.Label}\""))} together";
                    if (sums.Count > 0) all.Add($"{who}, {what}: {Say(sums.Sum(s => s.Sum))}");
                    if (sums.Count > 1) foreach (var (c, sum, _) in sums.Take(14)) all.Add($"{Place(c.Of, name)}, {string.Join(" and ", picked.Select(p => $"\"{p.Label}\""))}, {what}: {Say(sum)}");
                    if (!Everyone().IsMatch(asked)) continue;
                }
                // "How much did Perdana pay us?" The list holds an invoice of theirs that is still open, and the small model counted it as paid.
                if (Settled(list, asked, what, name) is { Count: > 0 } settled)
                {
                    all.AddRange(settled);
                    if (settled.Any(s => s.StartsWith(Theirs, StringComparison.Ordinal))) continue;
                }
                foreach (var c in list.Take(14)) all.Add($"{Place(c.Of, name)}, {what}: all {c.Cells.Count} rows together are {Say(c.Sum)}{(c.Name.Contains(" × ", StringComparison.Ordinal) && c.Cells.Count <= 8 ? $" = {string.Join(" + ", c.Cells.Select(x => $"{Say(x.Amount)} ({x.Row.Split(" | ").FirstOrDefault(w => w.Any(char.IsLetter))})"))}" : "")}");
                if (Changed(list, asked, what) is { } changed) all.Add(changed);
                if (list.Count > 1)
                {
                    var named = list.Where(c => Named(c.Of.Name, asked)).ToList();
                    if (named.Count > 1 && named.Count < list.Count) all.Add($"{string.Join(" and ", named.Select(c => c.Of.Name))} together, {what}: {Say(named.Sum(c => c.Sum))}");
                    all.Add($"{(list.Count == 2 ? $"{list[0].Of.Name} and {list[1].Of.Name}" : $"All {list.Count} sheets")} together, {what}: {Say(list.Sum(c => c.Sum))}");
                    if (Average().IsMatch(asked)) all.Add($"The average of the {list.Count} sheets, {what}: {Say(Math.Round(list.Average(c => c.Sum), 2))}");
                }
                // "What was the biggest single one that is not rent?"
                if (Biggest().IsMatch(asked) || Smallest().IsMatch(asked))
                {
                    var rows = list.SelectMany(c => c.Cells.Select(x => (x.Amount, Text: string.Join(", ", new[] { string.Join(" ", x.Row.Split(" | ").Where(w => w.Any(char.IsLetter))), c.Of.Name }.Where(w => w.Length > 0))))).ToList();
                    if (rows.Count > 2) all.Add($"The {(Smallest().IsMatch(asked) ? "smallest" : "largest")} single amounts, {what}: {string.Join("; ", (Smallest().IsMatch(asked) ? rows.OrderBy(r => r.Amount) : rows.OrderByDescending(r => r.Amount)).Take(6).Select(r => $"{Say(r.Amount)} ({r.Text})"))}");
                }
                // The things that he names: "how much of that was rent?"
                // "In October and November": the other months that were read as well are not meant.
                var months = list.Where(c => Named(c.Of.Name, asked)).ToList();
                if (months.Count == 0) months = list;
                var things = Things(list, asked).Take(6).ToList();
                if (things.Count == 1 && Together().IsMatch(asked) && !Everyone().IsMatch(asked) && !PartOf().IsMatch(asked) && months.SelectMany(c => c.Cells.Where(x => Has(x.Row, things[0]))).ToList() is { Count: > 1 } mine)
                    all.Add($"{Theirs}\"{things[0]}\", {what}: {string.Join(" + ", months.SelectMany(c => c.Cells.Where(x => Has(x.Row, things[0])).Select(x => (c.Of.Name.Length > 0 ? c.Of.Name + " " : "") + Say(x.Amount))))} = {Say(mine.Sum(x => x.Amount))}");
                foreach (var thing in things)
                {
                    var hits = months.Select(c => (c.Of.Name, Amounts: c.Cells.Where(x => Has(x.Row, thing)).Select(x => x.Amount).ToList())).Where(h => h.Amounts.Count > 0).ToList();
                    // "The internet for a whole year": the table holds single months.
                    if (WholeYear().IsMatch(asked) && hits.Count > 0 && hits.All(h => h.Amounts.Count == 1 && h.Amounts[0] == hits[0].Amounts[0]) && list.All(c => c.Of.Name.Length > 0 && Word().Matches(c.Of.Name).Any(w => Watch.Month(w.Value) is not null)))
                        all.Add($"\"{thing}\" for a whole year, 12 months at {Say(hits[0].Amounts[0])} a month: {Say(hits[0].Amounts[0] * 12)}");
                    if (hits.Sum(h => h.Amounts.Count) < 2) continue;
                    var sum = hits.Sum(h => h.Amounts.Sum());
                    all.Add($"Only the rows with \"{thing}\", {what}: {string.Join(", ", hits.Take(14).Select(h => $"{(h.Name.Length > 0 ? h.Name + " " : "")}{Say(h.Amounts.Sum())}"))}{(hits.Count > 1 ? $", together {Say(sum)}" : "")}");
                }
            }
        }
        // "Take off 5%": the percent of each of these sums.
        if (all.Count is > 0 and <= 30 && Reckoner.Way_(asked) is { } way)
            foreach (var f in all.Where(f => Sum().IsMatch(f)).Take(8).ToList())
                if (Sum().Match(f) is var m && decimal.TryParse(m.Groups["n"].Value, NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) && d > 0)
                    all.Add($"{way.Percent.ToString("0.##", CultureInfo.InvariantCulture)}% {(way.Way < 0 ? "less than" : way.Way > 0 ? "more than" : "of")} the {Say(d)} of {f.Split(',')[0]} is {Say(Math.Round(way.Way == 0 ? d * way.Percent / 100 : d * (100 + way.Way * way.Percent) / 100, 2, MidpointRounding.AwayFromZero))}");
        return all.Count > 40 ? all[..40] : all;
    }

    /// <summary>"Did November cost more than October, and why?" The small model gave both totals, and as the reason that one is larger than the other.</summary>
    private static string? Changed(List<Column> list, string asked, string what)
    {
        if (!Differs().IsMatch(asked)) return null;
        var two = list.Where(c => Named(c.Of.Name, asked)).ToList();
        if (two.Count == 0 && list.Count == 2) two = list;
        if (two is not [var a, var b]) return null;
        static string? Label(string row) => row.Split(" | ").FirstOrDefault(w => w.Any(char.IsLetter));
        var (was, now) = (Of(a), Of(b));
        if (was is null || now is null) return null;
        var rows = was.Keys.Union(now.Keys, StringComparer.OrdinalIgnoreCase).Select(k => (Name: k, Was: was.GetValueOrDefault(k), Now: now.GetValueOrDefault(k), Only: !was.ContainsKey(k) ? b.Of.Name : !now.ContainsKey(k) ? a.Of.Name : null)).Where(r => r.Was != r.Now).OrderByDescending(r => Math.Abs(r.Now - r.Was)).ToList();
        return rows.Count is 0 or > 20 ? null : $"From {a.Of.Name} to {b.Of.Name}, {what}, this changed, the largest first: {string.Join("; ", rows.Take(8).Select(r => $"{r.Name} {(r.Now > r.Was ? "+" : "-")}{Say(Math.Abs(r.Now - r.Was))}{(r.Only is null ? $" ({Say(r.Was)} to {Say(r.Now)})" : $" (only in {r.Only})")}"))}. Altogether {(b.Sum >= a.Sum ? "+" : "-")}{Say(Math.Abs(b.Sum - a.Sum))}";
        static Dictionary<string, decimal>? Of(Column c)
        {
            var all = c.Cells.Select(x => (Name: Label(x.Row), x.Amount)).ToList();
            return all.Any(x => x.Name is null) || all.Select(x => x.Name!).Distinct(StringComparer.OrdinalIgnoreCase).Count() != all.Count ? null : all.ToDictionary(x => x.Name!, x => x.Amount, StringComparer.OrdinalIgnoreCase);
        }
    }
    [GeneratedRegex(@"\b(?:more|less|higher|lower|why|chang\w*|differ\w*|compar\w*|rise|rose|went\s+up|went\s+down|increase\w*|kenapa|mengapa|lebih|beza|banding\w*)\b|ஏன்", How)] private static partial Regex Differs();

    /// <summary>The same for the files that were read to their end in this chat.</summary>
    public static List<string> Facts(IReadOnlyList<ChatLine> lines, string asked) => Facts(Whole(lines).Where(f => !Apart(asked, f.Name, f.Text)), asked);

    /// <summary>"How much did we spend on the van this year?" The list of invoices was read as well, because it says 2026, and all of them together were given as the price of the van. A table that does not speak of the van has no sum for it.</summary>
    internal static bool Apart(string asked, string name, string text)
    {
        // "Write it into october.txt on my desktop" speaks of no desktop.
        if ((Wishes.Of(asked) & Wish.Change) != 0) return false;
        var things = OnWhat().Matches(asked).Select(m => m.Groups["n"].Value).Where(w => !AgentPrompts.IsSmallWord(w) && Watch.Month(w) is null && !NoThing().IsMatch(w)).ToList();
        var language = AgentPrompts.Language(asked);
        bool Speaks(string w) => $"{name} {text}" is var all && (all.Contains(w.Length > 4 && w.EndsWith('s') ? w[..^1] : w, StringComparison.OrdinalIgnoreCase) || Glossary.StandsIn(w, all, language) || Glossary.StandsIn(w, all, null) || w.EndsWith('s') && Glossary.StandsIn(w[..^1], all, language));
        return things.Count > 0 && !things.Any(Speaks);
    }
    [GeneratedRegex(@"\b(?:on|for|untuk|bagi)\s+(?:(?:the|our|my|a|an|all|this|that|new|old)\s+)*(?<n>\p{L}{3,})", How)] private static partial Regex OnWhat();
    [GeneratedRegex(@"^(?:everything|anything|something|each|both|all|years?|months?|weeks?|days?|quarter|hours?|first|last|next|average|total|whole|me|us|them|him|her|sale|semua|bulan|tahun|minggu|hari|setiap|people|one|two|three|desktop|documents|downloads|\p{L}*day)$", How)] private static partial Regex NoThing();

    private static IEnumerable<(string Name, string Text)> Whole(IReadOnlyList<ChatLine> lines)
    {
        var files = lines.Where(l => l.Who == "did" && l.Data is not null).Select(l => JsonNode.Parse(l.Data!) as JsonObject).OfType<JsonObject>()
            .Where(d => d["tool"]?.GetValue<string>() == "read_file" && d["result"]?.GetValue<string>() is { } r && !r.StartsWith("Not done", StringComparison.Ordinal)).Select(d => (File: d["call"]?["file"]?.ToString() ?? "", Text: d["result"]!.GetValue<string>()));
        foreach (var file in files.GroupBy(f => f.File, StringComparer.OrdinalIgnoreCase))
        {
            var name = file.Key.Split('/', '\\')[^1];
            if (!Path.GetExtension(name).ToLowerInvariant().StartsWith(".xls", StringComparison.Ordinal) && !name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) continue;
            var last = file.Last().Text;
            if (Evidence.PartOf(last) is not { } p) { yield return (name, Body(last)); continue; }
            // In several parts: only when all of them are there.
            var parts = file.Select(f => (Part: Evidence.PartOf(f.Text), f.Text)).Where(f => f.Part?.Of == p.Of).GroupBy(f => f.Part!.Value.Part).OrderBy(g => g.Key).Select(g => Body(g.Last().Text)).ToList();
            if (parts.Count == p.Of) yield return (name, string.Concat(parts));
        }
        static string Body(string result) => result.IndexOf('\n', StringComparison.Ordinal) is > 0 and var i ? Goes().Replace(result[(i + 1)..], "") : "";
    }
    [GeneratedRegex(@"\n\(Part \d+ goes on from here\.\)$")] private static partial Regex Goes();

    /// <summary>Does he ask for something that a sum may answer?</summary>
    public static bool Wanted(string question) => Asks().IsMatch(question) || Left_().IsMatch(question);
    /// <summary>Does it need more than adding up?</summary>
    public static bool More(string question) => Other().IsMatch(Excluding().Replace(question, " "));
    /// <summary>What he does not want to be counted, as far as it stands in the table: "excluding rent and internet", "except October", "tidak termasuk sewa".</summary>
    private static List<string> Without(List<Column> columns, string asked)
    {
        if (Excluding().Match(asked) is not { Success: true } m) return [];
        var language = AgentPrompts.Language(asked);
        return [.. Letters().Matches(m.Groups["w"].Value).Select(x => x.Value).Where(w => w.Length > 2 && !AgentPrompts.IsSmallWord(w)).Select(w => new[] { w, Glossary.English(w, language) ?? w }.FirstOrDefault(v => columns.Any(c => c.Of.Name.Length > 0 && Named(c.Of.Name, v) || c.Cells.Any(x => Has(x.Row, v))))).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
    }
    /// <summary>The rows that he names, when he names several and not all of them: each by the words that no other row has.</summary>
    private static List<(string Label, HashSet<string> Rows)> Picked(List<Column> columns, string asked)
    {
        // What a row is called: the first of its cells with words in it.
        var rows = columns.SelectMany(c => c.Cells).Select(x => (x.Row, Label: x.Row.Split(" | ").FirstOrDefault(w => w.Any(char.IsLetter) && FactReader.Of(w).All(f => f.Kind != "date")) ?? "")).Where(r => r.Label.Length > 0).ToList();
        var labels = rows.Select(r => r.Label).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (labels.Count is < 3 or > 200) return [];
        var language = AgentPrompts.Language(asked);
        var said = Agent.Telling(asked).SelectMany(w => Glossary.English(w, language) is { } english ? [w, english] : new[] { w }).Where(w => w.Length > 3).ToList();
        var hits = labels.Where(l => asked.Contains(l, StringComparison.OrdinalIgnoreCase) && l.Length > 3 || said.Any(w => Has(l, w) && labels.Count(o => Has(o, w)) == 1)).ToList();
        // "From September to November": October is one of them.
        if (hits is [var a, var b] && FromTo().Match(asked) is { Success: true } span && labels.FindIndex(l => l.Equals(a, StringComparison.OrdinalIgnoreCase)) is var i && labels.FindIndex(l => l.Equals(b, StringComparison.OrdinalIgnoreCase)) is var j && i >= 0 && j > i
            && span.Groups["a"].Value.Contains(a.Split(' ')[0], StringComparison.OrdinalIgnoreCase) && span.Groups["b"].Value.Contains(b.Split(' ')[0], StringComparison.OrdinalIgnoreCase)) hits = labels[i..(j + 1)];
        return hits.Count < 2 || hits.Count == labels.Count ? [] : [.. hits.Select(h => (h, rows.Where(r => r.Label.Equals(h, StringComparison.OrdinalIgnoreCase)).Select(r => r.Row).ToHashSet()))];
    }
    [GeneratedRegex(@"\b(?:from|between|dari|antara)?\s*(?<a>[\p{L}\p{M}\d]{3,}(?:\s\d{4})?)\s+(?:to|until|till|through|hingga|sampai|sehingga)\s+(?<b>[\p{L}\p{M}\d]{3,})|\b(?:between|antara)\s+(?<a>[\p{L}\p{M}\d]{3,})\s+(?:and|dan)\s+(?<b>[\p{L}\p{M}\d]{3,})", How)] private static partial Regex FromTo();
    /// <summary>"The total of both months, and how much of that was rent?" Two sums, and the rent is only the second.</summary>
    [GeneratedRegex(@"\b(?:of|in|from)\s+(?:that|it|this|them|these|those|which)\b|\bdaripada\s+(?:itu|nya|jumlah)\b|\bincluding\b|\btermasuk\b", How)] private static partial Regex PartOf();
    [GeneratedRegex(@"\b(?:together|totals?|sum|combined|altogether|in all|jumlah|semua sekali)\b|மொத்த", How)] private static partial Regex Together();
    [GeneratedRegex(@"\b(?:all|everyone|everybody|every|each month|overall|whole|semua|keseluruhan|setiap|share|per ?cent\w*|peratus)\b|%|எல்லா", How)] private static partial Regex Everyone();
    [GeneratedRegex(@"[\p{L}\p{M}]+")] private static partial Regex Letters();
    [GeneratedRegex(@"\b(?:without|exclud(?:ing|e|ed)|except(?:\s+for)?|not\s+(?:including|counting)|(?:do\s+not|don['’]?t)\s+(?:include|count)|other\s+than|apart\s+from|besides|leaving\s+out|(?:tidak|tak)\s+(?:termasuk|kira)|kecuali|tanpa|selain)\s+(?:(?:the|my|dari|daripada)\s+)?(?<w>[\p{L}\p{M}]+(?:(?:\s*,\s*|\s+(?:and|or|dan|atau)\s+)(?:(?:the|my)\s+)?[\p{L}\p{M}]+)*)", How)] private static partial Regex Excluding();
    [GeneratedRegex(@"\bwhat\s+(?:do|does|did|will)\b[^?\n]{1,50}\b(?:get|earn|receive|owe|make|come\s+to)\b|\b(?:totals?|sum|how much|how many|spen[dt]\w*|expen[sc]\w*|costs?|paid|pay|altogether|together|combined|average|amount|budget|belanja\w*|perbelanjaan|jumlah\w*|berapa|kos|bayar\w*|purata|semua sekali)\b|மொத்த|எவ்வளவு|செலவு", How)] private static partial Regex Asks();
    [GeneratedRegex(@"\b(?:difference|per ?cent|half|double|twice|remain\w*|left over|more than|less than|cheaper|dearer|save[ds]?|beza|selisih|peratus|baki|minus|without|except|excluding|tanpa|kecuali)\b|%|\bhow much (?:more|less)\b", How)] private static partial Regex Other();

    /// <summary>He wants a sum or a percent in a file, and what was written holds none of the results. Null when it fits, or when there is nothing to compare.</summary>
    /// <param name="written">The words that were written for this order.</param>
    public static string? NotWritten(string order, string written, IReadOnlyList<ChatLine> lines)
    {
        if (written.Length == 0 || (Wishes.Of(order) & (Wish.Write | Wish.Edit)) == 0) return null;
        var numbers = FactReader.Of(written).Where(f => f.Amount is not null).ToList();
        var percent = Reckoner.Percents(order, Checker.Reads(lines, deeds: false).Where(r => r.Shown).Select(r => (r.From, r.Text))).Concat(Wanted(order) ? Facts(lines, order).Where(f => f.Contains("% ", StringComparison.Ordinal)) : []).ToList();
        var right = percent.Count > 0 ? percent : Wanted(order) ? Facts(lines, order) : [];
        if (right.Count == 0) return null;
        // Of a percent only the result counts, of a sum every number in it.
        var good = right.SelectMany(f => FactReader.Of(percent.Count > 0 ? f[(f.LastIndexOf(" is ", StringComparison.Ordinal) + 4)..] : f)).ToList();
        return numbers.Any(n => good.Any(g => n.StandsIn(g, rounded: true))) ? null
            : $"You wrote \"{PathRules.Cut(written.ReplaceLineEndings(" "))}\", and that is not what he asked for. The PC has worked it out, and these are right: {string.Join(". ", right.Take(12))}. Write the right one into the same file with write_file.";
    }

    /// <summary>Said to the model below what it has read.</summary>
    public static string Hint(IReadOnlyList<string> facts) => facts.Count == 0 ? "" : $"The PC has added up this table, and every one of these is right: {string.Join(". ", facts)}. Take the sum that he asks for from here and add up nothing yourself.";

    /// <summary>He named what is not to be counted, and the answer gives another sum.</summary>
    public static string? Fault(IReadOnlyList<string> facts, string answer)
    {
        // "Together" of some that he names: that one sum has to be in it.
        if (facts.Where(f => f.StartsWith("Only \"", StringComparison.Ordinal) && f.Contains("\" together, ", StringComparison.Ordinal)).ToList() is { Count: > 0 } picked && !(Deeds.Denies(answer) && !FactReader.Of(answer).Any(f => f.Amount is not null)))
        {
            var sum = picked.SelectMany(f => FactReader.Of(f[(f.LastIndexOf(": ", StringComparison.Ordinal) + 2)..])).ToList();
            if (!FactReader.Of(answer).Any(a => a.Amount is not null && sum.Any(r => a.StandsIn(r, rounded: true)))) return $"He asks for these together and for no others. This is right: {string.Join(". ", picked)}. Give that sum.";
        }
        // One thing over several months: that sum, and no other number beside it that stands nowhere in it.
        if (facts.Where(f => f.StartsWith(Theirs, StringComparison.Ordinal)).ToList() is [var one] && !(Deeds.Denies(answer) && !FactReader.Of(answer).Any(f => f.Amount is not null)))
        {
            var (all, sum) = (FactReader.Of(one).Where(f => f.Amount is not null).ToList(), FactReader.Of(one[(one.LastIndexOf("= ", StringComparison.Ordinal) + 2)..]));
            var said = FactReader.Of(answer).Where(f => f.Amount is not null).ToList();
            if (!said.Any(a => sum.Any(r => a.StandsIn(r, rounded: true))) || said.Any(a => !all.Any(r => a.StandsIn(r, rounded: true)))) return $"{one}. Give that sum, and no other one.";
        }
        var without = facts.Where(f => f.Contains(", without \"", StringComparison.Ordinal)).ToList();
        if (without.Count == 0 || Deeds.Denies(answer) && !FactReader.Of(answer).Any(f => f.Amount is not null)) return null;
        var right = without.SelectMany(f => FactReader.Of(f[(f.LastIndexOf(": ", StringComparison.Ordinal) + 2)..])).ToList();
        return FactReader.Of(answer).Any(a => a.Amount is not null && right.Any(r => a.StandsIn(r, rounded: true))) ? null : $"He said what is not to be counted. This is right: {string.Join(". ", without)}. Give that sum.";
    }

    /// <summary>Of all that was added up, what he asked for in so many words.</summary>
    public static IEnumerable<string> Right(IReadOnlyList<string> facts) => facts.Where(f => f.Contains(", without \"", StringComparison.Ordinal) || f.StartsWith(Theirs, StringComparison.Ordinal) || f.StartsWith("Only \"", StringComparison.Ordinal) && f.Contains("\" together, ", StringComparison.Ordinal));
    private const string Theirs = "The sum that he asks for, ";
    private static string Say(decimal d) => Calculator.Number(d);
    private static string Place(Sheet s, string file) => s.Name.Length > 0 ? $"{s.Name}" : file;

    // ------------------------------------------------------------------ reading

    private static readonly char[] Between = [';', '\t', ','];

    private static List<Sheet> Read(string file, string text)
    {
        var all = new List<Sheet>();
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        if (Path.GetExtension(file).Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            var rows = lines.Where(l => l.Trim().Length > 0).ToList();
            if (rows.Count < 2) return all;
            var by = Mark(rows[0]);
            Add("", [.. rows.Select(r => Cells(r, by))]);
            return all;
        }
        var (name, now) = ("", new List<IReadOnlyList<string>>());
        foreach (var l in lines)
        {
            if (SheetName().Match(l) is { Success: true } s) { Add(name, now); (name, now) = (s.Groups["n"].Value, []); continue; }
            if (Row().Match(l) is { Success: true } r) now.Add([.. r.Groups["c"].Value.Split(" | ").Select(c => c.Trim())]);
        }
        Add(name, now);
        return all;

        void Add(string sheet, List<IReadOnlyList<string>> rows)
        {
            if (rows.Count < 2) return;
            // The first row with words and without a number in it says what the columns are.
            var head = rows.Take(6).ToList().FindIndex(r => r.Count(c => c.Length > 0) >= 2 && r.All(c => Number(c) is null));
            var (names, wide) = head < 0 ? ([], [.. rows]) : Tables.Widened(rows[head], [.. rows.Skip(head + 1)]);
            all.Add(new Sheet(sheet, names, wide));
        }
    }

    /// <summary>What stands between the cells of a csv file, by its first row.</summary>
    internal static char Mark(string first) => Between.MaxBy(c => first.Count(x => x == c));
    internal static List<string> Cells(string row, char by)
    {
        var (all, now, quoted) = (new List<string>(), new System.Text.StringBuilder(), false);
        foreach (var c in row) if (c == '"') quoted = !quoted; else if (c == by && !quoted) { all.Add(now.ToString().Trim()); now.Clear(); } else now.Append(c);
        all.Add(now.ToString().Trim());
        return all;
    }

    /// <summary>The columns in which only numbers stand that can be added: no dates, years, telephone numbers or running numbers. A row that is itself a total is left out.</summary>
    private static IEnumerable<Column> Numbers(Sheet s)
    {
        // The one column that says whether it is paid, when every row of it says so.
        var state = Enumerable.Range(0, s.Head.Count).Where(c => StateName().IsMatch(s.Head[c]) && s.Rows.All(r => c >= r.Count || r.Any(x => TotalRow().IsMatch(x)) || r[c].Length == 0 || IsPaid(r[c]) is not null) && s.Rows.Count(r => c < r.Count && r[c].Length > 0) * 2 >= s.Rows.Count).ToList() is [var one] ? one : -1;
        // Pieces and the price of one: what the row comes to is added up, and the prices of single pieces never are.
        var product = s.Head.Count > 0 && s.Head[^1].Contains(" × ", StringComparison.Ordinal) ? Tables.Product([.. s.Head.Take(s.Head.Count - 1)], s.Rows) : null;
        for (var i = 0; i < s.Rows.Max(r => r.Count); i++)
        {
            if (product is { } one_ && i == one_.Price) continue;
            var name = i < s.Head.Count ? s.Head[i] : "";
            if (NoSum().IsMatch(name)) continue;
            var cells = s.Rows.Where(r => i < r.Count && r[i].Length > 0 && !r.Any(c => TotalRow().IsMatch(c))).Select(r => (Amount: Number(r[i]), Row: string.Join(" | ", r.Where((_, n) => n != i)), Paid: state < 0 || state >= r.Count ? null : IsPaid(r[state]))).ToList();
            if (cells.Count == 0 || cells.Any(c => c.Amount is null)) continue;
            // 1, 2, 3 are numbers of rows.
            if (cells.Count > 1 && cells.Select((c, n) => c.Amount == cells[0].Amount + n).All(x => x)) continue;
            yield return new Column(s, name, [.. cells.Select(c => (c.Amount!.Value, c.Row, c.Paid))]);
        }
    }

    /// <summary>"How many days of leave does Hafiz have left?" The list holds what he may take and what he took. The small model found both numbers and gave neither the one nor the other.</summary>
    private static List<string> Over(List<Sheet> sheets, string asked)
    {
        if (!Left_().IsMatch(asked)) return [];
        var all = new List<string>();
        foreach (var s in sheets)
        {
            var have = Enumerable.Range(0, s.Head.Count).Where(c => Had().IsMatch(s.Head[c])).ToList();
            var used = Enumerable.Range(0, s.Head.Count).Where(c => Used().IsMatch(s.Head[c])).ToList();
            // A column that says already what is left needs no sum.
            if (have is not [var h] || used is not [var u] || s.Head.Any(c => Remains().IsMatch(c))) continue;
            var rows = s.Rows.Where(r => r.Count > Math.Max(h, u) && Number(r[h]) is not null && Number(r[u]) is not null).Select(r => (Name: r.FirstOrDefault(c => c.Any(char.IsLetter)) ?? "", Had: Number(r[h])!.Value, Used: Number(r[u])!.Value, Row: string.Join(" | ", r))).Where(r => r.Name.Length > 0).ToList();
            if (rows.Count is 0 or > 60) continue;
            var words = Agent.Telling(asked).ToList();
            var named = rows.Where(r => words.Any(w => w.Length > 2 && Glossary.Whole(w, r.Name) && rows.Count(o => Glossary.Whole(w, o.Name)) == 1)).ToList();
            if (named.Count == 1 && !Everyone().IsMatch(asked)) all.Add($"{Theirs}\"{named[0].Name}\", left: {Say(named[0].Had)} - {Say(named[0].Used)} = {Say(named[0].Had - named[0].Used)}");
            else all.Add($"What is left, for each: {string.Join("; ", (named.Count > 1 ? named : rows).Select(r => $"{r.Name}: {Say(r.Had)} - {Say(r.Used)} = {Say(r.Had - r.Used)}"))}");
        }
        return all;
    }
    [GeneratedRegex(@"\b(?:left|remain\w*|balance|used\s+up|still\s+(?:has|have|take|got)|no\s+more|run\s+out|baki|tinggal|habis|lagi\s+(?:cuti|hari))\b|மீதம்|மீதி|தீர்ந்த", How)] private static partial Regex Left_();
    [GeneratedRegex(@"^\s*(?:annual(?:\s+leave)?|entitle\w*|entitled|allowed|allowance|allocat\w*|quota|total|budget|limit|per\s+year|days?|given|kelayakan|peruntukan|jumlah|had)\s*$", How)] private static partial Regex Had();
    [GeneratedRegex(@"^\s*(?:taken|used|spent|gone|consumed|diambil|digunakan|dipakai|telah\s+(?:diambil|guna))\s*$", How)] private static partial Regex Used();
    [GeneratedRegex(@"\b(?:left|remain\w*|balance|baki)\b", How)] private static partial Regex Remains();

    /// <summary>Is this the name of a column that says whether something is paid?</summary>
    internal static bool SaysIfPaid(string head) => StateName().IsMatch(head);
    internal static bool SpeaksOfOpen(string words) => Open_().IsMatch(words);
    internal static bool SpeaksOfPaid(string words) => Paid_().IsMatch(Open_().Replace(words, " "));
    internal static bool? IsPaid(string cell) => cell.Trim() is "" ? false : NotPaid().IsMatch(cell) ? false : Paid().IsMatch(cell) ? true : null;
    [GeneratedRegex(@"^\s*(?:(?:\p{L}+\s+){0,2}(?:paid|settled|received|dibayar|lunas)|(?:paid|dibayar)\s+(?:for\s+|untuk\s+)?\p{L}+|status|payment|payment status|bayaran|status bayaran|jelas)\s*\??\s*$", How)] private static partial Regex StateName();
    [GeneratedRegex(@"^\s*(?:no|n|x|✗|✘|unpaid|not (?:yet )?paid|open|pending|due|overdue|outstanding|belum(?: (?:di)?bayar| lunas| jelas)?|tidak|tertunggak|இல்லை)\s*$", How)] private static partial Regex NotPaid();
    [GeneratedRegex(@"^\s*(?:yes|y|✓|✔|paid(?: on .+)?|settled|received|done|closed|ya|sudah(?: (?:di)?bayar)?|telah dibayar|dibayar|lunas|jelas|ஆம்)\s*$", How)] private static partial Regex Paid();

    /// <summary>What is paid and what is not, for what he names and in the year that he names. When it is clear which of the two he means, only that one, with its rows.</summary>
    private static List<string> Settled(List<Column> list, string asked, string what, string file)
    {
        var rows = list.SelectMany(c => c.Cells.Select(x => (Sheet: c.Of.Name, x.Amount, x.Row, x.Paid))).ToList();
        if (rows.Count == 0 || rows.Any(r => r.Paid is null)) return [];
        var some = rows;
        // "So far" is not the Greenfield Farm.
        var things = Things(list, asked).Where(t => !Open_().IsMatch(t) && !Paid_().IsMatch(t) && rows.Any(r => Glossary.Whole(t, r.Row) || t.EndsWith('s') && Glossary.Whole(t[..^1], r.Row))).Take(3).ToList();
        if (things.Count > 0) some = [.. some.Where(r => things.All(t => Has(r.Row, t)))];
        if (list.Any(c => Named(c.Of.Name, asked))) some = [.. some.Where(r => Named(r.Sheet, asked))];
        // "This year", "in 2025": by the first date of the row.
        static DateOnly? Day(string row) => FactReader.Of(row).FirstOrDefault(f => f.Whole is not null)?.Whole;
        var years = some.Select(r => Day(r.Row)?.Year).Distinct().ToList();
        if (Year().Match(asked) is { Success: true } y && years.Count > 1) some = [.. some.Where(r => Day(r.Row)?.Year == int.Parse(y.Value, CultureInfo.InvariantCulture))];
        else if (ThisYear().IsMatch(asked) && years.Count > 1) return [];
        if (some.Count == 0) return [];
        var of = things.Count > 0 ? $"for {string.Join(" and ", things.Select(t => $"\"{t}\""))} " : "";
        var (open, paid) = (Open_().IsMatch(asked), Paid_().IsMatch(Open_().Replace(asked, " ")));
        // A month that no sheet is named after, a day, a name that stands nowhere: then it is not wholly clear, and both are given.
        var sure = open != paid && OfMoney().IsMatch(asked) && !Other().IsMatch(asked) && !Word().Matches(asked).Any(w => Watch.Month(w.Value) is not null && !list.Any(c => Named(c.Of.Name, asked)));
        string One(bool wanted)
        {
            var mine = some.Where(r => r.Paid == wanted).ToList();
            return $"{of}{(wanted ? "paid" : "not paid yet")}, {what}: {(mine.Count == 0 ? "nothing, 0" : string.Join(" + ", mine.Take(30).Select(r => Say(r.Amount))) + " = " + Say(mine.Sum(r => r.Amount)))}";
        }
        if (sure && some.Any(r => r.Paid == paid)) return [Theirs + One(paid)];
        return [$"{file}, {One(true)}", $"{file}, {One(false)}"];
    }
    [GeneratedRegex(@"\b(?:open|unpaid|outstanding|owe[sd]?|owing|overdue|(?:not|n['’]t|never)\s+(?:yet\s+)?(?:been\s+)?(?:pay|paid|settled)|(?:still|yet)\s+(?:to\s+(?:be\s+)?pa(?:y|id)|ha(?:s|ve)\s+to\s+pay)|to\s+be\s+paid|hutang|berhutang|belum\s+(?:lagi\s+)?(?:di)?bayar|tertunggak)\b|கடன்|நிலுவை", How)] private static partial Regex Open_();
    [GeneratedRegex(@"\b(?:paid|(?:did|has|have)\b[^.?!\n]{0,40}\bpay|settled|received|sudah\s+(?:di)?bayar|telah\s+(?:di)?bayar|dah\s+bayar)\b", How)] private static partial Regex Paid_();
    [GeneratedRegex(@"\b(?:how much|total|sum|amount|altogether|jumlah|berapa(?!\s+(?:banyak\s+)?(?:bil|invois|orang|kali|hari)))\b|எவ்வளவு|மொத்த", How)] private static partial Regex OfMoney();
    [GeneratedRegex(@"(?<!\d)20[1-4]\d(?!\d)")] private static partial Regex Year();
    [GeneratedRegex(@"\b(?:last|this|next)\s+year\b|\btahun\s+(?:ini|lepas)\b", How)] private static partial Regex ThisYear();

    internal static decimal? Number(string cell)
    {
        var plain = Money().Replace(cell.Trim(), "").Trim();
        var minus = plain.StartsWith('(') && plain.EndsWith(')');
        if (minus) plain = plain[1..^1];
        return plain.Length is > 0 and < 20 && Plain().IsMatch(plain) && decimal.TryParse(plain, NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var d) ? minus ? -d : d : null;
    }

    // ------------------------------------------------------------------ what he names

    private static bool Named(string sheet, string asked) => sheet.Length > 0 && (asked.Contains(sheet, StringComparison.OrdinalIgnoreCase)
        || Word().Matches(sheet).Select(m => Watch.Month(m.Value)).FirstOrDefault(m => m is not null) is { } month && Word().Matches(asked).Any(w => Watch.Month(w.Value) == month));

    /// <summary>Words of his that stand in the rows, in English also when he wrote them in Malay: "sewa" is "rent".</summary>
    private static IEnumerable<string> Things(List<Column> columns, string asked)
    {
        var language = AgentPrompts.Language(asked);
        foreach (var w in Agent.Telling(asked).SelectMany(w => Glossary.English(w, language) is { } english ? [w, english] : new[] { w }).Distinct(StringComparer.OrdinalIgnoreCase))
            if (w.Length >= 3 && Watch.Month(w) is null && columns.Any(c => c.Cells.Any(x => Has(x.Row, w)))) yield return w;
    }
    private static bool Has(string row, string word) => Regex.IsMatch(row, $@"(?<![\p{{L}}\d]){Regex.Escape(word.Length > 4 && word.EndsWith('s') ? word[..^1] : word)}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"^\[sheet (?<n>.+)\]$", How)] private static partial Regex SheetName();
    [GeneratedRegex(@"^\d+: (?<c>.*)$")] private static partial Regex Row();
    [GeneratedRegex(@"^(?:RM|MYR|USD|SGD|EUR|\$|€|£)\s*|\s*(?:RM|MYR|USD|SGD|EUR)$", How)] private static partial Regex Money();
    [GeneratedRegex(@"^-?\d{1,3}(?:,\d{3})+(?:\.\d+)?$|^-?\d+(?:\.\d+)?$")] private static partial Regex Plain();
    [GeneratedRegex(@"^\s*(?:no\.?|#|nr\.?|id|code|kod|year|tahun|month|bulan|day|hari|date|tarikh|phone|tel\w*|telefon|mobile|fax|postcode|poskod|ic|account|akaun|invoice(?: no\.?)?|ref\w*|rujukan|page|row|baris|lot|unit no\.?|serial\w*|percent|%|rate|price per .*|unit price|harga seunit)\s*$", How)] private static partial Regex NoSum();
    [GeneratedRegex(@"^\s*(?:grand |sub-?)?(?:total|sum|jumlah(?: besar)?)\b", How)] private static partial Regex TotalRow();
    [GeneratedRegex(@"\b(?:average|mean|purata|per month|a month|sebulan|monthly)\b", How)] private static partial Regex Average();
    [GeneratedRegex(@"\b(?:whole|full|entire|per|a|one) year\b|\byearly\b|\bannual\w*|\b12 months\b|\bsetahun\b|\btahunan\b", How)] private static partial Regex WholeYear();
    [GeneratedRegex(@"\b(?:big(?:ger|gest)|larg(?:er|est)|highest|most expensive|dearest|top|terbesar|paling (?:besar|mahal|tinggi)|tertinggi)\b", How)] private static partial Regex Biggest();
    [GeneratedRegex(@"\b(?:small(?:er|est)|lowest|cheapest|terkecil|paling (?:kecil|murah|rendah)|terendah)\b", How)] private static partial Regex Smallest();
    [GeneratedRegex(@"(?:together are|, column [^:]*:) (?<n>[\d,]+(?:\.\d+)?)$")] private static partial Regex Sum();
    [GeneratedRegex(@"\p{L}{3,}")] private static partial Regex Word();
}

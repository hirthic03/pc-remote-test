using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace PcRemote.Gateway;

/// <param name="Name">The file, or what was looked at.</param>
/// <param name="Path">Set when it is a file of which more can be read.</param>
/// <param name="Whole">All of it is here.</param>
/// <param name="Line">The step it came from, when it is no file.</param>
internal sealed record Source(string Name, string Text, string? Path = null, bool Whole = true, ChatLine? Line = null);

/// <summary>
/// What the big model gets to read. It can hold only about three pages in its head, and it reads slowly, so code chooses the lines and copies them. It never gets a tool, and never a file as such.
/// </summary>
/// <param name="Sources">All that was read, in full. The answer is compared with this.</param>
/// <param name="Text">The part of it that goes to the big model.</param>
/// <param name="Saw">Said to the owner when it was not everything.</param>
internal sealed record Evidence(IReadOnlyList<Source> Sources, string Text, string? Saw)
{
    /// <summary>What was read for one answer.</summary>
    public static List<Source> Of(IEnumerable<ChatLine> did)
    {
        var all = new List<Source>();
        foreach (var l in did)
        {
            if (l.Data is null || JsonNode.Parse(l.Data) is not JsonObject d || d["result"]?.GetValue<string>() is not { Length: > 0 } text || text.StartsWith("Not done.", StringComparison.Ordinal)) continue;
            if (ToolBook.Find(d["tool"]?.GetValue<string>()) is not { } tool || tool.Level > 0 && tool.Name != "run_script") continue;
            if (tool.Name == "read_file" && d["call"]?["file"]?.ToString() is { } path)
            {
                var name = path.Split('\\', '/')[^1];
                if (all.FindIndex(s => s.Path == path) is >= 0 and var i) all[i] = all[i] with { Text = all[i].Text + "\n" + Body(text) };
                else all.Add(new Source(name, Body(text), path, PartOf(text) is not { Of: > 1 }));
            }
            else all.Add(new Source(l.Text, text, Line: l));
        }
        return all;
    }

    /// <summary>The files that a search found, best first, for when none of them was read in full.</summary>
    public static IReadOnlyList<string> Found(IEnumerable<ChatLine> did) => [.. did.Where(l => l.Data is not null).Select(l => JsonNode.Parse(l.Data!) as JsonObject).OfType<JsonObject>()
        .Where(d => d["tool"]?.GetValue<string>() == "find_text").SelectMany(d => d["items"] as JsonArray ?? []).Select(i => i!.GetValue<string>()).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>"part 2 of 5" out of the first line of a file that was read.</summary>
    public static (int Part, int Of)? PartOf(string result)
    {
        var head = result.Split('\n')[0];
        var at = head.LastIndexOf("), part ", StringComparison.Ordinal);
        if (at < 0) return null;
        var words = head[(at + 8)..].TrimEnd(':').Split(' ');
        return words.Length == 3 && int.TryParse(words[0], CultureInfo.InvariantCulture, out var part) && int.TryParse(words[2], CultureInfo.InvariantCulture, out var of) ? (part, of) : null;
    }

    /// <summary>The text of a file without the line about the file itself, and without the word that it goes on.</summary>
    public static string Body(string result)
    {
        var rows = result.Split('\n').ToList();
        if (rows.Count > 1 && rows[0].EndsWith(':')) rows.RemoveAt(0);
        if (rows.Count > 1 && rows[^1].StartsWith("(Part ", StringComparison.Ordinal) && rows[^1].EndsWith("goes on from here.)", StringComparison.Ordinal)) rows.RemoveAt(rows.Count - 1);
        return string.Join('\n', rows);
    }

    /// <summary>
    /// Everything if it fits. Else the lines that the small model has pointed at, then those that hold the words of the question, each file with its beginning, in their own order.
    /// </summary>
    /// <param name="picked">For each source the numbers of the lines that matter, the most important first. They may be missing.</param>
    public static Evidence Fit(IReadOnlyList<Source> sources, string question, int tokens, IReadOnlyList<IReadOnlyList<int>>? picked = null)
    {
        var rows = sources.Select(s => s.Text.Split('\n').Select(r => r.TrimEnd()).ToList()).ToList();
        string Show(Func<int, int, bool> keep)
        {
            var t = new StringBuilder();
            for (var s = 0; s < sources.Count; s++)
            {
                if (!rows[s].Where((_, i) => keep(s, i)).Any()) continue;
                t.Append(t.Length > 0 ? "\n" : "").Append(CultureInfo.InvariantCulture, $"[{sources[s].Name}]\n");
                var gap = false;
                for (var i = 0; i < rows[s].Count; i++)
                {
                    if (!keep(s, i)) { gap |= rows[s][i].Length > 0; continue; }
                    if (gap) t.Append("…\n");
                    gap = false;
                    if (rows[s][i].Length > 0) t.Append(rows[s][i]).Append('\n');
                }
                if (gap) t.Append("…\n");
            }
            return t.ToString().TrimEnd();
        }
        var all = Show((_, _) => true);
        if (Prompt.Tokens(all) <= tokens) return new Evidence(sources, all, null);

        var language = AgentPrompts.Language(question);
        var words = Agent.Telling(question).SelectMany(w => Glossary.English(w, language) is { } english ? [w, english] : new[] { w }).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var score = new List<(int S, int I, double Points)>();
        for (var s = 0; s < sources.Count; s++)
        {
            var mine = picked is not null && s < picked.Count ? picked[s] : [];
            var rank = new Dictionary<int, int>();
            for (var r = 0; r < mine.Count; r++) rank.TryAdd(mine[r], r);
            for (var i = 0; i < rows[s].Count; i++)
            {
                if (rows[s][i].Length == 0) continue;
                // The beginning says whose paper it is. What stands right above a line that matters is often its heading.
                var points = i < 2 ? 60 : 0.0;
                if (rank.TryGetValue(i, out var place)) points += 100 - place;
                if (rank.ContainsKey(i + 1)) points += 25;
                points += 12 * words.Count(w => rows[s][i].Contains(w.Length > 5 ? w[..Math.Max(4, w.Length - 2)] : w, StringComparison.OrdinalIgnoreCase));
                if (points > 0 && FactReader.Of(rows[s][i]).Count > 0) points += 3;
                // What nothing speaks for comes in its own order, as long as there is room.
                score.Add((s, i, points > 0 ? points : -(i + 1) / (double)rows[s].Count));
            }
        }
        var kept = new HashSet<(int, int)>();
        var room = tokens - sources.Count * 12;
        foreach (var (s, i, _) in score.OrderByDescending(x => x.Points))
        {
            var need = Prompt.Tokens(rows[s][i]) + 1;
            if (need > room) { if (room < 20) break; continue; }
            kept.Add((s, i));
            room -= need;
        }
        // A line longer than all the room, such as a page without breaks: its beginning is better than nothing.
        if (kept.Count == 0) return new Evidence(sources, $"[{sources[0].Name}]\n{sources[0].Text[..Math.Min(sources[0].Text.Length, tokens * 2)]}…", $"It read only the beginning of {sources[0].Name}.");
        var parts = Enumerable.Range(0, sources.Count).Select(s => (sources[s].Name, Kept: kept.Count(k => k.Item1 == s), All: rows[s].Count(r => r.Length > 0))).Where(p => p.Kept < p.All).ToList();
        return new Evidence(sources, Show((s, i) => kept.Contains((s, i))), $"It could not read everything, only {string.Join(" and ", parts.Take(4).Select(p => $"{p.Kept} of {p.All} lines of {p.Name}"))}: the lines that fit your question best.");
    }
}

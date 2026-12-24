using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// A message with several things in it. Code goes through the list, one after the other, each with its own steps, its own checks and its own answer.
/// The AI only ever sees the one thing that is next. So it cannot forget the seventh, and it cannot say that all is done when it is not: what was done is counted here and not told by the AI.
/// </summary>
public sealed partial class Agent
{
    private const string Waiting = "waiting", Now = "doing", Good = "done", Bad = "not done", Half = "partly", Empty_ = "not found";

    private sealed class Part(Order order)
    {
        public Order Order => order;
        public string State = Waiting, Why = "", Answer = "";
        public JsonObject ToJson() => new() { ["n"] = order.N, ["text"] = Short(order.Text), ["state"] = State, ["why"] = Why };
    }
    private static string Short(string s) { var one = s.ReplaceLineEndings(" ").Trim(); return one.Length > 160 ? one[..159] + "…" : one; }

    private async Task<string> ConductAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, Orders orders, CancellationToken stop)
    {
        var parts = orders.All.Select(o => new Part(o)).ToList();
        void Show() => turn.Tell("tasks", "", new JsonArray([.. parts.Select(p => (JsonNode)p.ToJson())]));
        Show();
        var language = AgentPrompts.Language(lines[^1].Text);
        // To the AI it looks like a conversation in which he asks for one thing after the other. The rest of his list is not shown to it, or it runs ahead and does two things at once.
        // Only when the message holds more than the things to do, such as a mail that one of them speaks of, it sees all of it.
        var talk = lines.SkipLast(1).ToList();
        if (lines[^1].Text.Length - orders.All.Sum(o => o.Text.Length) - orders.Limits.Sum(l => l.Length) - 8 * orders.All.Count > 120)
            talk.AddRange([lines[^1], new ChatLine(0, "ai", "I have read all of it. Tell me the things one after the other.", lines[^1].At, null)]);
        else if (orders.Context.Length > 0) talk.AddRange([new ChatLine(0, "you", orders.Context, lines[^1].At, null), new ChatLine(0, "ai", "I see. What shall I do?", lines[^1].At, null)]);
        if (orders.Limits.Count > 0) talk.AddRange([new ChatLine(0, "you", string.Join(" ", orders.Limits), lines[^1].At, null), new ChatLine(0, "ai", "I keep to that.", lines[^1].At, null)]);
        var (trouble, lost, changed) = (new List<string>(), 0, 0);
        var (facts, missing, quotes) = (0, new JsonArray(), new JsonArray());
        foreach (var p in parts)
        {
            stop.ThrowIfCancellationRequested();
            p.State = Now;
            Show();
            var one = turn.Part();
            (one.Brain, one.OnMain, one.Language) = (turn.Brain, turn.OnMain, language);
            var stops = turn.Stopped.Count;
            talk.Add(new ChatLine(0, "you", p.Order.Text, lines[^1].At, null));
            var box = "";
            try
            {
                // "Undo step 3": only the last change can be taken back in words. For an older one there is a button.
                if (UndoStep().Match(p.Order.Text) is { Success: true } back)
                {
                    var n = int.Parse(back.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture);
                    if (n != changed) { (p.State, p.Why) = (Bad, parts.Any(x => x.Order.N == n) && changed > 0 ? $"Only the last change can be taken back in words, and that was number {changed}. For number {n} tap Undo below its step." : "There was nothing to take back."); talk.Add(new ChatLine(0, "ai", p.Why, lines[^1].At, null)); trouble.Add(Short(p.Order.Text)); Show(); continue; }
                    talk[^1] = talk[^1] with { Text = "undo that" };
                    changed = 0;
                }
                box = await OneAsync(one, talk, orders.Limits, trouble, stop);
                (p.State, p.Why) = Result(p.Order, one, box, language, stops);
                lost = 0;
            }
            catch (Exception e) when (e is ModelException or PipeException && !stop.IsCancellationRequested) { (p.State, p.Why) = (one.Steps.Any(Changed) ? Half : Bad, e.Message); lost++; }
            p.Answer = one.Answer.ToString().Trim();
            // Nothing was done, and the AI says something else. Then its words are not passed on, only the reason.
            if (p.State == Bad && !Deeds.Denies(p.Answer)) p.Answer = "";
            turn.Brain = one.Brain ?? turn.Brain;
            if (one.Steps.Any(st => Changed(st) && st.Data["tool"]?.GetValue<string>() != "undo")) changed = p.Order.N;
            if (p.State is Bad or Half or Empty_) trouble.Add(Short(p.Order.Text));
            if (one.Proof is { } proof)
            {
                if (p.State == Good && (proof["told"] ?? proof["deeds"])?.GetValue<string>() is { } note) p.Why = note;
                facts += proof["found"]?.GetValue<int>() ?? 0;
                foreach (var m in proof["missing"]?.AsArray() ?? []) missing.Add(m!.DeepClone());
                foreach (var q in proof["lines"]?.AsArray() ?? []) if (quotes.Count < 12) quotes.Add(q!.DeepClone());
            }
            // The next one may speak of "it". It needs to know what was done, but not whole papers again.
            foreach (var (text, data) in one.Steps) talk.Add(new ChatLine(0, "did", text, default, null, Shorter(data)));
            talk.Add(new ChatLine(0, "ai", p.Answer.Length > 0 ? p.Answer : p.Why, lines[^1].At, null));
            Show();
            turn.Clear();
            turn.Write(Report(parts, language, over: orders.TooMany, whole: false));
            // The AI is gone and does not come back. The others are not tried one by one for hours.
            if (lost >= 2) { foreach (var rest in parts.Where(r => r.State == Waiting)) (rest.State, rest.Why) = (Bad, "The AI on the PC stopped, so this was not begun."); Show(); break; }
        }
        turn.Clear();
        turn.Write(Report(parts, language, orders.TooMany, whole: true));
        turn.Proof = new JsonObject { ["found"] = facts, ["own"] = false, ["missing"] = missing, ["lines"] = quotes, ["tasks"] = new JsonArray([.. parts.Select(p => (JsonNode)p.ToJson())]) };
        Keep(turn);
        return "many";
    }

    /// <summary>What the watcher stopped is kept with the answer.</summary>
    private static void Keep(TurnContext turn)
    {
        if (turn.Stopped.Count > 0) (turn.Proof ??= Proof.Own())["watch"] = new JsonArray([.. turn.Stopped.Select(s => (JsonNode)s)]);
    }

    private static bool Changed((string Text, JsonObject Data) s) => ToolBook.Find(s.Data["tool"]?.GetValue<string>()) is { } t && (t.Level > 0 || t.Name == "undo") && s.Data["result"]?.GetValue<string>() is { } r && !r.StartsWith("Not done", StringComparison.Ordinal) && !r.StartsWith("It is not known", StringComparison.Ordinal);

    /// <summary>What became of one thing. Counted out of what really happened on the PC, never taken from the words of the AI.</summary>
    private static (string State, string Why) Result(Order order, TurnContext one, string box, string? language, int stops)
    {
        var tried = one.Steps.Where(s => ToolBook.Find(s.Data["tool"]?.GetValue<string>()) is { } t && (t.Level > 0 || t.Name == "undo")).ToList();
        if (tried.Count > 0 && tried.All(s => Deeds.ThereAlready(s.Data))) return (Good, "That folder was there already.");
        tried.RemoveAll(s => Deeds.ThereAlready(s.Data));
        var (good, bad) = (tried.Where(Changed).ToList(), tried.Where(s => !Changed(s)).ToList());
        var said = one.Answer.ToString();
        var asked = Wishes.Of(order.Text) & Wish.Change & ~Wish.Script;
        // The AI tried something in a wrong way and then in the right one. Only what stayed undone counts.
        var left = bad.Where(b => !good.Any(g => g.Data["tool"]?.ToString() == b.Data["tool"]?.ToString() || Goal(g) is { } goal && goal == Goal(b))).ToList();
        if (good.Count > 0 && one.Proof?["deeds"]?.GetValue<string>() is { } open && (open.Contains("not finished", StringComparison.Ordinal) || open.StartsWith("Not done: ", StringComparison.Ordinal))) return (Half, open);
        if (good.Count > 0) return left.Count > 0 ? (Half, left[^1].Text) : (Good, "");
        if (left.Count > 0) return (Bad, left[^1].Text);
        // He wanted something done, and nothing was. A question that sounds like a deed ("make a sum") was answered all the same.
        if (box is "change" or "click" or "admin" && asked != Wish.None) return (Bad, one.Stopped.Count > stops ? one.Stopped[^1] : language switch { "Malay" => "Tiada apa yang diubah di PC untuk ini.", "Tamil" => "இதற்காகக் கணினியில் எதுவும் மாற்றப்படவில்லை.", _ => "Nothing was changed on the PC for this." });
        // "I cannot give you that" is no thing done.
        if (box == Shut || Cannot().IsMatch(said)) return (Bad, "");
        // "Nothing is left in Downloads" is an answer: the folder was looked into.
        var looked = one.Steps.Any(s => s.Data["tool"]?.GetValue<string>() == "list_folder" && s.Data["result"]?.GetValue<string>().StartsWith("Folder ", StringComparison.Ordinal) == true);
        return NotFound().IsMatch(said) && !looked ? (Empty_, "") : (Good, "");
    }

    /// <summary>The file that a step was about, by its name alone. "Write notes.txt anew" was refused and "add to notes.txt" was done: then notes.txt has what he wanted.</summary>
    private static string? Goal((string Text, JsonObject Data) s) => (s.Data["call"]?["file"] ?? s.Data["args"]?["file"] ?? s.Data["call"]?["folder"] ?? s.Data["args"]?["folder"]) is JsonValue v && v.TryGetValue<string>(out var path) ? path.TrimEnd('/', '\\').Split('/', '\\')[^1].ToUpperInvariant() : null;

    private static string? Shorter(JsonObject data)
    {
        var d = (JsonObject)data.DeepClone();
        if (d["result"]?.GetValue<string>() is { Length: > 900 } r) d["result"] = r[..900] + "\n(cut here, read it again if you need the rest)";
        return d.ToJsonString();
    }

    private static string Report(IReadOnlyList<Part> parts, string? language, bool over, bool whole)
    {
        var s = new StringBuilder();
        var (all, good, open) = (parts.Count, parts.Count(p => p.State == Good), string.Join(", ", parts.Where(p => p.State is not (Good or Waiting or Now)).Select(p => p.Order.N)));
        if (whole) s.Append("**").Append((language, open.Length == 0) switch
        {
            ("Malay", true) => $"Semua {all} selesai.", ("Malay", _) => $"{good} daripada {all} selesai. Belum selesai: {open}.",
            ("Tamil", true) => $"{all} வேலைகளும் முடிந்தன.", ("Tamil", _) => $"{all} வேலைகளில் {good} முடிந்தன. முடியாதவை: {open}.",
            (_, true) => $"All {all} done.", _ => $"{good} of {all} done. Not done or not whole: {open}.",
        }).Append("**\n\n");
        foreach (var p in parts.Where(p => p.State is not (Waiting or Now)))
        {
            s.Append("**").Append(p.Order.N).Append(". ").Append(Short(p.Order.Text)).Append("** ").Append(p.State switch { Good => "✓", Half => "(partly)", Empty_ => "(not found)", _ => "✗" }).Append('\n');
            if (p.Answer.Length > 0) s.Append(p.Answer).Append('\n');
            // The reason is counted by code. It is said in any case, whatever the AI wrote.
            if (p.Why.Length > 0 && !p.Answer.Contains(p.Why, StringComparison.OrdinalIgnoreCase)) s.Append('(').Append(p.Why.TrimEnd('.')).Append(".)\n");
            s.Append('\n');
        }
        if (over) s.Append($"That were more than {Orders.Most} things. I took the first {Orders.Most}. Please send me the others again.\n");
        return s.ToString().TrimEnd() + "\n";
    }

    [GeneratedRegex(@"^\W*(?:please\s+|then\s+|and\s+)*(?:undo|un-do|take back|batalkan)\s+(?:step|number|no\.?|nr\.?|task|item|point|#|langkah|nombor|perkara)\s*(?<n>\d{1,2})\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex UndoStep();
    [GeneratedRegex(@"\b(?:(?:did|do|could|can) ?n[o']t (?:find|see)|(?:was|were|is|are) not (?:found|there)|not found|no (?:file|files|such|results?)|nothing (?:was )?found|found nothing|tidak (?:dijumpai|ditemui|ada|jumpa)|tak jumpa|tiada)\b|கிடைக்கவில்லை|இல்லை", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex NotFound();
    [GeneratedRegex(@"^\W*(?:(?:i['’]?m\s+|i am\s+)?sorry\b[\s,.]*(?:but\s+)?)?(?:i (?:cannot|can['’]?t|can not|could not|couldn['’]?t|am (?:not able|unable)|won['’]?t|will not)\b|saya tidak (?:boleh|dapat)\b)|^என்னால்[^.\n]{0,80}முடியா", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Cannot();
}

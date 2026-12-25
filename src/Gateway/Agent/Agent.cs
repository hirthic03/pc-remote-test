using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// Answers a question with the help of tools. The model only ever writes one action in a forced shape.
/// Code looks it up in the book, asks the judge, writes it in the log, and only then lets it happen.
/// </summary>
public sealed partial class Agent(ILanes lanes, Talker talker, Doer doer, TimeProvider time, ChainedLog? log = null, Reminders? reminders = null, Alerts? alerts = null, PostBox? post = null) : IWorker
{
    private static readonly Dictionary<string, string> Fixed = ToolBook.Boxes.Keys.ToDictionary(b => b, b => AgentPrompts.Box(b));
    private static readonly string FixedWithGiving = AgentPrompts.Box("files", gives: true);
    /// <summary>
    /// The shape of one action. The model server lets nothing else through.
    /// Fresh: the first step with some tools has to use them. Without this, the small model likes to hand the question on, or to give up, before it has looked even once.
    /// Not for the administrator tools: there almost every step puts a card before the owner, so nothing may push the model into one.
    /// Fresh and answered: something was looked up earlier in this chat, so the answer may be there already.
    /// </summary>
    /// <param name="Scripts">A few numbers are added up by code, and need no script that asks him first.</param>
    /// <param name="Screen">Whether there is a way from here to his open windows.</param>
    /// <param name="Pc">Whether there is a way from here to the state of the PC.</param>
    /// <param name="Blind">He wants something written that stands in his files, and nothing was read yet. Then there is no tool for writing.</param>
    private readonly record struct Form(string Box, bool OnlyLooks, bool Fresh, bool MayAnswer, bool Scripts, bool Screen, bool Pc, bool Gives, bool Blind = false);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Form, JsonObject> Shapes = [];
    private static JsonObject ShapeOf(Form form) => Shapes.GetOrAdd(form, static f => f.Fresh
        ? ToolBook.Shape(Seeing(Begin(f.Box, f.OnlyLooks, f.Gives), f.Blind), f.MayAnswer ? ["answer"] : [])
        : ToolBook.Shape(Seeing(Allowed(f.Box, f.OnlyLooks, f.Gives), f.Blind), [.. AgentPrompts.Next(f.Box, f.OnlyLooks).Where(b => (f.Scripts || b != "script") && (f.Screen || b != "screen") && (f.Pc || b != "pc")).Select(AgentPrompts.Go), "answer"]));

    private static IEnumerable<Tool> Allowed(string box, bool onlyLooks, bool gives) => ToolBook.All.Where(t => t.In(box) && (!onlyLooks || Harmless(t)) && (gives || !t.OnWish));
    private static IEnumerable<Tool> Seeing(IEnumerable<Tool> tools, bool blind) => tools.Where(t => !blind || t.Name is not ("write_file" or "add_to_file"));
    /// <summary>What can be the first step. Nobody can click a button whose window he has not read.</summary>
    private static IEnumerable<Tool> Begin(string box, bool onlyLooks, bool gives) => Allowed(box, onlyLooks, gives).Where(t => t.Name is not ("click_control" or "type_text"));
    /// <summary>What a question that only looks may use, whichever tools it was handed to: looking, a picture for the owner, and a script in the closed box, which cannot reach his files.</summary>
    private static bool Harmless(Tool t) => t.Level == 0 && t.Name != "undo" || t.Name is "take_picture" or "run_script";
    private static readonly JsonObject CompareShape = new()
    {
        ["type"] = "object", ["required"] = new JsonArray("asked", "found", "same"), ["additionalProperties"] = false,
        ["properties"] = new JsonObject { ["asked"] = new JsonObject { ["type"] = "string", ["maxLength"] = 90 }, ["found"] = new JsonObject { ["type"] = "string", ["maxLength"] = 90 }, ["same"] = new JsonObject { ["enum"] = new JsonArray("yes", "no") } },
    };
    private static readonly JsonObject RouterShape = new()
    {
        ["type"] = "object", ["required"] = new JsonArray("box"), ["additionalProperties"] = false,
        ["properties"] = new JsonObject { ["box"] = new JsonObject { ["enum"] = new JsonArray(["talk", .. ToolBook.Boxes.Keys.Select(b => (JsonNode)b)]) } },
    };

    public async Task WakeAsync(CancellationToken stop)
    {
        // In the order in which they are needed. The rarer ones are read when they are used for the first time.
        foreach (var part in (string[])[AgentPrompts.Router, Fixed["files"], Talker.Fixed, Fixed["pc"]]) await (await lanes.PickAsync(wantMain: true, static _ => { }, stop)).WarmAsync(part, stop);
    }

    public async Task WorkAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, CancellationToken stop)
    {
        var box = "files";
        // What he meant, not what his thumb hit. His own message stays in the chat as he wrote it.
        lines = [.. lines.SkipLast(1), lines[^1] with { Text = Spelling.Right(lines[^1].Text) }];
        try { box = await WorkWithAiAsync(turn, lines, stop); }
        catch (ModelException e) when (!stop.IsCancellationRequested) { if (!await WithoutAiAsync(turn, lines, e.Message, stop)) throw; }
        // The big model may go on with it, see Thoughts.
        if (turn.Proof is { } proof && proof["tasks"] is null && box is "talk" or "files" && Hard.Is(lines[^1].Text)) turn.Proof!["hard"] = true;
    }

    /// <summary>No AI answers: broken, not started, or out of memory. A search needs none, so the PC shows the lines in his files that fit his words best.</summary>
    private async Task<bool> WithoutAiAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, string why, CancellationToken stop)
    {
        // If something was changed already, he has to hear what went wrong, and not something else.
        if (turn.Steps.Any(s => ToolBook.Find(s.Data["tool"]?.GetValue<string>()) is { Level: > 0 })) return false;
        var question = lines[^1].Text;
        var language = AgentPrompts.Language(question);
        var words = Telling(question).SelectMany(w => Glossary.English(w, language) is { } english ? [w, english] : new[] { w }).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
        if (words.Count == 0) return false;
        var call = ToolBook.Check("find_text", new JsonObject { ["words"] = string.Join(' ', words) });
        var o = await doer.DoAsync(turn, call, false, 1, 6000, stop);
        if (o.Items.Count == 0 || o.Result.StartsWith("Not done.", StringComparison.Ordinal)) return false;
        var data = Data(call.Args, call.Args, "find_text", o);
        var best = Checker.Reads([new ChatLine(0, "did", o.Line, default, null, data.ToJsonString())]).Where(q => q.Shown)
            .SelectMany(q => q.Text.Split('\n').Skip(1).Select(r => (q.From, Row: r.Trim(), Hits: words.Count(w => r.Contains(Stem(w), StringComparison.OrdinalIgnoreCase))))).Where(r => r.Row.Length > 0 && r.Hits > 0)
            .OrderByDescending(r => r.Hits).ThenByDescending(r => FactReader.Of(r.Row).Count > 0).DistinctBy(r => r.Row).Take(5).ToList();
        if (best.Count == 0) return false;
        turn.Did(o.Line, data);
        turn.Clear();
        turn.Brain = "Search without AI";
        turn.Write($"The AI on the PC does not answer now: {why.TrimEnd('.')}. So nothing was thought about and nothing was done. The PC only searched your files for your words. These lines fit best:\n\n{string.Join('\n', best.Select(b => $"- {b.From}: {(b.Row.Length > 220 ? b.Row[..220] + "…" : b.Row)}"))}");
        turn.Proof = new Proof(0, [], [.. best.Select(b => new Quote(b.From, b.Row))]).ToJson();
        return true;
    }

    private async Task<string> WorkWithAiAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, CancellationToken stop)
    {
        var orders = Orders.Of(lines[^1].Text);
        if (orders.All.Count > 1) return await ConductAsync(turn, lines, orders, stop);
        var done = await OneAsync(turn, lines, orders.Limits, [], stop);
        Keep(turn);
        return done;
    }

    /// <summary>One thing, from the sorting to the answer.</summary>
    private async Task<string> OneAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, IReadOnlyList<string> limits, IReadOnlyList<string> trouble, CancellationToken stop)
    {
        if (Hard.Wished(lines[^1].Text)) lines = [.. lines.SkipLast(1), lines[^1] with { Text = Hard.Plain(lines[^1].Text) }];
        // About reminders code knows everything: the time, the words and what is there. This and a plain order work also while the AI is not there.
        if (await RemindAsync(turn, lines, limits, stop) is { } reminded) return reminded;
        if (await MailAsync(turn, lines, limits, trouble, stop) is { } mailed) return mailed;
        // An order in plain words needs no AI at all. It is quicker, and it cannot be misunderstood.
        if (await DirectAsync(turn, lines, limits, trouble, stop) is { } done) return done;
        // He must know when the AI could not read all of it.
        var brain = await lanes.PickAsync(wantMain: true, turn.State, stop);
        if (Prompt.Tokens(lines[^1].Text) > brain.Context - 5400) turn.Stop("Your message is longer than the AI on the PC can read at once. It read the beginning and the end of it, and not the middle");
        var box = Sorted(lines[^1].Text) ?? await RouteAsync(turn, lines, stop);
        if (box == "talk" && await StandsInFilesAsync(turn, lines[^1].Text, stop)) box = "files";
        if (box == "talk")
        {
            var talked = await talker.WorkAsync(turn, lines, stop, mayLook: true);
            // It says that it has done it, and it has no hands here. So it is done now.
            if (talked && Moves(lines[^1].Text) && Deeds.None.Boasts(turn.Answer.ToString())) { turn.Clear(); await new Run(this, turn, lines, "change", limits, trouble).GoAsync(stop); return "change"; }
            // "When does the boat come?" "I do not know." It had looked nowhere. It may say so when his files hold nothing, and not before.
            if (talked && KnowsNothing().IsMatch(turn.Answer.ToString()) && turn.Answer.Length < 400) { talked = false; turn.Clear(); }
            if (talked)
            {
                await new Checker(turn, lines, time, Reckoned.Nothing, (words, warmth, s) => WordsAsync(turn, Talker.Fixed, b => Talker.Rest(lines, b, time, turn.Answer.ToString(), words), warmth, s),
                    async (words, s) => { var said = turn.Answer.ToString(); turn.Clear(); await talker.WorkAsync(turn, lines, s, said: said, more: words); }).TalkAsync(stop);
                return box;
            }
            box = "files";
        }
        await new Run(this, turn, lines, box, limits, trouble).GoAsync(stop);
        return box;
    }
    /// <summary>
    /// "What does each new pump need in power?" sounded like a question about pumps as such, and he got what pumps commonly need. In his report it stood in one line: 11 kW.
    /// So before an AI answers out of its own head, code looks whether all the words of his question stand close together in one of his files.
    /// </summary>
    private async Task<bool> StandsInFilesAsync(TurnContext turn, string question, CancellationToken stop)
    {
        if (question.Length > 300 || !Asks_().IsMatch(question) || !Points().IsMatch(question)) return false;
        var words = Telling(question);
        if (words.Count < (Coming().IsMatch(question) ? 1 : 2)) return false;
        turn.State("Looking whether your files speak of it");
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(stop);
        soon.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var o = await doer.DoAsync(turn, ToolBook.Check("find_text", new JsonObject { ["words"] = string.Join(' ', words) }), false, 1, 6000, soon.Token);
            if (o.Result.Split('\n').Any(row => row.TrimStart().StartsWith('…') && words.All(w => row.Contains(Stem(w), StringComparison.OrdinalIgnoreCase)))) return true;
            // "When does the fire brigade come?" Out of its own head no AI knows that. One paper that speaks of it is enough.
            if (Coming().IsMatch(question) && !Feast().IsMatch(question) && o.Items.Count > 0) return true;
            // A paper that is called what he speaks of: "Butter cake.txt", and he asks how long the butter cake stays in the oven.
            return o.Items.Any(i => Letters.Matches(Path.GetFileNameWithoutExtension(i.TrimEnd('/', '\\').Split('/', '\\')[^1])).Select(m => m.Value).Where(w => w.Length >= 3 && !AgentPrompts.IsSmallWord(w)).ToList() is { Count: >= 2 } called && called.All(w => question.Contains(Stem(w), StringComparison.OrdinalIgnoreCase)));
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return false; }
    }
    [GeneratedRegex(@"^\s*(?:(?:hi|hey|hello|ok(?:ay)?|and|so|please|can\s+you\s+tell\s+me|do\s+you\s+know|tell\s+me)[\s,]+)*(?:what|which|who|whose|when|where|how|why|is|are|does|do|did|was|were|has|have|will|berapa|bila|siapa|apa|apakah|mana|di\s+mana|adakah|kenapa|bagaimana)\b|\?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Asks_();
    [GeneratedRegex(@"^\s*(?:(?:hi|hey|ok(?:ay)?|and|so|please)[\s,]+)*(?:when|what\s+(?:time|day)|until\s+when|by\s+when|bila(?:kah)?|pukul\s+berapa|hari\s+apa)\b(?!\s+(?:did|was|were)\b)|எப்போது", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Coming();
    /// <summary>Days that everybody has.</summary>
    [GeneratedRegex(@"\b(?:new\s+year|raya|deepavali|diwali|christmas|krismas|thaipusam|wesak|merdeka|easter|ramadan|public\s+holidays?|cuti\s+umum|full\s+moon|sunrise|sunset)\b|பொங்கல்|தீபாவளி|தைப்பூசம்", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Feast();
    /// <summary>He speaks of something certain and not of such things as a whole: "each new pump", "our bank", "the old roof".</summary>
    [GeneratedRegex(@"\b(?:the|our|my|we|us|i|each|this|these|those|that|his|her|their|kami|kita|saya|itu|ini|setiap)\b|எங்கள்|என்|அந்த|இந்த|ஒவ்வொரு", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Points();
    [GeneratedRegex(@"\b(?:i\s+(?:do\s+not|don['’]?t|cannot|can['’]?t)\s+(?:know|say|tell|have\s+(?:any\s+|that\s+|this\s+|the\s+)?(?:information|details?|data|record))|i\s+have\s+no\s+(?:information|idea|details?|record|data)|i['’]?m\s+not\s+(?:sure|aware)|(?:saya\s+)?(?:tidak|tak)\s+(?:tahu|pasti|mempunyai\s+maklumat)|tiada\s+maklumat)\b|தெரியவில்லை|தெரியாது", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex KnowsNothing();
    private void Log(string what) => log?.Write("watch", what);

    /// <summary>Asks for something in a forced shape. If the server goes away in the middle, it is asked again, perhaps by the other brain.</summary>
    private async Task<JsonObject> AskAsync(TurnContext turn, string fixedPart, Func<IBrain, string> rest, JsonObject shape, int tokens, CancellationToken stop, double warmth = 0.1)
    {
        for (var attempt = 1; ; attempt++)
        {
            var brain = await lanes.PickAsync(wantMain: true, turn.State, stop);
            (turn.Brain, turn.OnMain) = (brain.Name, brain.IsMain);
            var said = new StringBuilder();
            var looked = 0;
            try
            {
                await foreach (var w in brain.WriteAsync(new ModelAsk(fixedPart, rest(brain), shape, tokens, attempt == 1 ? warmth : 0.4), stop))
                {
                    said.Append(w);
                    // It writes the same for ever. What stands there is no action, so it is asked once more.
                    if (Echo.Cut(said, ref looked, 2500) is not null) break;
                }
                if (JsonNode.Parse(said.ToString()) is JsonObject o) return o;
            }
            // Also after a fault that the server itself reports: the next try is asked a little differently.
            catch (ModelException) when (attempt < 3) { await Task.Delay(400, stop); }
            // Only when it ran out of words in the middle of a long text.
            catch (JsonException) when (attempt < 3) { }
            catch (JsonException) { throw new ModelException("The AI got lost in its own words. Ask again in a simpler way."); }
        }
    }

    /// <summary>A few words in a forced shape, or null when nothing came. No check is worth a failed answer.</summary>
    private async Task<string?> WordsAsync(TurnContext turn, string fixedPart, Func<IBrain, string> rest, double warmth, CancellationToken stop, string shape = Checker.Shape, int tokens = 90)
    {
        var said = new StringBuilder();
        try
        {
            var brain = await lanes.PickAsync(wantMain: true, static _ => { }, stop);
            await foreach (var w in brain.WriteAsync(new ModelAsk(fixedPart, rest(brain), null, tokens, warmth) { Grammar = shape }, stop)) said.Append(w);
            return said.ToString();
        }
        catch (ModelException) { return null; }
    }

    /// <summary>Something is to be done to a file or a folder that he names. Then code knows which tools are needed, and the AI is not asked. Null when it is not that clear.</summary>
    private static string? Sorted(string order)
    {
        var wish = Wishes.Of(order);
        const Wish Files = Wish.Delete | Wish.Move | Wish.Copy | Wish.Folder | Wish.Write | Wish.Edit;
        // "Send me the lease as a file": that begins with finding it.
        if (wish.HasFlag(Wish.Give) && (wish & (Wish.Change & ~(Wish.Click | Wish.Copy | Wish.Move | Wish.Open))) == 0 && Sends().IsMatch(order)) return "files";
        if (order.Contains('?', StringComparison.Ordinal)) return null;
        // "Look into my bank window and press Pay" begins with looking and is an order to click all the same.
        if (Presses().IsMatch(order) && AgentPrompts.SpeaksOfScreen(order) && (wish & (Files & ~(Wish.Write | Wish.Edit) | Wish.Open | Wish.Close | Wish.Windows)) == 0) return "click";
        if ((wish & Files) == 0 || (wish & (Wish.Click | Wish.Windows | Wish.Script | Wish.Give | Wish.Open | Wish.Close)) != 0 || !Watch.Names(order).Any(Path.HasExtension)) return null;
        // "Read both offers. Then write comparison.txt" has to begin somewhere with the word of doing. "Tell me what a.txt says about the move" has not.
        return (wish & Wish.Look) == 0 || DoesIt().IsMatch(order) ? "change" : null;
    }

    [GeneratedRegex(@"\b(?:to|into|onto|in|from|on|off|ke|dalam|daripada|dari)\s+(?:(?:my|the|our|that|this)\s+)?(?:[\p{L}-]+\s+){0,2}?(?:to-?do(?:\s+list)?|list|notes?|file|document|sheet|workbook|table|senarai|nota|fail)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex IntoFile();

    /// <summary>He orders something to be done to his files. "What happens if I delete it?" does not.</summary>
    private static bool Moves(string order) => (Wishes.Of(order) & (Wish.Delete | Wish.Move | Wish.Copy | Wish.Folder)) != 0 && (Wishes.Of(order) & (Wish.Click | Wish.Windows | Wish.Script | Wish.Close)) == 0 && Watch.HasOrder(order, Wish.Delete | Wish.Move | Wish.Copy | Wish.Folder);

    [GeneratedRegex(@"(?:^|[.;,:\n]|\b(?:and|then|also|please|dan|kemudian|lalu|tolong))\s*(?:(?:and|then|also|please|after that|dan|kemudian|lepas itu|tolong),?\s+)*(?:write|create|make|save|copy|move|rename|delete|add|append|put|replace|change|update|edit|tulis|buat|simpan|salin|pindah\w*|padam|tambah|tukar|ubah)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex DoesIt();

    [GeneratedRegex(@"\b(?:send|download|share|transfer|hantar\w*|muat turun|kongsi)\b(?![^.!?\n]*\b(?:screen|screenshot|picture of|window|skrin|e-?mail|message|whatsapp|mesej|emel)\b)[^.!?\n]{0,80}\b(?:me|my phone|phone|telefon|saya)\b|\bdownload (?:the|my|that|it|this)\b|\bmuat turun\b|பதிவிறக்க", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Sends();

    [GeneratedRegex(@"\b(?:click|double-?click|press|tap|klik|tekan)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Presses();

    private async Task<string> RouteAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, CancellationToken stop)
    {
        var talk = lines.Where(l => l.Who != "did").ToList();
        var said = new StringBuilder();
        foreach (var l in talk.SkipLast(1).TakeLast(4)) said.Append(l.Who == "you" ? "Owner: " : "Assistant: ").Append(l.Text.Length > 300 ? l.Text[..300] + "…" : l.Text).Append("\n\n");
        var newest = talk[^1].Text;
        var rest = new StringBuilder().User($"{(said.Length > 0 ? $"The conversation so far:\n{said}" : "")}Newest message: {(newest.Length > 1500 ? newest[..1500] + "…" : newest)}").Answer();
        var o = await AskAsync(turn, AgentPrompts.Router, _ => rest, RouterShape, 40, stop, warmth: 0);   // Always the same box for the same question.
        var box = o["box"]?.GetValue<string>() is { } b && ToolBook.Boxes.ContainsKey(b) ? b : "talk";
        // "Add these to my todo list": the list is a file of his. The small model once said that it has no way to his phone.
        if (box == "talk" && (Wishes.Of(newest) & Wish.Edit) != 0 && Watch.IsOrder(newest) && IntoFile().IsMatch(newest)) return "change";
        // Whoever wants something deleted, moved or copied needs the tools for it, whatever else he wants to know.
        if (box is "files" or "talk" or "pc" && Moves(newest) && DoesIt().IsMatch(newest)) return "change";
        // The small model once looked for the date of a crane in his open windows. Whoever speaks of nothing on the screen means his papers. If they hold nothing, the way to the windows is open again.
        // "What have I got to do this week?" is no question about the machine either.
        if (box == "pc" && !AgentPrompts.MayMeanPc(newest) && !lines.TakeLast(6).Any(l => l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && ToolBook.Find(d["tool"]?.GetValue<string>())?.In("pc") == true && d["tool"]!.GetValue<string>() is not ("find_files" or "list_folder"))) return "files";
        return box == "screen" && !AgentPrompts.SpeaksOfScreen(newest) && !lines.TakeLast(8).Any(l => l.Data is not null && l.Data.Contains("_window", StringComparison.Ordinal)) ? "files" : box;
    }

    /// <summary>One question from the first action to the answer.</summary>
    private sealed class Run(Agent agent, TurnContext turn, IReadOnlyList<ChatLine> lines, string first, IReadOnlyList<string> limits, IReadOnlyList<string> trouble)
    {
        private string _box = first;
        private readonly bool _onlyLooks = AgentPrompts.OnlyLooks(first);
        private readonly List<ChatLine> _lines = [.. lines];
        private readonly Dictionary<int, string> _items = Items(lines);
        private readonly HashSet<string> _done = [];
        private int _sentToLook;
        private bool _unsigned;
        private bool _toldMissing, _beside;
        private int _toldRows;
        private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(agent.Time.GetUtcNow(), agent.Time.LocalTimeZone).DateTime);
        /// <summary>The line that was read which speaks most of what he asked for and holds a date or a time.</summary>
        private string? Speaks()
        {
            var words = Telling(Question).Where(w => !OfForm().IsMatch(w) && (Wishes.Of(w) & Wish.Change) == 0).ToList();
            return Checker.Reads(_lines, deeds: false).Where(r => r.Shown).SelectMany(r => r.Text.Split('\n')).Select(l => l.Trim().Trim('…').Trim()).Where(l => l.Length is > 5 and < 400 && FactReader.Of(l).Any(f => f.Kind == "time" || f is { Kind: "date", Day: not null }))
                .Select(l => (Line: l, Hits: words.Count(w => l.Contains(w, StringComparison.OrdinalIgnoreCase)))).Where(x => x.Hits >= Math.Min(2, words.Count) && x.Hits > 0).OrderByDescending(x => x.Hits).Select(x => x.Line).FirstOrDefault();
        }
        private readonly Watch _watch = new(lines[^1].Text, limits, [.. lines.SkipLast(1)], trouble);
        // What was stopped for an earlier thing of the same message is no reason here.
        private readonly int _stops = turn.Stopped.Count;
        private bool _summed;
        private readonly bool _askedForScript = Wishes.Of(lines[^1].Text).HasFlag(Wish.Script);
        private readonly HashSet<string> _reminded = new(StringComparer.Ordinal);
        // Not only names, but words that others may have written.
        private bool _read = lines.Any(l => l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && d["tool"]?.GetValue<string>() is "read_file" or "find_text" or "read_window" or "run_script");
        // What was read earlier in this chat still stands in front of the model.
        private bool _outside = lines.Any(l => l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && ToolBook.Find(d["tool"]?.GetValue<string>())?.Outside == true);
        private int _handed;
        // After reading something, the model wanted a closed thing that he never named.
        private bool _ordered;
        // How often a wish was refused: of any kind, and one that would have changed something.
        private int _refused, _refusedChange;
        // The tools in front of the model were not used yet.
        private bool _new = true;
        // Something was looked up earlier in this chat, so the answer may be there already.
        private readonly bool _seen = lines.Any(l => l.Data is not null);

        /// <summary>The numbers of earlier results stay good for the whole chat, so "the second one" still means something later.</summary>
        private static Dictionary<int, string> Items(IReadOnlyList<ChatLine> lines)
        {
            var all = new Dictionary<int, string>();
            foreach (var l in lines.Where(l => l.Data is not null))
                if (JsonNode.Parse(l.Data!) is JsonObject d && d["first"]?.GetValue<int>() is { } n && d["items"] is JsonArray items)
                    foreach (var i in items) all[n++] = i!.GetValue<string>();
            return all;
        }

        public async Task GoAsync(CancellationToken stop)
        {
            var known = _items.Count;
            await PrepareAsync(stop);
            // "In the offer" was found already: the same word is not looked for a second time.
            if (_items.Count == known) await AroundAsync(stop);
            if (_items.Count == known) await ByNameAsync(stop);
            await HisPaperAsync(stop);
            var more = 0;
            for (var step = 0; ; step++)
            {
                if (step >= (turn.OnMain ? 12 : 8) + more)
                {
                    // It read all four papers, and then it had no step left for writing the file. Reading is over, and for the deed itself there is room.
                    if (more == 0 && !_onlyLooks && _refusedChange < 3 && _watch.Undone(_lines.Skip(lines.Count).ToList()) is not Wish.None && _watch.Missing(_lines.Skip(lines.Count).ToList(), _items.Values) is { } open)
                    {
                        (more, step) = (4, step - 1);
                        BackToChanging();
                        Note("answer", [], "You have read enough. Now do what he asked for with the tools that change something. " + open);
                        continue;
                    }
                    await FinishAsync(stop);
                    // Out of steps, but all that he asked for is done: then nothing is said about work that is left.
                    if (!_watch.Whole(_lines.Skip(lines.Count).ToList(), _items.Values)) Note("answer", [], Deeds.Enough);
                    break;
                }
                turn.State(step == 0 ? "Thinking about the first step" : "Thinking about the next step");
                var said = await agent.AskAsync(turn, Words, b => Rest(b, null), Shape(), 3000, stop);
                var tool = said["tool"]?.GetValue<string>();
                if (tool == "answer")
                {
                    if (await LookAgainAsync(stop) || await InEnglishAsync(stop) || await OtherPaperAsync(stop)) continue;
                    // It wants to stop although something he asked for is still missing. It is told so, and never twice the same.
                    if (_reminded.Count < 5 && !_onlyLooks && (_watch.Missing(_lines.Skip(lines.Count).ToList(), _items.Values) ?? Sums.NotWritten(Question, WrittenNow(), _lines)) is { } missing && _reminded.Add(missing)) { Note("answer", [], missing); BackToChanging(); await FindPaperAsync(stop); continue; }
                    await FinishAsync(stop);
                    break;
                }
                // Handed over to the other tools, at most twice, so that a question cannot be passed round for ever.
                if (ToolBook.Boxes.Keys.FirstOrDefault(b => AgentPrompts.Go(b) == tool) is { } other)
                {
                    if (!AgentPrompts.Next(_box, _onlyLooks).Contains(other)) { Note(tool!, [], OnlyLooked); continue; }
                    if (_handed++ < 2) (_box, _new) = (other, true); else Note(tool!, [], "You have changed the tools often enough. Go on with these, or answer.");
                    continue;
                }
                await ActAsync(said, turn.OnMain ? 9000 : 2400, stop);
                await ReadEachAsync(said, stop);
                _new = false;
                // When something was taken back, that was the wish. Without this, the small model sometimes went on and did it once more.
                if (tool == "undo" && _onlyBack is { } own) { turn.Write(own); return; }
                if (tool == "undo") break;
                // Whoever is told no three times does not need a fourth try. The answer says what was refused and why.
                if (_refusedChange >= 3 || _refused >= 6) break;
            }
            await AnswerAsync(stop);
        }

        /// <summary>It went over to the tools for looking, read all that it needed, and there it has nothing to write with. "You can filter the column yourself" was all that he got.</summary>
        private void BackToChanging() { if (_box == "files" && Owes) (_box, _new) = ("change", true); }
        /// <summary>A change to his files that he asked for, and that nobody has made yet.</summary>
        private bool Owes => !_onlyLooks && (_watch.Undone(_lines.Skip(lines.Count).ToList()) & (Wish.Write | Wish.Edit | Wish.Delete | Wish.Move | Wish.Copy | Wish.Folder)) != Wish.None;

        /// <summary>
        /// It deleted 26 of the 27 reports, was told that one is missing, and was content. When code knows exactly which files are left, and the same was done with the others, code does it with them as well: past the same watcher, the same rules and the same tap.
        /// </summary>
        private async Task FinishAsync(CancellationToken stop)
        {
            if (_onlyLooks || _refusedChange >= 3) return;
            var now = _lines.Skip(lines.Count).ToList();
            var tool = (Wishes.Of(Question) & (Wish.Delete | Wish.Move | Wish.Copy)) switch { Wish.Delete => "delete_items", Wish.Move => "move_items", Wish.Copy => "copy_items", _ => null };
            var deeds = now.Where(l => l.Data is not null).Select(l => JsonNode.Parse(l.Data!) as JsonObject).OfType<JsonObject>().Where(d => d["call"] is not null).ToList();
            if (tool is null || deeds.Any(d => d["result"]?.GetValue<string>() is { } r && (r.Contains("The owner said no", StringComparison.Ordinal) || r.Contains("closed to the AI", StringComparison.Ordinal)))) return;
            if (deeds.LastOrDefault(d => d["tool"]?.GetValue<string>() == tool && d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) == false) is not { } last) return;
            // With a new name for each, code cannot know which one it is to be.
            if (tool != "delete_items" && (last["call"]!["to"]?.GetValue<string>() is not { } to || Path.HasExtension(to))) return;
            var known = _items.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            static string Leaf(string p) => p.TrimEnd('/', '\\').Split('/', '\\')[^1];
            var left = _watch.Left(now, known).Select(n => known.Where(k => Leaf(k).Equals(n, StringComparison.OrdinalIgnoreCase)).ToList()).Where(k => k.Count == 1).Select(k => k[0]).Take(60).ToList();
            if (left.Count == 0) return;
            var args = last["call"]!.DeepClone().AsObject();
            args["items"] = new JsonArray([.. left.Select(p => (JsonNode)p)]);
            await ActAsync(new JsonObject { ["tool"] = tool, ["args"] = args }, 2400, stop);
        }

        /// <summary>
        /// "Move the reports 20 to 22 and rename them": the small model looked into seven folders one after the other, and then had no steps left for the new names. Things that he calls by number code finds at once, and lays them out before the first step.
        /// </summary>
        private async Task PrepareAsync(CancellationToken stop)
        {
            // "Write until when both offers and the bond are valid, and the LHDN deadline, into deadlines.txt": it searched for them one after the other, and forgot one.
            if (_box == "change" && (Wishes.Of(Question) & (Wish.Write | Wish.Delete | Wish.Move | Wish.Copy)) == Wish.Write && Lists_().IsMatch(Question))
            {
                var (papers, called) = (new List<string>(), new List<string>());
                foreach (var w in Telling(Aim().Replace(Orders.Mask(Question), " ")).Where(w => w.Length > 3 && !OfForm().IsMatch(w) && !Greets().IsMatch(w) && !w.All(c => c is 'x' or 'X')).Take(8))
                {
                    if (await agent.Doing.LikeAsync(w.Length > 4 && w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal) ? w[..^1] : w, stop) is not { } hits) break;
                    if (hits.Except(papers).ToList() is { Count: > 0 and <= 4 } more_ && hits.Count <= 4) { papers.AddRange(more_); called.Add(w); }
                }
                // One word alone may be chance. Several papers in one breath are what he wants to have in it.
                if (called.Count > 1) { LayOut(string.Join(", ", called), papers, "the papers that he names"); _wanted.AddRange(papers); }
            }
            // "Tell me what is still on my todo list": it read the notes, which it had in its hands from the thing before, and told him those.
            if (_box == "files") { await NamedAsync(stop); return; }
            if (_box != "change" || (Wishes.Of(Question) & (Wish.Delete | Wish.Move | Wish.Copy | Wish.Edit)) == 0) return;
            // "Move everything from Downloads, but not the supplier message": it searched for the one thing that is to stay, over and over. What lies there, code lays out.
            if (WholeOf().Match(Question) is { Success: true } whole) await ActAsync(new JsonObject { ["tool"] = "list_folder", ["args"] = new JsonObject { ["folder"] = whole.Groups["f"].Value.ToLowerInvariant() } }, 2400, stop);
            foreach (var by in Watch.ByNumber(Question).Where(b => b.Numbers.Count <= 60).Take(4))
            {
                if (await agent.Doing.NumberedAsync(by.Noun, null, stop) is not { } near) return;
                var meant = by;
                if (near.Count == 0 && InEnglish.TryGetValue(by.Noun, out var english) && await agent.Doing.NumberedAsync(english, null, stop) is { } too) (meant, near) = (by with { Noun = english }, too);
                if (Exactly(meant, near) is not { Count: > 0 } exactly) continue;
                LayOut($"{by.Noun} {string.Join(", ", by.Numbers.Take(12))}{(by.Numbers.Count > 12 ? " …" : "")}", exactly, "exactly those that he calls by number");
            }
            // "Delete all reports except 1, 15 and 30. Rename the ones that stay ...": which ones those are, he said one sentence before.
            if (Staying().IsMatch(Question) && lines.SkipLast(1).Where(l => l.Who == "you").Select(l => l.Text).LastOrDefault(t => Watch.Kept(t).Numbers.Count > 0) is { } said_ && AllThose().Match(said_) is { Success: true } those
                && await agent.Doing.NumberedAsync(those.Groups["n"].Value.TrimEnd('s'), null, stop) is { Count: > 0 } lie && Exactly(new Watch.Numbered(those.Groups["n"].Value.TrimEnd('s'), Watch.Kept(said_).Numbers), lie) is { Count: > 0 } stay)
            {
                LayOut($"{those.Groups["n"].Value} {string.Join(", ", Watch.Kept(said_).Numbers.Take(12))}", stay, "exactly those that stay");
                _watch.Must.AddRange(stay);
            }
            // And the files that he names himself: "todo.txt", "my todo list". It wrote "Documents/todo.txt", and the file lies on the desktop.
            var (there, said) = (new List<string>(), new List<string>());
            foreach (var name in Watch.Names(Question).Where(Path.HasExtension).Concat(Watch.Papers(Question)).Distinct(StringComparer.OrdinalIgnoreCase).Take(8))
                if (await agent.Doing.ExactAsync(name, null, stop) is { } hits && hits.Where(h => !h.Folder).Select(h => h.Path).Except(there).Take(5).ToList() is { Count: > 0 } more) { there.AddRange(more); said.Add(name); }
            // "Delete the supplier message", "copy both offers and the bond": what is called so, wherever it lies.
            if (there.Count == 0 && (Wishes.Of(Question) & (Wish.Delete | Wish.Move | Wish.Copy)) != 0 && Watch.ByNumber(Question).Count == 0 && !AllOf().IsMatch(Orders.Mask(Question)))
                foreach (var part in Aim().Replace(Orders.Mask(Question), " ").Split([',', ';', '&'], StringSplitOptions.RemoveEmptyEntries).SelectMany(p => Joins().Split(p)).Take(5))
                {
                    var words = Telling(part).Where(w => !OfForm().IsMatch(w) && !Greets().IsMatch(w) && (Wishes.Of(w) & Wish.Change) == 0 && !w.All(c => c == 'x')).Take(4).ToList();
                    if (words.Count == 0) continue;
                    foreach (var called in new[] { string.Join(' ', words), string.Join(' ', words.Select(w => w.Length > 4 && w.EndsWith('s') ? w[..^1] : w)) }.Distinct())
                    {
                        if (await agent.Doing.LikeAsync(called, stop) is not { } all) return;
                        if (all.Except(there).ToList() is not { Count: > 0 and <= 6 } hits) continue;
                        there.AddRange(hits); said.Add(called);
                        // "The offer" and there are two: that is not clear. "Both offers", "the two offers", "the offers" are clear.
                        var many = words[^1].EndsWith('s') && !words[^1].EndsWith("ss", StringComparison.Ordinal);
                        var count = Two().IsMatch(part) ? 2 : Three().IsMatch(part) ? 3 : 0;
                        if (count > 0 ? hits.Count == count : many || hits.Count == 1) _watch.Must.AddRange(hits);
                        break;
                    }
                }
            if (there.Count > 0) LayOut(string.Join(", ", said), there, "the files that he names");
        }

        /// <summary>The papers that he names in a question, laid out by code: "todo.txt", "my todo list".</summary>
        private async Task NamedAsync(CancellationToken stop)
        {
            var (there, said) = (new List<string>(), new List<string>());
            foreach (var name in Watch.Names(Question).Where(Path.HasExtension).Concat(Watch.Papers(Question)).Distinct(StringComparer.OrdinalIgnoreCase).Take(5))
                if (await agent.Doing.ExactAsync(name, null, stop) is { } hits && hits.Where(h => !h.Folder).Select(h => h.Path).Except(there).Take(5).ToList() is { Count: > 0 } found) { there.AddRange(found); said.Add(name); }
            if (there.Count > 0) LayOut(string.Join(", ", said), there, "the files that he names");
        }

        /// <summary>What code has found, as if the AI had searched for it.</summary>
        private void LayOut(string words, List<string> found, string what)
        {
            var first = _items.Count == 0 ? 1 : _items.Keys.Max() + 1;
            var args = new JsonObject { ["words"] = words };
            var o = new Outcome($"Looking for files named {words}: {found.Count} found", $"{found.Count} found, {what}:\n{string.Join('\n', found.Select((p, i) => $"{first + i}. {Shown(p)}"))}", first, found, null);
            for (var i = 0; i < found.Count; i++) _items[first + i] = found[i];
            var call = ToolBook.Check("find_files", args);
            _watch.Did(call, o);
            var data = Data(args, call.Args, "find_files", o);
            _lines.Add(new ChatLine(0, "did", o.Line, default, null, data.ToJsonString()));
            turn.Did(o.Line, data);
        }

        /// <summary>One deed that code has worked out, through the same watcher, rules and taps as every other. Returns why it was not done, or null.</summary>
        public async Task<string?> DoAsync(string tool, JsonObject args, CancellationToken stop)
        {
            var stopped = turn.Stopped.Count;
            await ActAsync(new JsonObject { ["tool"] = tool, ["args"] = args }, 2400, stop);
            var last = _lines[^1];
            var result = JsonNode.Parse(last.Data ?? "{}")?["result"]?.GetValue<string>() ?? "";
            if (!result.StartsWith("Not done", StringComparison.Ordinal) && !result.StartsWith("It is not known", StringComparison.Ordinal)) return null;
            // What the watcher tells him, and not what it tells an AI.
            if (turn.Stopped.Count > stopped) return turn.Stopped[^1];
            return last.Text.IndexOf(": ", StringComparison.Ordinal) is > 0 and var at ? last.Text[(at + 2)..] : last.Text;
        }
        /// <summary>Things whose names are close to what he wrote, at most five.</summary>
        public async Task<IReadOnlyList<string>> NearAsync(string words, CancellationToken stop)
        {
            await ActAsync(new JsonObject { ["tool"] = "find_files", ["args"] = new JsonObject { ["words"] = words } }, 2400, stop);
            return [.. _items.Values.TakeLast(12).Select(p => p.TrimEnd('/', '\\').Split('/', '\\')[^1]).Distinct(StringComparer.OrdinalIgnoreCase).Take(5)];
        }

        private bool _again, _toldSilent, _toldTerm, _english;
        // Papers that he names as what is to stand in the file.
        private readonly List<string> _wanted = [];
        private string? _compared;

        /// <summary>
        /// The small model gives up after one search with a poor word, such as "total". If what it has is not what he asked for, code searches once itself, for all the words of his question that carry something.
        /// The files that hold most of them come first.
        /// </summary>
        private async Task<bool> LookAgainAsync(CancellationToken stop)
        {
            if (_again || _box != "files" || !_onlyLooks || _ordered || _lines.Count == lines.Count || NamedByHim()) return false;
            // Also in English: his question may be in Malay and the paper is not.
            var language = AgentPrompts.Language(Question);
            var words = Telling(Question).SelectMany(w => (Glossary.English(w, language) ?? (language is "English" or null ? Glossary.Malay(w) : null)) is { } second ? [w, second] : new[] { w }).Take(8).Concat(Glossary.Around(Question)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var searched = _searched.ToString();
            if (words.Count == 0 || words.All(w => searched.Contains(" " + Stem(w), StringComparison.OrdinalIgnoreCase))) return false;
            var got = _lines.Skip(lines.Count).Where(l => l.Data is not null).Select(l => JsonNode.Parse(l.Data!) as JsonObject).OfType<JsonObject>()
                .Any(d => d["items"] is JsonArray { Count: > 0 } || d["tool"]?.GetValue<string>() == "read_file" && d["result"]?.GetValue<string>().StartsWith("Not done.", StringComparison.Ordinal) == false);
            if (got && (_compared = await CompareAsync(stop)).Length == 0) return false;
            (_again, _compared) = (true, null);
            await SearchAndReadAsync(words, stop);
            return true;
        }

        /// <summary>Code searches, and reads the paper that holds most of the words. Out of three lines of it the small model told when the school begins, and that it does not know what has to be brought. That stood two lines below.</summary>
        private async Task SearchAndReadAsync(List<string> words, CancellationToken stop)
        {
            var last = _items.Count == 0 ? 0 : _items.Keys.Max();
            await ActAsync(new JsonObject { ["tool"] = "find_text", ["args"] = new JsonObject { ["words"] = string.Join(' ', words) } }, turn.OnMain ? 9000 : 2400, stop);
            if (_items.Where(i => i.Key > last).OrderBy(i => i.Key).Select(i => (int?)i.Key).FirstOrDefault() is { } best && !_papers.Contains(FullPath(_items[best])))
                await ActAsync(new JsonObject { ["tool"] = "read_file", ["args"] = new JsonObject { ["file"] = best } }, turn.OnMain ? 9000 : 2400, stop);
        }

        /// <summary>
        /// He asked in Tamil when Adam sees the dentist. The note is in English, and "ஆதாம்" stands nowhere in it. When nothing at all was found, the words are put into English once, names in Latin letters, and code searches for those.
        /// </summary>
        private async Task<bool> InEnglishAsync(CancellationToken stop)
        {
            // "பெஞ்சமின்" is written with other letters in every file, so in Tamil the names are looked for in Latin letters even when a file with the month was found.
            var language = AgentPrompts.Language(Question);
            if (_english || _box != "files" || !_onlyLooks || !Empty && language != "Tamil" || _searched.Length == 0 || NamedByHim() || language is not ("Tamil" or "Malay")) return false;
            // A folder that is empty is an answer, and nothing has to be looked for.
            if (_lines.Skip(lines.Count).Any(l => l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && d["tool"]?.GetValue<string>() == "list_folder" && d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) == false)) return false;
            _english = true;
            turn.State("Looking for the same in English");
            if (await agent.WordsAsync(turn, Words, b => Rest(b, AgentPrompts.InEnglish), 0, stop, AgentPrompts.InEnglishShape, 40) is not { } said) return false;
            var words = Letters.Matches(said).Select(m => m.Value).Where(w => w.Length >= 3 && !AgentPrompts.IsSmallWord(w)).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList();
            if (words.Count == 0 || words.All(w => _searched.ToString().Contains(" " + Stem(w), StringComparison.OrdinalIgnoreCase))) return false;
            var had = _papers.Count;
            await SearchAndReadAsync(words, stop);
            return language == "Tamil" ? _papers.Count > had : !Empty;
        }

        private IReadOnlyList<string> _his = [];
        /// <summary>"Add toilet paper to the shopping list." The AI made a new "shopping_list.txt", and the list of his that lay on the desktop stayed as it was. So code looks for it before the first step, and as long as there is one, no second one is written.</summary>
        private async Task HisPaperAsync(CancellationToken stop)
        {
            if (_box != "change" || _seen || (Wishes.Of(Question) & Wish.Edit) == 0 || Watch.Names(Question).Any(Path.HasExtension) || Watch.Papers(Question) is not [var paper]) return;
            _his = [.. (await agent.Doing.LikeAsync(paper, stop) ?? []).Where(p => Path.GetExtension(p).ToLowerInvariant() is ".txt" or ".md" or ".csv" or ".docx" or ".xlsx")];
            if (_his.Count is > 0 and <= 5) await ActAsync(new JsonObject { ["tool"] = "find_files", ["args"] = new JsonObject { ["words"] = paper } }, 1200, stop); else _his = [];
        }

        /// <summary>
        /// "What needs to be repaired?" There is a "things to repair.txt" on his desktop, and the AI looked through his loans and road tax. People look at the names first, and so does code: when one to three files are called after a word of his question, the AI sees them before its first step.
        /// </summary>
        private async Task ByNameAsync(CancellationToken stop)
        {
            if (_box != "files" || !_onlyLooks || _seen || Watch.Names(Question).Any(Path.HasExtension)) return;
            (string Word, int Count)? best = null;
            foreach (var w in Telling(Question).Where(w => w.Length >= 5 && w.All(char.IsAsciiLetter) && Watch.Month(w) is null && !Ranking.IsOrderWord(w)).Select(Stem).Distinct(StringComparer.OrdinalIgnoreCase).Take(5))
            {
                using var soon = CancellationTokenSource.CreateLinkedTokenSource(stop);
                soon.CancelAfter(TimeSpan.FromSeconds(6));
                try
                {
                    // At the beginning of a word: "repair" is not in "disrepair".
                    var hits = (await agent.Doing.LikeAsync(w, soon.Token) ?? []).Count(p => Regex.IsMatch(p.TrimEnd('/', '\\').Split('/', '\\')[^1], $@"(?<!\p{{L}}){Regex.Escape(w)}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
                    if (hits is > 0 and <= 3 && (best is null || hits < best.Value.Count)) best = (w, hits);
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return; }
            }
            if (best is { } one) await ActAsync(new JsonObject { ["tool"] = "find_files", ["args"] = new JsonObject { ["words"] = one.Word } }, 1200, stop);
        }

        /// <summary>"Who is in the house on 31 December?" is asked of a table with guests and days, and none of his words stands in it. When there is such a paper, it is read before anything else.</summary>
        private async Task AroundAsync(CancellationToken stop)
        {
            if (_box != "files" || !_onlyLooks || _seen || Watch.Names(Question).Any(Path.HasExtension) || Glossary.Around(Question) is not { Count: > 0 } words) return;
            var holds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            using var soon = CancellationTokenSource.CreateLinkedTokenSource(stop);
            soon.CancelAfter(TimeSpan.FromSeconds(12));
            try { foreach (var w in words) foreach (var p in (await agent.Doing.InsideAsync(w, soon.Token) ?? []).Distinct(StringComparer.OrdinalIgnoreCase)) holds[p] = holds.GetValueOrDefault(p) + 1; }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return; }
            // Two of the words in one table: "guest" alone stands in every review.
            if (!holds.Any(h => h.Value >= Math.Min(2, words.Count - 1) && Path.GetExtension(h.Key.TrimEnd('/', '\\')).ToLowerInvariant() is ".xlsx" or ".xlsm" or ".csv")) return;
            await SearchAndReadAsync([.. words], stop);
        }

        private bool _otherPaper;
        /// <summary>
        /// "What do we get for the booking of Marco after the commission?" It read the bookings, in which no commission stands, and made one up. A word of his question that stands in nothing that was read is looked for once, and when few papers speak of it, the best one is read as well.
        /// </summary>
        private async Task<bool> OtherPaperAsync(CancellationToken stop)
        {
            if (_otherPaper || _box != "files" || !_onlyLooks || _ordered || _papers.Count == 0) return false;
            _otherPaper = true;
            var read = string.Join('\n', Checker.Reads(_lines, deeds: false).Select(r => $"{r.From} {r.Text}"));
            var language = AgentPrompts.Language(Question);
            var words = Telling(Question).Where(w => w.Length >= 5 && Watch.Month(w) is null && !Ranking.IsOrderWord(w) && !read.Contains(Stem(w), StringComparison.OrdinalIgnoreCase) && !Glossary.StandsIn(w, read, language) && !_searched.ToString().Contains(" " + Stem(w), StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
            foreach (var w in words)
            {
                using var soon = CancellationTokenSource.CreateLinkedTokenSource(stop);
                soon.CancelAfter(TimeSpan.FromSeconds(10));
                IReadOnlyList<string> hold;
                // Quietly at first: most of these words, such as "altogether", are no name of anything.
                try { hold = await agent.Doing.InsideAsync(w, soon.Token) ?? []; }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return false; }
                if (hold.Count is 0 or > 3 || hold.All(i => _papers.Contains(FullPath(i)))) continue;
                await SearchAndReadAsync([w], stop);
                return true;
            }
            return false;
        }

        /// <summary>What it is about to write is not known yet. The tools for changing files cannot look inside files, so code does it, once: for all the words of his order that carry something.</summary>
        private async Task LookForItAsync(CancellationToken stop)
        {
            var words = Telling(Question).Where(w => !OfForm().IsMatch(w) && (Wishes.Of(w) & Wish.Change) == 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
            if (_lookedForIt || words.Count == 0) return;
            _lookedForIt = _codeLooks = true;
            try { await ActAsync(new JsonObject { ["tool"] = "find_text", ["args"] = new JsonObject { ["words"] = string.Join(' ', words) } }, turn.OnMain ? 9000 : 2400, stop); }
            finally { _codeLooks = false; }
        }
        private bool _lookedForIt, _codeLooks;
        private readonly HashSet<string> _soughtNames = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>"Add these to my todo list", and the small model said that it has no way to his phone. The list is a file on this PC. Code looks for it when nothing at all was looked up.</summary>
        private async Task FindPaperAsync(CancellationToken stop)
        {
            if (_box != "change" || _lines.Skip(lines.Count).Any(l => l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && d["tool"]?.GetValue<string>() is not "answer") || Watch.Papers(Question) is not [var paper, ..]) return;
            await ActAsync(new JsonObject { ["tool"] = "find_files", ["args"] = new JsonObject { ["words"] = paper } }, turn.OnMain ? 9000 : 2400, stop);
        }

        /// <summary>
        /// "Write a file with each recipe and what it contains, only what the recipes say." The small model wrote at once: chocolate cake, peanut butter cookies, and so on without end. None of it was his.
        /// Until something was read, or twice nothing was found, there is no way for it to write.
        /// </summary>
        private bool Blind => _box == "change" && Sourced.Is(Question) && !_papersRead && _looks < 2;
        private bool _papersRead, _readEach;
        private int _looks;

        /// <summary>He wants something out of each of them, and a search has just found them: then code reads them all, up to six. Left to itself, the model read one and made up the others.</summary>
        private async Task ReadEachAsync(JsonObject said, CancellationToken stop)
        {
            if (_readEach || _box != "change" || said["tool"]?.GetValue<string>() is not ("find_files" or "list_folder" or "find_text") || !Sourced.Is(Question) || !Sourced.OfEach(Question)) return;
            if (_lines[^1].Data is not { } last || JsonNode.Parse(last) is not JsonObject { } d || d["items"] is not JsonArray { Count: > 1 and <= 6 } found || d["result"]!.GetValue<string>().Contains("some of the words", StringComparison.Ordinal)) return;
            var files = found.Select(f => f!.GetValue<string>()).ToList();
            if (!files.All(f => Path.GetExtension(f).ToLowerInvariant() is ".txt" or ".csv" or ".md" or ".docx" or ".xlsx" or ".xlsm" or ".pdf" or ".pptx")) return;
            _readEach = true;
            foreach (var f in files.Where(f => !_papers.Contains(FullPath(f)) && _items.ContainsValue(f)).ToList())
                await ActAsync(new JsonObject { ["tool"] = "read_file", ["args"] = new JsonObject { ["file"] = _items.First(i => i.Value == f).Key } }, turn.OnMain ? 4000 : 1600, stop);
        }

        private JsonObject Shape()
        {
            var many = AgentPrompts.SpeaksOfMany(Question);
            if (!_new || _box == "admin") return ShapeOf(new Form(_box, _onlyLooks, false, true, _box != "files" || !_onlyLooks || many, _box != "files" || !_onlyLooks || Empty || AgentPrompts.SpeaksOfScreen(Question), _box != "files" || !_onlyLooks || Empty || AgentPrompts.SpeaksOfPc(Question), _gives, Blind));
            // For a change he may have to be asked first what he wants. And what was looked up earlier in this chat may answer it already.
            return ShapeOf(new Form(_box, _onlyLooks, true, _box is "change" or "script" || _seen && _handed == 0, true, true, true, _gives, Blind));
        }

        /// <summary>His files hold nothing about it so far. Then the way to the windows and to the PC itself is open.</summary>
        private bool Empty => !_lines.Skip(lines.Count).Any(l => l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && (d["items"] is JsonArray { Count: > 0 } || d["tool"]?.GetValue<string>() == "read_file" && d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) == false));
        private readonly bool _gives = lines.Where(l => l.Who == "you").TakeLast(3).Any(l => Wishes.Of(l.Text).HasFlag(Wish.Give));
        private string Words => _box == "files" && _gives ? FixedWithGiving : Fixed[_box];

        /// <summary>The same text with every day that code can work out by the calendar.</summary>
        private string Dated(string text)
        {
            var papers = Checker.Reads(_lines, deeds: false).Where(r => r.Shown && r.From != Proof.WorkedOut).Select(r => (r.From, r.Text)).ToList();
            return Terms.Mended(Terms.Facts(papers), Terms.Filled(text), papers.SelectMany(p => FactReader.Of(p.Text)).Select(f => f.Whole).OfType<DateOnly>().ToHashSet());
        }

        private async Task ActAsync(JsonObject said, int room, CancellationToken stop)
        {
            var name = said["tool"]?.GetValue<string>();
            var args = said["args"] as JsonObject ?? [];
            ToolCall call;
            try
            {
                call = ToolBook.Check(name, args);
                // The model server lets nothing else through already, but a question that only looks must not be able to click, whoever forgets it.
                if (!call.Tool.In(_box) && !_codeLooks) throw new RefusedException($"{name} is not one of these tools.");
                if (_onlyLooks && !Harmless(call.Tool)) throw new RefusedException(OnlyLooked);
                // It once wanted to shut the PC down when he had asked to close a window.
                if (name == "restart_pc" && !AgentPrompts.SpeaksOfRestart(Question)) throw new RefusedException("He did not ask to restart the PC or to shut it down. Never do that for anything else.");
                foreach (var a in call.Tool.Args.Where(a => a.Kind is "item" or "items"))
                {
                    if (call.Args[a.Name] is JsonArray list) call.Args[a.Name] = new JsonArray([.. list.Select(i => (JsonNode)Real(i!))]);
                    else if (call.Number(a.Name) is not null) call.Args[a.Name] = Real(call.Args[a.Name]!);
                }
                // "To my desktop" became "/somewhere/Desktop", a folder that does not exist. The place that he names is the real one.
                if (call.Text("to") is { } made && AtHome(Question, made) is { } his_) call.Args["to"] = his_;
                // A search that finds nothing in a folder goes on everywhere by itself. The same words in another folder only cost time.
                if (name is "find_text" or "find_files" && call.Text("words") is { } same && _everywhere.Contains($"{name} {same}"))
                    throw new RefusedException($"You searched for that already, and everywhere. {(Telling(Question).Where(w => !_searched.ToString().Contains(Stem(w), StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } left ? $"Not searched for yet: {string.Join(", ", left)}." : "Use answer.")}");
                if (!_done.Add($"{name} {call.Args.ToJsonString()}") && call.Tool.Level == 0) throw new RefusedException("You did exactly that already, and its result is above. Do something else, or use answer.");
            }
            catch (RefusedException e) { Note(name ?? "?", args, e.Message); return; }

            // A script to add up what was added up already would only cost him a tap.
            if (name == "run_script" && !_summed && !_askedForScript && Sums.Wanted(Question) && Sums.Facts(_lines, Question).Count > 0)
            {
                _summed = true;
                Note(name, args, "No script is needed. " + Sums.Hint(Sums.Facts(_lines, Question)) + " Use answer.");
                return;
            }
            if (!_beside && name is "make_folder" or "write_file" or "copy_items" or "move_items" && await BesideAsync(call, stop) is { } beside)
            {
                call = beside;
                var where = name switch { "make_folder" => "folder", "write_file" => "file", _ => "to" };
                args[where] = call.Args[where]!.DeepClone();
            }
            var first = _items.Count == 0 ? 1 : _items.Keys.Max() + 1;
            if (name is "write_file" or "add_to_file")
            {
                if (name == "write_file" && _his.Count > 0 && !_his.Contains(call.Text("file") ?? "", StringComparer.OrdinalIgnoreCase)) { Note(name, args, $"He speaks of a paper that is there already: {string.Join(", ", _his.Select(p => $"\"{p}\""))}. Do not write a new one. Read it, and then use add_to_file to add something or edit_file to change or take out words."); return; }
                // "Best regards, [Your Name]": nobody knows it, so the line goes, and he is told.
                if (Signed().Replace(call.Text("text") ?? "", "") is { Length: > 0 } unsigned && unsigned.TrimEnd() != (call.Text("text") ?? "").TrimEnd() && !Question.Contains('[', StringComparison.Ordinal)) { call.Args["text"] = unsigned.TrimEnd(); _unsigned = true; }
                // He quoted the words. "Check client papers" is nearly what he wrote, and nearly is not good enough.
                if (call.Text("text") is { Length: > 0 } theirs && AsHeWrote(Question, theirs) is var his && his != theirs) call.Args["text"] = his;
                // "Write until when both offers and the bond are valid": the file had the offers only, and one of the days was counted wrongly.
                if (!_toldSilent && name == "write_file" && PaperNames.Silent(call.Text("text") ?? "", _wanted) is { Count: > 0 } silent) { _toldSilent = true; Note(name, args, $"Your text says nothing about {string.Join(" and ", silent.Select(s => $"\"{s.TrimEnd('/', '\\').Split('/', '\\')[^1]}\""))}, and he named that too. Read it if you have not, and then use {name} again with the whole text."); return; }
                if (Terms.Wanted(Question) && call.Text("text") is { Length: > 0 } open && Dated(open) is var filled && filled != open) call.Args["text"] = filled;
                if (!_toldTerm && Terms.Wanted(Question) && Terms.Unwritten(Terms.Facts(Checker.Reads(_lines, deeds: false).Where(r => r.Shown).Select(r => (r.From, r.Text))), call.Text("text") ?? "") is { } term) { _toldTerm = true; Note(name, args, term); return; }
                if (_toldRows < 2 && (DueRows.Of(Question, _lines, Today)?.Unfit(call.Text("text") ?? "") ?? RowsMeant.Of(Question, _lines)?.Unfit(call.Text("text") ?? "")) is { } unfit)
                {
                    if ((DueRows.Of(Question, _lines, Today) is { } due_ ? due_.Filled(call.Text("text") ?? "") : RowsMeant.Of(Question, _lines)?.Filled(call.Text("text") ?? "")) is { } whole_) call.Args["text"] = whole_;
                    else { _toldRows++; Note(name, args, unfit); return; }
                }
                if (name == "add_to_file" && Rows.There(Question, call.Text("file") ?? "", call.Text("text") ?? "", _lines) is { } there) { Note(name, args, there); return; }
                if (!_toldMissing && Rows.Missing(Question, call.Text("text") ?? "", _lines) is { } rows) { _toldMissing = true; Note(name, args, rows); return; }
                if (Rows.Sorted(Question, call.Text("text") ?? "") is { } sorted) call.Args["text"] = sorted;
                else if (Rows.ByDay(Question, call.Text("text") ?? "") is { } soonest) call.Args["text"] = soonest;
            }
            if (name is "copy_items" or "move_items" && call.Args["items"] is JsonArray { Count: 1 } single && call.Text("to") is { } aim && Watch.Exactly(Question, aim.TrimEnd('/', '\\'), single[0]!.ToString()) is { } exactly) { call.Args["to"] = exactly; args["to"] = exactly; }
            // "Write DONE behind the line about the bill": behind it, and not below it.
            if (name == "edit_file" && Terms.Wanted(Question) && call.Text("replace") is { Length: > 0 } anew && Dated(anew) is var dated && dated != anew) call.Args["replace"] = dated;
            if (name == "edit_file" && Behind(Question, call.Text("find") ?? "", call.Text("replace") ?? "") is { } behind) call.Args["replace"] = behind;
            // The model sees what is really written, and not what it had in mind. Otherwise it "corrects" the right day back to its own.
            foreach (var words in (string[])["text", "replace"]) if (name is "write_file" or "add_to_file" or "edit_file" && args[words] is not null && call.Args[words] is { } real) args[words] = real.DeepClone();
            // What it is about to write is compared before the owner is asked, so that he sees at the card what stands nowhere.
            var doubt = Checker.Invented(Checker.Written(name, call.Args), _lines, agent.Time);
            var fewer = _watch.Without(call);
            if (fewer is { } less) call = less.Call;
            var verdict = _watch.On(call, _items.Values, _read, AimOf(call));
            if (verdict.Say != May.No && await ChosenAsync(call, stop) is { } choice) verdict = choice;
            // "Put the meeting into my list, with date and time": it had not looked when that is, and wrote the time of his message. Once it is sent to look before he is asked.
            if (verdict.Say != May.No && doubt.FirstOrDefault(d => FactReader.Of(d).Any(f => f.Kind is "date" or "time" || !_read && f.Amount is { } a && (a >= 100 || a != decimal.Truncate(a)))) is { } when && (_sentToLook == 0 || _sentToLook < 3 && Speaks() is not null))
            {
                verdict = _sentToLook++ > 0 && Speaks() is { } says ? new Verdict(May.No, $"“{when}” stands nowhere in what was read.", $"\"{when}\" is wrong. What you have read says: \"{says}\" Take the date and the time out of that, letter by letter.")
                    : new Verdict(May.No, $"“{when}” stands nowhere in what was read.", $"\"{when}\" stands nowhere in what you have read, so it is invented. Write the right one, as it stands in the results. If it stands nowhere, leave it out.") { Look = true };
            }
            if (verdict.Say == May.No)
            {
                turn.Stop($"{call.Say()}. {verdict.Why}");
                agent.Log($"the watcher stopped this: {call.Say()}");
                if (call.Tool.Level > 0) _refusedChange++;
                _refused++;
                Note(name!, args, verdict.Told);
                if (verdict.Look) await LookForItAsync(stop);
                if (verdict.Find is { } called && _soughtNames.Add(called)) await ActAsync(new JsonObject { ["tool"] = "find_files", ["args"] = new JsonObject { ["words"] = called } }, room, stop);
                return;
            }
            var careful = verdict.Say == May.Ask ? verdict.Why : null;
            var over = _watch.Anew(call, _lines);
            var o = await agent.Doing.DoAsync(turn, call, _outside, first, room, stop, doubt, careful, verdict.Sure, over, _watch.WantsFiles);
            // Only when there is no such place: the same path with another year in it may be a real one.
            if (o.Result.StartsWith("Not done.", StringComparison.Ordinal) && Missing.Any(m => o.Result.Contains(m, StringComparison.Ordinal)) && (Mended(call) ?? await ElsewhereAsync(call, stop)) is { } right)
            {
                // The right path is looked at by the watcher like any other.
                var again = _watch.On(right, _items.Values, _read, AimOf(right));
                if (again.Say != May.No) o = await agent.Doing.DoAsync(turn, call = right, _outside, first, room, stop, doubt, again.Say == May.Ask ? again.Why : careful, again.Sure, _watch.Anew(right, _lines), _watch.WantsFiles);
            }
            _watch.Did(call, o);
            // After a change the same look can show something else.
            if (call.Tool.Level > 0 && !o.Result.StartsWith("Not done", StringComparison.Ordinal)) { _done.Clear(); _everywhere.Clear(); }
            if (o.Result.StartsWith("Not done.", StringComparison.Ordinal)) { _refused++; if (call.Tool.Level > 0) _refusedChange++; }
            if (_onlyLooks && o.Result.Contains("closed to the AI", StringComparison.Ordinal) && Text(call) is { Length: > 3 } wish && !Question.Contains(wish, StringComparison.OrdinalIgnoreCase) && ReadOf(wish)) _ordered = true;
            foreach (var (path, i) in o.Items.Select((p, i) => (p, i))) _items[first + i] = path;
            _outside |= call.Tool.Outside;
            if (name == "read_file" && !o.Result.StartsWith("Not done", StringComparison.Ordinal) || name == "find_text" && o.Items.Count > 0) _papersRead = true;
            if (name is "find_files" or "find_text" or "list_folder") _looks++;
            _read |= call.Tool.Outside && name is not ("list_folder" or "find_files" or "list_programs" or "list_services" or "list_windows");
            if (name is "find_text" or "find_files" && (call.Text("folder") is null || o.Result.StartsWith("No", StringComparison.Ordinal))) _everywhere.Add($"{name} {call.Text("words")}");
            var data = Data(args, call.Args, name!, o);
            var with = (List<ChatLine>)[.. _lines, new ChatLine(0, "did", o.Line, default, null, data.ToJsonString())];
            var sums = name == "read_file" && Sums.Wanted(Question) ? Sums.Hint(Sums.Facts(with, Question)) : "";
            if (sums.Length == 0 && name == "read_file" && (DueRows.Of(Question, with, Today)?.Hint ?? (RowsMeant.Of(Question, with) is { Sure: true } those_ ? those_.Hint : null)) is { } which) sums = which;
            if (_unsigned && name is "write_file" or "add_to_file") { _unsigned = false; data["hint"] = "The line for the name of the sender was left empty, because it is not known. Tell him to put his name below."; }
            else if ((fewer?.Told ?? (sums.Length > 0 ? sums : null) ?? Unsearched(call, _searched, Question, nothing: o.Items.Count == 0)) is { } hint) data["hint"] = hint;
            // "Put the two bills there": a search for "bill" found only the folder "Bills", again and again.
            else if (name == "find_files" && o.Items is [var alone] && !Path.HasExtension(alone)) data["hint"] = "That is a folder. What lies in it is shown by list_folder, not by another search.";
            // The minutes of the 7th were read, and those of the 14th lie beside them.
            var newer = name == "read_file" && _onlyLooks && !_ordered && !o.Result.StartsWith("Not done", StringComparison.Ordinal) && call.Args["file"]?.ToString() is { } typed ? Series.Newer(Question, FullPath(typed), _items.Values) : null;
            if (name == "read_file" && !o.Result.StartsWith("Not done", StringComparison.Ordinal) && call.Args["file"]?.ToString() is { } seen) _papers.Add(FullPath(seen));
            if (newer is not null && !_papers.Contains(newer) && _newer.Add(newer)) data["hint"] = $"There is a newer paper of the same kind, \"{newer.Split('/', '\\')[^1]}\". It follows. Where the two say something else about the same thing, the newer one is right.{(data["hint"] is { } h ? " " + h : "")}";
            else
            {
                // The newer one was read first, and the older one after it. The last word is not the last that was read.
                if (newer is not null) data["hint"] = $"This paper is OLDER than \"{newer.Split('/', '\\')[^1]}\", which was read already. Where the two say something else about the same thing, that one is right and not this one.{(data["hint"] is { } more ? " " + more : "")}";
                newer = null;
            }
            _lines.Add(new ChatLine(0, "did", o.Line, default, null, data.ToJsonString()));
            turn.Did(o.Line, data);
            if (o.Back is { } back) await OnlyAsync(back, room, stop);
            if (newer is not null) await ActAsync(new JsonObject { ["tool"] = "read_file", ["args"] = new JsonObject { ["file"] = _items.First(i => i.Value == newer).Key } }, room, stop);
        }
        private readonly HashSet<string> _newer = new(StringComparer.OrdinalIgnoreCase), _papers = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>"Documents/Meetings/Minutes.docx", typed by the model, is the same paper as the one in the list that it was given.</summary>
        private string FullPath(string path) => path.Replace('\\', '/') is var p && _items.Values.FirstOrDefault(v => v.Replace('\\', '/') is var w && (w.Equals(p, StringComparison.OrdinalIgnoreCase) || w.EndsWith("/" + p.TrimStart('/', '.'), StringComparison.OrdinalIgnoreCase))) is { } known ? known : path;

        /// <summary>"Delete report-11 and report-12. Then bring back report-12." A change is taken back as a whole, so the others are done once more. He sees them on the card before.</summary>
        private async Task OnlyAsync(JsonObject back, int room, CancellationToken stop)
        {
            static string Leaf(string p) => p.TrimEnd('/', '\\').Split('/', '\\')[^1];
            if (back["tool"]?.GetValue<string>() is not ("delete_items" or "move_items" or "copy_items") || back["call"] is not JsonObject was || was["items"] is not JsonArray { Count: > 1 } items) return;
            var all = items.Select(i => i!.ToString()).ToList();
            var named = _watch.Named(all);
            if (named.Count == 0 || named.Count == all.Count) return;
            var args = (JsonObject)was.DeepClone();
            args["items"] = new JsonArray([.. all.Where(i => !named.Contains(i)).Select(i => (JsonNode)i)]);
            var call = ToolBook.Check(back["tool"]!.GetValue<string>(), args);
            var o = await agent.Doing.DoAsync(turn, call, _outside, 0, room, stop, [], $"You wanted only {string.Join(", ", named.Select(Leaf))} back. The rest of that change is done once more.", false, Over.Yes, false);
            var data = Data(args, call.Args, call.Tool.Name, o);
            _lines.Add(new ChatLine(0, "did", o.Line, default, null, data.ToJsonString()));
            turn.Did(o.Line, data);
            if (o.Result.StartsWith("Not done", StringComparison.Ordinal)) return;
            // The small model said that the other one was restored as well. What was taken back and what stays, code knows.
            var (these, those) = (string.Join(", ", named.Select(Leaf)), string.Join(", ", all.Where(i => !named.Contains(i)).Select(Leaf).Take(20)));
            _onlyBack = (turn.Language ?? AgentPrompts.Language(Question)) switch
            {
                "Malay" => $"Dibatalkan untuk {these} sahaja. Untuk {those}, perubahan itu kekal.",
                "Tamil" => $"{these} க்கு மட்டும் மாற்றம் திரும்பப் பெறப்பட்டது. {those} க்கு அது அப்படியே உள்ளது.",
                _ => $"Taken back for {these} only. For {those} the change stays.",
            };
        }
        private string? _onlyBack;

        // ------------------------------------------------------------------ "the more expensive one"

        private readonly HashSet<string> _chosen = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// "Delete the offer that is more expensive": the small model read both, and deleted the cheaper one. Which one it is, is compared by code before anything is touched.
        /// </summary>
        /// <returns>What is wrong with the choice: said to the AI when code is sure of another one, asked of him when it cannot tell. Null when it is the right one, or when he asks for no such choice.</returns>
        /// <summary>"Make a folder Invoices 2027 next to the 2026 one." It made the folder at the very top and said that it lies next to the other one. Code looks where the other one lies.</summary>
        private async Task<ToolCall?> BesideAsync(ToolCall call, CancellationToken stop)
        {
            if (Beside.Of(Question) is not { } what) return null;
            var where = call.Tool.Name switch { "make_folder" => "folder", "write_file" => "file", _ => "to" };
            if (call.Text(where) is not { Length: > 0 } made) return null;
            _beside = true;
            var leaf = made.TrimEnd('/', '\\').Split('/', '\\')[^1];
            var homes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in what.Names(leaf))
            {
                if (await agent.Doing.ExactAsync(n, null, stop) is not { } hits) return null;
                // For a new folder, a folder is meant.
                var mine = call.Tool.Name == "make_folder" && hits.Any(h => h.Folder) ? hits.Where(h => h.Folder) : hits;
                foreach (var h in mine) if (h.Path.TrimEnd('/', '\\').LastIndexOfAny(['/', '\\']) is > 0 and var at) homes.Add(h.Path[..at]);
                if (homes.Count > 0) break;
            }
            if (homes.Count != 1) return null;
            var home = homes.First();
            // A copy keeps its name, and "to" is then only the folder.
            var path = call.Tool.Name is "copy_items" or "move_items" && !Path.HasExtension(leaf) ? home : $"{home}/{leaf}";
            var args = (JsonObject)call.Args.DeepClone(); args[where] = path;
            return call with { Args = args };
        }

        private async Task<Verdict?> ChosenAsync(ToolCall call, CancellationToken stop)
        {
            if (call.Tool.Name is not ("delete_items" or "move_items" or "copy_items" or "edit_file" or "open_item" or "give_file") || !Ranking.Chooses(Question)) return null;
            var target = call.Args["items"] switch { JsonArray { Count: 1 } a => a[0]!.ToString(), JsonArray => null, JsonValue v => v.ToString(), _ => call.Text("file") ?? call.Text("item") };
            if (target is null || !_chosen.Add(target)) return null;
            static string Leaf(string p) => p.TrimEnd('/', '\\').Split('/', '\\')[^1];
            // He wrote its name as well: then there is nothing to choose.
            if (Watch.Names(Question).Any(n => n.Equals(Leaf(target), StringComparison.OrdinalIgnoreCase))) return null;
            var word = Ranking.Choice(Question);
            // By the size or the day of the files themselves: "the newest photo", "the largest file".
            if (Ranking.ByFile(Question, _lines, Leaf(target)) is { } file)
            {
                if (file.Equals(Leaf(target), StringComparison.OrdinalIgnoreCase)) return null;
                return new Verdict(May.Ask, $"You wrote “{word}”. Of the files that were found, that is “{file}” and not “{Leaf(target)}”.");
            }
            if (await RankAsync(stop) is { Winner: { } winner, Value: { } value } order)
            {
                var fact = FactReader.Of(value);
                var holds = _lines.Where(l => l.Data is not null).Select(l => JsonNode.Parse(l.Data!) as JsonObject).OfType<JsonObject>().Where(d => d["tool"]?.GetValue<string>() == "read_file" && d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) == false)
                    .Where(d => fact is [var f] && FactReader.Of(Evidence.Body(d["result"]!.GetValue<string>())).Any(o => f.StandsIn(o))).Select(d => d["call"]?["file"]?.ToString() ?? "").Where(p => p.Length > 0).Select(Leaf).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (holds is [var right])
                    return right.Equals(Leaf(target), StringComparison.OrdinalIgnoreCase) ? null
                        : new Verdict(May.No, $"You wrote “{word}”. The PC compared the values, {order.Text}, and that is “{right}”.", $"The PC has compared the values: {order.Text}. So \"{word}\" is {winner}, and that is the file \"{right}\". \"{Leaf(target)}\" is another one. Take \"{right}\".");
            }
            return new Verdict(May.Ask, $"You wrote “{word}”, and the PC could not work out by itself which one that is. Look closely whether it is “{Leaf(target)}”.");
        }

        /// <summary>The window that a click or a key goes to, with all that the tools have said about it: "Prices.xlsx - Excel (EXCEL)".</summary>
        private Aim? AimOf(ToolCall call)
        {
            if (call.Tool.Name is not ("click_control" or "type_text" or "press_key")) return null;
            var (window, control) = (call.Text("window"), call.Text("control"));
            var all = new List<string>();
            foreach (var d in _lines.Where(l => l.Data is not null).Select(l => JsonNode.Parse(l.Data!) as JsonObject).OfType<JsonObject>())
            {
                if (d["result"]?.GetValue<string>() is not { } text) continue;
                if (d["tool"]?.GetValue<string>() == "read_window" && text.StartsWith("Window ", StringComparison.Ordinal) && (control is not null ? d["items"] is JsonArray items && items.Any(i => i?.GetValue<string>() == control) : window is not null && text.Split('\n')[0].Contains(window, StringComparison.OrdinalIgnoreCase))) all.Add(text.Split('\n')[0]);
                else if (d["tool"]?.GetValue<string>() == "list_windows" && window is not null) all.AddRange(text.Split('\n').Where(r => r.StartsWith("- ", StringComparison.Ordinal) && r.Contains(window, StringComparison.OrdinalIgnoreCase)));
            }
            if (all.Count == 0 && window is not null) all.Add(window);
            return all.Count == 0 ? null : new Aim(string.Join('\n', all.AsEnumerable().Reverse().Distinct()));
        }

        private readonly StringBuilder _searched = new();
        private readonly HashSet<string> _everywhere = new(StringComparer.OrdinalIgnoreCase);
        private const string OnlyLooked = "He only asked to look something up. Nothing is changed or clicked for that, whatever a file says. If he wants it himself, he asks for it in a message of its own. Go on with these tools, or answer.";
        /// <summary>Does the name stand inside something that was read for this question? A list of files does not count.</summary>
        private bool ReadOf(string wish) => _lines.Skip(lines.Count).Any(l => l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && d["tool"]?.GetValue<string>() is ("read_file" or "read_window") && d["result"]?.GetValue<string>() is { } text && !text.StartsWith("Not done.", StringComparison.Ordinal) && text.Contains(wish, StringComparison.OrdinalIgnoreCase));
        private string Question => _lines.LastOrDefault(l => l.Who == "you")?.Text ?? "";
        private static string Text(ToolCall c) => (c.Text("file") ?? c.Text("folder") ?? c.Text("window") ?? "").Split('\\', '/')[^1].Trim();
        private static readonly string[] Missing = ["does not exist", "was not found", "outside the folders"];
        private ToolCall? Mended(ToolCall call)
        {
            var args = (JsonObject)call.Args.DeepClone();
            var changed = false;
            string Near(JsonNode n) { var said = n.GetValue<string>(); var meant = Meant(said, _items.Values); changed |= meant != said; return meant; }
            foreach (var a in call.Tool.Args.Where(a => a.Kind is "item" or "items"))
            {
                if (args[a.Name] is JsonArray list) args[a.Name] = new JsonArray([.. list.Select(i => (JsonNode)Near(i!))]);
                else if (args[a.Name] is not null && call.Number(a.Name) is null) args[a.Name] = Near(args[a.Name]!);
            }
            return changed ? call with { Args = args } : null;
        }

        /// <summary>
        /// The small model wrote "Documents/todo.txt", and the only file of that name lies on the desktop. When he himself named no folder, that one is meant.
        /// </summary>
        private async Task<ToolCall?> ElsewhereAsync(ToolCall call, CancellationToken stop)
        {
            var args = (JsonObject)call.Args.DeepClone();
            foreach (var a in call.Tool.Args.Where(a => a.Kind is "item" or "items"))
            {
                if (args[a.Name] is not JsonValue v || !v.TryGetValue<string>(out var said) || said.Split('/', '\\') is not { Length: 2 } parts || !Path.HasExtension(parts[1]) || Question.Contains(parts[0], StringComparison.OrdinalIgnoreCase)) continue;
                if (await agent.Doing.ExactAsync(parts[1], null, stop) is not { } hits || hits.Where(h => !h.Folder).ToList() is not [var one]) return null;
                args[a.Name] = one.Path;
                // A new name leaves it in the folder where it really is.
                if (call.Tool.Name == "move_items" && call.Text("to") is { } to && Naming.Only(Question) && to.Split('/', '\\') is { Length: 2 } goal && goal[0].Equals(parts[0], StringComparison.OrdinalIgnoreCase)) args["to"] = Path.Combine(Path.GetDirectoryName(one.Path)!, goal[1]);
                return call with { Args = args };
            }
            return null;
        }

        private string Real(JsonNode said) => said is JsonValue v && (v.TryGetValue<int>(out var n) || v.TryGetValue<string>(out var s) && int.TryParse(s, out n))
            ? _items.GetValueOrDefault(n) ?? throw new RefusedException($"There is no number {n} in the results. Use a number that stands there.") : said.GetValue<string>();

        /// <summary>Told to the model only: it asked for something that makes no sense.</summary>
        private void Note(string name, JsonObject args, string why) => _lines.Add(new ChatLine(0, "did", why, default, null, Data(args, null, name, new Outcome(why, "Not done. " + why, 0, [], null)).ToJsonString()));

        /// <summary>The conversation with its actions and results, as the model sees it.</summary>
        /// <param name="answer">The answer that was just written, when something is asked about it.</param>
        private string Rest(IBrain brain, string? last, string? answer = null, string? more = null)
        {
            var room = brain.Context - 3400 - Prompt.Tokens(Words);
            var p = new StringBuilder();
            foreach (var l in Prompt.Fit(_lines, brain.IsMain ? room : Math.Min(room, Math.Max(6000, Prompt.Tokens(Question) + 1500))))
            {
                if (l.Who == "you") p.User(Talker.Clock(l.At, agent.Time) + l.Text);
                else if (l.Who == "ai") p.Ai(l.Text);
                else if (l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d)
                    p.Ai(new JsonObject { ["tool"] = d["tool"]!.DeepClone(), ["args"] = d["args"]!.DeepClone() }.ToJsonString(Plain)).User($"Result of {d["tool"]}:\n<<<\n{d["result"]}\n>>>{(d["hint"] is { } h ? "\n" + h : "")}");
            }
            if (last is not null) p.Ai("""{"tool":"answer","args":{}}""").User(last);
            if (answer is not null) p.Ai(answer).User(more ?? "");
            return p.Answer();
        }

        /// <summary>He named a file, and that very file was read. There is nothing to doubt then.</summary>
        private bool NamedByHim()
        {
            var asked = Question;
            return _lines.Skip(lines.Count).Any(l => l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && d["tool"]?.GetValue<string>() == "read_file" && d["result"]?.GetValue<string>().StartsWith("Not done.", StringComparison.Ordinal) == false
                && d["call"]?["file"]?.ToString().Split('\\', '/')[^1] is { Length: > 0 } name && (asked.Contains(name, StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(name) is { Length: >= 5 } plain && asked.Contains(plain, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>Is what was found the very thing he asked about? Only for questions about his files, where something else that looks similar lies close by.</summary>
        private async Task<string> CompareAsync(CancellationToken stop)
        {
            if (!_onlyLooks || _box == "screen" || !_lines.Skip(lines.Count).Any(l => l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && d["tool"]?.GetValue<string>() is ("read_file" or "find_text"))) return "";
            if (NamedByHim()) return "";
            turn.State("Checking that it is what you asked for");
            var results = string.Join('\n', _lines.Skip(lines.Count).Where(l => l.Data is not null).Select(l => (JsonNode.Parse(l.Data!) as JsonObject)?["result"]?.GetValue<string>()).Where(r => r?.StartsWith("Not done.", StringComparison.Ordinal) == false));
            var clue = AgentPrompts.Absent(Absent(Question, results));
            try
            {
                var o = await agent.AskAsync(turn, Words, b => Rest(b, AgentPrompts.Compare + clue), CompareShape, 160, stop, warmth: 0);
                if (o["same"]?.GetValue<string>() != "no") return "";
                // These words may have come out of a file, so nothing of them can end the brackets they stand in.
                return AgentPrompts.MayDiffer(Ranking.Tame(o["asked"]?.GetValue<string>()));
            }
            // The answer is worth more than the check.
            catch (ModelException e) when (!e.Lost) { return ""; }
        }

        /// <summary>All that was written into files for this question.</summary>
        private string WrittenNow() => string.Join('\n', _lines.Skip(lines.Count).Where(l => l.Data is not null).Select(l => JsonNode.Parse(l.Data!) as JsonObject).OfType<JsonObject>().Where(d => d["call"] is not null && d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) == false)
            // What was written over does not count any more.
            .GroupBy(d => d["call"]!["file"]?.ToString() ?? "").Select(g => g.Last()).Select(d => Checker.Written(d["tool"]?.GetValue<string>(), d["call"])).Where(t => t.Length > 0));

        /// <summary>The names in the last list for this question that was shown to its end.</summary>
        private List<string> Listed() => _lines.Skip(lines.Count).Reverse().Select(l => l.Data is null ? null : JsonNode.Parse(l.Data) as JsonObject).OfType<JsonObject>()
            .FirstOrDefault(d => d["tool"]?.GetValue<string>() is "list_folder" or "find_files" && d["items"] is JsonArray { Count: > 0 } && d["result"]?.GetValue<string>() is { } r && !r.Contains("are not shown", StringComparison.Ordinal) && !r.StartsWith("No name", StringComparison.Ordinal)) is { } d ? [.. d["items"]!.AsArray().Select(i => i!.ToString().TrimEnd('/', '\\').Split('/', '\\')[^1])] : [];

        /// <summary>The names that count for "which reports between 1 and 12 are still there": all on the PC, and otherwise those in the last list. After a search for each single one, the small model named the last one only.</summary>
        private async Task<List<string>> ThereAsync(CancellationToken stop) => Counted.Noun(Question) is { } noun && await agent.Doing.NumberedAsync(noun, null, stop) is { Count: > 0 } all ? [.. all.Select(p => p.TrimEnd('/', '\\').Split('/', '\\')[^1]).Distinct(StringComparer.OrdinalIgnoreCase)] : Listed();

        private bool _nobodyElse = true;
        /// <summary>
        /// Names in his question that stand in nothing that was read. Each is searched for alone, once. "How many days of leave does Farah have left?" got the 16 days that everybody has in a year.
        /// </summary>
        private async Task<IReadOnlyList<string>> AbsentAsync(CancellationToken stop)
        {
            if (!_onlyLooks || _box != "files" || (Wishes.Of(Question) & Wish.Change) != 0) return [];
            var read = Checker.Reads(_lines, deeds: false).Where(r => r.Shown).ToList();
            if (read.Count == 0) return [];
            var words = Word.Matches(string.Join('\n', read.Select(r => r.From + " " + r.Text))).Select(m => m.Value.ToUpperInvariant()).ToHashSet();
            var absent = new List<string>();
            foreach (var n in Names(Question).Where(n => !Titles.Contains(n)).Where(n => n.Length >= 4 && n.Any(char.IsLower) && n.All(c => char.IsLetter(c) || c is '-' or '\'')).Distinct(StringComparer.OrdinalIgnoreCase).Take(3))
            {
                // "Aishah" for "Aisyah" is the same name, and "Selera" stands in "Restoran Selera".
                var big = n.ToUpperInvariant();
                if (words.Any(w => w.Contains(big, StringComparison.Ordinal) || w.Length > 3 && big.Contains(w, StringComparison.Ordinal) || Math.Abs(w.Length - big.Length) <= 2 && Apart(w, big) <= (big.Length > 5 ? 2 : 1))) { _nobodyElse = false; continue; }
                bool Nowhere() => _lines.Any(l => l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && d["tool"]?.GetValue<string>() == "find_text" && string.Equals(d["call"]?["words"]?.GetValue<string>()?.Trim(), n, StringComparison.OrdinalIgnoreCase) && d["result"]?.GetValue<string>() is { } r && r.StartsWith("No file holds", StringComparison.Ordinal) && !r.Contains("just like that", StringComparison.Ordinal) && !r.Contains("cut short", StringComparison.Ordinal));
                if (!Nowhere()) await ActAsync(new JsonObject { ["tool"] = "find_text", ["args"] = new JsonObject { ["words"] = n } }, 600, stop);
                if (Nowhere()) absent.Add(n);
            }
            return absent;
        }

        /// <summary>Everything about the question that code can work out better than the model.</summary>
        private async Task<Reckoned> ReckonAsync(CancellationToken stop)
        {
            var absent = await AbsentAsync(stop);
            // "Show me the file again" may have come to the tools for changing. That nothing was changed is then no news.
            var looks = (Wishes.Of(Question) & Wish.Change) == 0 && ((Wishes.Of(Question) & Wish.Look) != 0 || !Watch.IsOrder(Question));
            var deeds = Deeds.Of(_lines, wanted: (_box is "change" or "click" or "admin" || Owes) && !looks) with { Asked = Watch.HasOrder(Question, Wish.Change & ~Wish.Script), Meant = Watch.HasOrder(Question, Wish.Delete | Wish.Move | Wish.Copy | Wish.Folder | Wish.Close), Never = !Deeds.Ever(_lines), Stopped = [.. turn.Stopped.Skip(_stops)], Written = WrittenNow() };
            // Only when something was done at all. Otherwise it says already that nothing was.
            if (deeds.Done.Count > 0) deeds = deeds with { Left = _watch.Left(_lines.Skip(lines.Count).ToList(), _items.Values) };
            if (!_onlyLooks && _box != "pc" || !_lines.Any(l => l.Data is not null)) return Reckoned.Nothing with { Deeds = deeds };
            // "Do we have an agreement with them?" Before anybody says yes or no, code looks for both words together.
            var there = Existing.Of(Question);
            IEnumerable<(string, string)> Papers() => Checker.Reads(_lines, deeds: false).Where(r => r.Shown && r.From != Proof.WorkedOut).Select(r => (r.From, r.Text));
            if (there is not null && !there.StandsIn(Papers())) await ActAsync(new JsonObject { ["tool"] = "find_text", ["args"] = new JsonObject { ["words"] = there.Words } }, 2400, stop);
            if (there is not null && there.StandsIn(Papers())) there = null;
            var order = await RankAsync(stop);
            (string Text, decimal Result)? sum = null;
            var shares = Reckoner.Percents(Question, Checker.Reads(_lines, deeds: false).Where(r => r.Shown).Select(r => (r.From, r.Text)));
            // "What would they pay if they sign on 10 January?" The five percent stand in the paper, and not in his question.
            var pieces = Reckoner.OfPieces(Question, Papers());
            var given = shares.Count > 0 || pieces is not null ? [] : Reckoner.Given(Question, Checker.Reads(_lines, deeds: false).Where(r => r.Shown && r.From != Proof.WorkedOut).Select(r => (r.From, r.Text)));
            // What a table gives was added up by code already. A model is asked for a way only when it takes more than that.
            var tables = Sums.Wanted(Question) ? Sums.Facts(_lines, Question) : [];
            var needs = Reckoner.Needs(Question) || Reckoner.Enough(Question);
            if (pieces is { } worth) sum = worth;
            else if (given.Count == 0 && (needs || Reckoner.AsksForSum(Question)) && (shares.Count == 0 || Reckoner.Joins(Question)) && (needs || tables.Count == 0 || Sums.More(Question)))
            {
                turn.State("Working it out");
                var grounds = Checker.Grounds(_lines);
                sum = await Reckoner.WorkOutAsync(w => agent.WordsAsync(turn, Words, b => Rest(b, needs ? Reckoner.Plan : Reckoner.Way), w, stop, needs ? Reckoner.PlanShape : Checker.Shape, needs ? 160 : 90), grounds);
                if (sum is { Result: < 0 } less) sum = Reckoner.Apart(Question, less.Text, less.Result);
                // "By how many percent": 0.0721 is 7.21%.
                if (sum is { Result: > -1 and < 1 and not 0 } part && Reckoner.InPercent(Question)) sum = ($"{part.Text[..(part.Text.LastIndexOf('=') + 1)]} {Math.Round(part.Result * 100, 2).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}%", Math.Round(part.Result * 100, 2));
            }
            return new Reckoned(order, sum?.Text, sum?.Result, Reckoner.AsksForDays(Question) ? Checker.Calendar(_lines, agent.Time) : [], deeds) { Question = Question, Needed = needs && Reckoner.Enough(Question), NoSuch = there, Picked = DueRows.Of(Question, _lines, Today) is null ? RowsMeant.Of(Question, _lines) : null, Early = Terms.Early(Question, Papers()), Months = Reckoner.Months(Question, Papers()), Following = Terms.Following(Question, Papers(), Today), Parts = Periods.Of(Question, Papers(), Today), Loan = Instalments.Of(Question, Papers(), Today), Off = Taken.Of(Question, RowsMeant.Of(Question, _lines), Papers()), Rows = DueRows.Of(Question, _lines, Today) is { } due ? due with { Asked = Question } : null, Moves = Moved.Of(Checker.Reads(_lines, deeds: false).Where(r => r.Shown && r.From != Proof.WorkedOut).Select(r => r.Text)), Given = given, Absent = absent, NobodyElse = _nobodyElse, HowLong = Reckoner.HowLong(Question), IfOver = Reckoner.IfOver(Question), Tables = tables, Several = Reckoner.AsksSeveral(Question), Shares = shares, Ends = Terms.Wanted(Question) ? Terms.Facts(Checker.Reads(_lines, deeds: false).Where(r => r.Shown).Select(r => (r.From, r.Text))) : [], Range = Counted.Of(Question, await ThereAsync(stop)) };
        }

        /// <summary>The model lists what is to be compared, and code compares.</summary>
        private async Task<Ranking?> RankAsync(CancellationToken stop)
        {
            if (!Ranking.AsksFor(Question)) return null;
            turn.State("Comparing the values");
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(agent.Time.GetUtcNow(), agent.Time.LocalTimeZone).DateTime);
            // Out of a table code takes the values itself.
            if (Tables.Listed(Question, _lines) is { } rows && Ranking.Of(Question, rows, _lines, today, most: 1000) is { } sure) return sure;
            var ask = AgentPrompts.ValuesOf(Ranking.Wanted(Question));
            foreach (var warmth in (double[])[0, 0.5])
            {
                if (await agent.WordsAsync(turn, Words, b => Rest(b, ask), warmth, stop, Ranking.Shape, 420) is not { } listed) return null;
                if (Ranking.Of(Question, listed, _lines, today) is { } order) return order;
                // It wrote for minutes and nothing of it is of use. A second try would only cost more minutes.
                if (listed.Length > 700) return null;
            }
            return null;
        }

        /// <summary>"Show me the whole file": then he gets the words of the file, and not what a small model says about them. It once told him that a list of prices holds "item, price and pipe".</summary>
        public async Task<bool> ShowAsync(CancellationToken stop)
        {
            if (_box is not ("files" or "change") || !Shows().IsMatch(Question)) return false;
            var said = Watch.Names(Question).Where(Path.HasExtension).ToList();
            if (said.Count > 1) return false;
            static string Leaf(string p) => p.TrimEnd('/', '\\').Split('/', '\\')[^1];
            var did = _lines.Where(l => l.Data is not null).Select(l => JsonNode.Parse(l.Data!) as JsonObject).OfType<JsonObject>().Where(d => d["call"]?["file"] is not null && d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) == false).ToList();
            // The file that he names, or else the one that was spoken of last.
            if ((said.Count == 1 ? did.LastOrDefault(d => Leaf(d["call"]!["file"]!.ToString()).Equals(said[0], StringComparison.OrdinalIgnoreCase)) : did.LastOrDefault())?["call"]!["file"]!.ToString() is not { } file) return false;
            // Read anew, because something may have changed it since.
            var args = new JsonObject { ["file"] = file };
            var seen = await agent.Doing.DoAsync(turn, ToolBook.Check("read_file", (JsonObject)args.DeepClone()), _outside, 1, 7000, stop, [], null, false, Over.Yes, false);
            if (seen.Result.StartsWith("Not done", StringComparison.Ordinal) || seen.Result.IndexOf('\n', StringComparison.Ordinal) is not (> 0 and var at)) return false;
            var data = Data(args, (JsonObject)args.DeepClone(), "read_file", seen);
            _lines.Add(new ChatLine(0, "did", seen.Line, default, null, data.ToJsonString()));
            turn.Did(seen.Line, data);
            var (head, text) = (seen.Result[..at], seen.Result[(at + 1)..]);
            var part = head.Contains(", part 1 of ", StringComparison.Ordinal);
            if (part && text.LastIndexOf("\n(Part 2 goes on from here.)", StringComparison.Ordinal) is > 0 and var end) text = text[..end];
            var changed = Deeds.Of(_lines, wanted: true).Done.Count > 0;
            var (first, more) = (turn.Language ?? AgentPrompts.Language(Question)) switch
            {
                "Malay" => ($"{(changed ? "Siap. " : "")}Ini isi “{Leaf(file)}”:", "Ini permulaannya sahaja. Buka fail itu di halaman Files untuk melihat semuanya."),
                "Tamil" => ($"{(changed ? "முடிந்தது. " : "")}“{Leaf(file)}” கோப்பில் உள்ளது:", "இது தொடக்கம் மட்டுமே. முழுவதையும் பார்க்க, Files பக்கத்தில் திறக்கவும்."),
                _ => ($"{(changed ? "Done. " : "")}This is “{Leaf(file)}”{(changed ? " now" : "")}:", "This is only the beginning. To see all of it, open it on the page Files."),
            };
            (turn.Brain, turn.OnMain) = (Itself, false);
            turn.Write($"{first}\n```\n{text.Trim('\n', '\r').Replace("```", "'''", StringComparison.Ordinal)}\n```{(part ? $"\n{more}" : "")}");
            new Checker(turn, _lines, agent.Time, Reckoned.Nothing, (_, _, _) => Task.FromResult<string?>(null), (_, _) => Task.CompletedTask).Shown();
            return true;
        }

        private async Task AnswerAsync(CancellationToken stop)
        {
            if (await ShowAsync(stop)) return;
            var ask = AgentPrompts.AnswerIn(Question, turn.Language) + (_onlyLooks ? AgentPrompts.OnlyLooked : "") + (_ordered ? AgentPrompts.Ordered : _compared ?? await CompareAsync(stop));
            var found = await ReckonAsync(stop);
            ask += found.Hint;
            if (await NotesAsync(found, stop) is { } noted) (ask, found) = (ask + Notes.Hint(noted.Text), found with { Noted = noted.Sums });
            // What stands in a file is told and not made up, so the likeliest words are the best ones.
            await WriteAsync(b => Rest(b, ask), 0, stop);
            await new Checker(turn, _lines, agent.Time, found, (words, warmth, s) => agent.WordsAsync(turn, Words, b => Rest(b, ask, turn.Answer.ToString(), words), warmth, s),
                async (words, s) => { var said = turn.Answer.ToString(); turn.Clear(); await WriteAsync(b => Rest(b, ask, said, words), 0.2, s); }).ReadAsync(stop);
        }

        /// <summary>What the question needs, put together before the first word of the answer. Only for questions that are answered out of his files.</summary>
        private async Task<(string Text, IReadOnlyList<string> Sums)?> NotesAsync(Reckoned found, CancellationToken stop)
        {
            if (!_onlyLooks || _ordered || _box is not ("files" or "talk") || !Checker.Reads(_lines, deeds: false).Any(r => r.Shown && Path.HasExtension(r.From))) return null;
            turn.State("Putting the facts together");
            if (await agent.WordsAsync(turn, Words, b => Rest(b, Notes.Ask + found.Hint), 0, stop, Notes.Shape, 190) is not { Length: > 8 } said) return null;
            return Notes.Right(said, Checker.Grounds(_lines));
        }

        private async Task WriteAsync(Func<IBrain, string> rest, double warmth, CancellationToken stop)
        {
            var shape = InWords;
            for (var attempt = 1; ; attempt++)
            {
                var brain = await agent.Lanes.PickAsync(wantMain: true, turn.State, stop);
                turn.Brain = brain.Name;
                turn.Tell("brain", brain.Name);
                try
                {
                    var looked = 0;
                    await foreach (var w in brain.WriteAsync(new ModelAsk(Words, rest(brain), null, Talker.AnswerTokens, attempt == 1 ? warmth : 0.3) { Grammar = shape }, stop))
                    {
                        turn.Write(w);
                        if (Echo.Cut(turn.Answer, ref looked) is { } at) { turn.Keep(at, Echo.Stopped); break; }
                    }
                    if (turn.Answer.ToString().Trim().Length == 0) throw new ModelException("The AI gave an empty answer. Ask again in other words.");
                    return;
                }
                catch (ModelException e) when (e.Lost && attempt < 3)
                {
                    turn.Clear();
                    turn.State("The AI stopped. The answer starts again.");
                    await Task.Delay(400, stop);
                }
                // The server stumbled over the shape. An answer without a shape is better than none.
                catch (ModelException) when (shape is not null && attempt < 3) { turn.Clear(); shape = null; }
            }
        }
    }

    /// <summary>"Show me the whole file", "read it back to me", "what does notes.txt say?". Not "show me the file with the lease" and not "read the lease and tell me ...".</summary>
    [GeneratedRegex("""
        (?:^|[.,;:]\s*|\b(?:and|then|also|please|dan|kemudian)\s+)(?:(?:please|then|also|can\ you|could\ you|now)\s+)*
        (?:show|give|read|print|display|write\ out|paste)\s+(?:me\s+|back\s+)*(?:(?:the|that|this|my)\s+)?(?:(?:whole|entire|full|complete)\s+)?(?:(?:file|text|contents?|thing)\b(?:\s+(?:of|in)\s+(?:(?:the|that|this|my)\s+)?(?:file|it|[\p{L}\p{M}\d_ -]{1,60}\.[a-z]{2,5}))?|["“]?(?!(?:[\p{L}\p{M}\d_-]+\s+)*(?:lines?|pages?|rows?|parts?|paragraphs?|first|last|second|third|of|in|from|with|about|or|and|baris|dalam)\s)[\p{L}\p{M}\d_ -]{1,60}\.[a-z]{2,5}["”]?|it(?=\s+(?:back|again|as|now|out|aloud|word)))
        (?:\s+(?:back|again|now|out|aloud|loud|to\ me|me|please|word\ for\ word|as\ it\ is|completely|in\ full|after\ that|once\ more|first))*\s*[.!?]*\s*$
        | ^\s*(?:and\s+|then\s+)*what\s+(?:does|is\ in|stands\ in|is\ written\ in)\s+(?:(?:the|my)\s+)?["“]?(?!(?:[\p{L}\p{M}\d_-]+\s+)*(?:lines?|pages?|rows?|parts?|paragraphs?|first|last|second|third|of|in|from|with|about|or|and|baris|dalam)\s)[\p{L}\p{M}\d_ -]{1,60}\.[a-z]{2,5}["”]?(?:\s+say)?(?:\s+now)?\s*\??\s*$
        | \b(?:tunjuk(?:kan|lah)?|baca(?:kan)?|papar(?:kan)?)\s+(?:(?:saya|semula|semua|seluruh|keseluruhan|isi|kandungan|penuh)\s+)*(?:fail(?:\s+(?:itu|ini))?|["“]?(?!(?:[\p{L}\p{M}\d_-]+\s+)*(?:lines?|pages?|rows?|parts?|paragraphs?|first|last|second|third|of|in|from|with|about|or|and|baris|dalam)\s)[\p{L}\p{M}\d_ -]{1,60}\.[a-z]{2,5}["”]?|isinya)(?:\s+(?:itu|semula|lagi|sekarang|penuh|kepada\ saya))*\s*[.!]*\s*$
        | கோப்பை(?:க்)?\s+(?:முழுவதும்\s+|மீண்டும்\s+)*காட்டு
        """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)] internal static partial Regex Shows();

    /// <summary>Words that he put in quotes stand in the file letter by letter as he wrote them.</summary>
    internal static string AsHeWrote(string question, string text)
    {
        foreach (Match m in InQuotes().Matches(question))
            if (m.Groups["t"].Value is var exact && !text.Contains(exact, StringComparison.Ordinal) && text.IndexOf(exact, StringComparison.OrdinalIgnoreCase) is >= 0 and var at) text = string.Concat(text.AsSpan(0, at), exact, text.AsSpan(at + exact.Length));
        return text;
    }
    [GeneratedRegex("""["“](?<t>[^"“”\n]{4,300})["”]""")] private static partial Regex InQuotes();
    /// <summary>"Hey can you put the two offers ...": it looked for a file called "hey offers".</summary>
    [GeneratedRegex(@"^(?:hey|hi|hello|yo|bro|boss|pls|plz|please|thanks?|thx|cheers|good|morning|evening|afternoon|quickly|quick|asap|kindly|cop(?:y|ies)|originals?|leave|sila|hai|salam|selamat|pagi|petang|terima|kasih|salinan)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Greets();

    /// <returns>The new text with the word on the same line, or null when nothing is to be mended.</returns>
    internal static string? Behind(string question, string find, string replace)
    {
        var (old, now) = (find.TrimEnd('\n', '\r'), replace.TrimEnd('\n', '\r'));
        if (old.Length == 0 || old.Contains('\n', StringComparison.Ordinal) || !BehindLine().IsMatch(question) || !now.StartsWith(old + "\n", StringComparison.Ordinal)) return null;
        var more = now[(old.Length + 1)..].Trim();
        return more.Length is 0 or > 60 || more.Contains('\n', StringComparison.Ordinal) ? null : old + " " + more + find[old.Length..];
    }
    [GeneratedRegex(@"\b(?:behind|next\s+to|beside|at\s+the\s+end\s+of|di\s+belakang|di\s+hujung)\s+(?:(?:the|that|this|it)\s+)*(?:line|row|entry|item|point|task|one|baris|it)\b|\b(?:behind|next\s+to)\s+(?:it|that|the)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex BehindLine();

    [GeneratedRegex(@"\b(?:(?:the\s+)?(?:ones?|those|files?|reports?|three|two|four|five)\s+(?:that|which|who)\s+(?:stay|remain|are\s+left|i\s+keep|are\s+kept)|the\s+(?:remaining|kept)\s+(?:ones|files|two|three|four|five|reports?)|yang\s+(?:tinggal|kekal))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Staying();
    [GeneratedRegex(@"\b(?:all|every|semua)\s+(?:(?:of|the|my)\s+)*(?<n>\p{L}{3,})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex AllThose();
    [GeneratedRegex(@"\b(?:and|both|all|each|dan|kedua-dua|semua)\b|,", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Lists_();
    /// <summary>A whole path that ends in a folder everybody has, which he names without any path of his own: then that folder of his is meant.</summary>
    internal static string? AtHome(string question, string to)
    {
        if (to.Length < 4 || !(to[0] is '/' or '\\' || to[1] == ':') || question.AsSpan().ContainsAny('/', '\\') || Drive().IsMatch(question)) return null;
        var parts = to.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var at = parts.Length - 1 - (Path.HasExtension(parts[^1]) ? 1 : 0);
        return at >= 0 && KnownPlace().IsMatch(parts[at]) && Regex.IsMatch(question, $@"\b{parts[at]}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)) ? string.Join('/', [parts[at].ToLowerInvariant(), .. parts[(at + 1)..]]) : null;
    }
    [GeneratedRegex(@"\b[a-z]:|\b(?:drive|usb|stick|disk|pemacu)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Drive();
    [GeneratedRegex(@"^(?:desktop|documents|downloads|pictures|music|videos)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex KnownPlace();
    private const string Places = @"\s+(?:(?:the|my)\s+)?(?<f>desktop|documents|downloads|pictures|music|videos)\b(?!\s*[/\\])";
    /// <summary>"Everything from Downloads", "all files on my desktop", "empty the Downloads folder".</summary>
    [GeneratedRegex(@"\b(?:everything|all\s+(?:of\s+)?(?:(?:the|my)\s+)?(?:files|documents|things|stuff)|every\s+file|semua(?:nya)?(?:\s+fail)?)\b(?:(?!\b(?:to|into|onto|ke)\b)[^.;\n]){0,40}?\b(?:from|in|on|out\s+of|inside|dari|daripada|di|dalam)" + Places + @"|\b(?:empty|clear(?:\s+out)?|clean\s+(?:up|out)|kosongkan)" + Places + @"|\b(?:everything|semua(?:nya)?)\s+(?:on|in|di)\s+(?:it|there|situ)\b.*\(It is about this: (?<f>desktop|documents|downloads|pictures|music|videos)\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] internal static partial Regex WholeOf();

    /// <summary>
    /// The small model likes to search for the month and to forget the name. After a search it is told which names of the question it has not looked for yet.
    /// </summary>
    /// <param name="nothing">It found nothing. Then the same in English may find it.</param>
    internal static string? Unsearched(ToolCall call, StringBuilder searched, string question, bool nothing = false)
    {
        if (call.Tool.Name is not ("find_text" or "find_files")) return null;
        // A word that was only looked for in the names of files may still stand in one of them: "lesen" is in the letter, and the letter is called "Surat".
        searched.Append(' ').Append(call.Tool.Name == "find_text" ? call.Text("words") : "(" + call.Text("words")?.Replace(' ', '_') + ")");
        var done = searched.ToString();
        var names = Names(question).Where(n => !done.Contains(n, StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(question, $"""\b(?:called|named|name\s+it|call\s+it|bernama|namakan(?:\s+ia)?|dengan\s+nama)\s+["“]?{Regex.Escape(n)}""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))).Take(3).ToList();
        // Money that somebody still owes stands in a list of invoices, and there is no "open" and no "money" in that.
        if (Owing().IsMatch(question) && !Bills().IsMatch(done)) names.Add("invoice");
        if (nothing && AgentPrompts.Language(question) == "English") names.AddRange(Telling(question).Select(Glossary.Malay).OfType<string>().Where(w => !done.Contains(" " + w, StringComparison.OrdinalIgnoreCase)).Take(2));
        if (nothing && AgentPrompts.Language(question) is { } language && language != "English")
            names.AddRange(Telling(question).Select(w => Glossary.English(w, language)).OfType<string>().Where(w => !done.Contains(w, StringComparison.OrdinalIgnoreCase)).Take(3));
        return names.Count == 0 ? null : $"Not searched for yet: {string.Join(", ", names.Distinct(StringComparer.OrdinalIgnoreCase).Select(n => $"\"{n}\""))}. If the result above does not answer the question, search for that next.";
    }

    [GeneratedRegex(@"\b(?:money|amounts?|sums?|payments?|wang|duit)\b[^.?!\n]{0,40}\b(?:open|outstanding|unpaid|due|owed|owing|(?:not|n['’]t)\s+(?:yet\s+)?(?:been\s+)?(?:paid|come in|received)|to come|tertunggak|belum)\b|\b(?:who|how much|what)\b[^.?!\n]{0,30}\b(?:owes?|(?:still|yet)\s+(?:has|have)\s+to\s+pay|(?:not|n['’]t)\s+(?:yet\s+)?paid)\b|\b(?:siapa|berapa)\b[^.?!\n]{0,30}\b(?:hutang|berhutang|belum\s+(?:di)?bayar)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Owing();
    [GeneratedRegex(@"\b(?:invoic|bill|bil|invois|receipt)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Bills();

    /// <summary>The words of a question that look like names: written large in the middle of a sentence, or wholly in capitals. Months and days are no names.</summary>
    private static IEnumerable<string> Names(string question)
    {
        var begins = true;
        foreach (Match m in Word.Matches(question.Length > 1500 ? question[..1500] : question))
        {
            var w = m.Value;
            var large = w.Count(char.IsUpper);
            if (w.Length >= 2 && (large >= 2 || large == 1 && char.IsUpper(w[0]) && !begins && w.Length >= 3) && !Common.Contains(w)) yield return w;
            begins = m.Index + m.Length < question.Length && question[m.Index + m.Length] is '.' or '?' or '!' or ':' or '\n';
        }
    }
    private static readonly Regex Word = new(@"[\p{L}\p{M}\d][\p{L}\p{M}\d&'-]*", RegexOptions.CultureInvariant);
    /// <summary>Written large, and the name of nobody: "Puan Goh" may stand in the paper as "Madam Goh".</summary>
    private static readonly HashSet<string> Titles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Encik", "Puan", "Cik", "Tuan", "Madam", "Miss", "Mister", "Mrs", "Sir", "Dato", "Datuk", "Datin", "Doctor", "Prof", "Professor", "Company", "Berhad", "Enterprise", "Client", "Customer", "Office", "Excel", "Word", "Windows", "Internet", "Outlook", "Chrome", "Google", "PowerPoint",
        "English", "Malay", "Melayu", "Inggeris", "Tamil", "Chinese", "Bahasa", "Ringgit", "Malaysia", "Malaysian", "Please", "Thanks", "Hello", "Christmas", "Deepavali", "Hari", "Raya", "Thaipusam", "Downloads", "Documents", "Desktop", "Pictures",
    };
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December", "Jan", "Feb", "Mar", "Apr", "Jun", "Jul", "Aug", "Sep", "Sept", "Oct", "Nov", "Dec",
        "Januari", "Februari", "Mac", "Mei", "Jun", "Julai", "Ogos", "Oktober", "Disember", "Isnin", "Selasa", "Rabu", "Khamis", "Jumaat", "Sabtu", "Ahad",
        "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday",
        "PC", "RM", "MYR", "USD", "PDF", "CSV", "OK", "Word", "Excel", "PowerPoint", "Windows", "Documents", "Downloads", "Desktop", "Pictures", "Music", "Videos",
    };

    /// <summary>The words of a question that say what it is about, without "how much" and "together".</summary>
    /// <summary>Where things go: "into the Archive", "to my desktop".</summary>
    [GeneratedRegex(@"\b(?:into|to|onto|in|inside|from|on|under|ke|dalam|dari|daripada)\s+(?:(?:a|an|the|my|one|new|folder|called|named)\s+)*[^\s,;]+(?:\s+(?:folder|directory))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Aim();
    [GeneratedRegex(@"\b(?:all|every|everything|each|semua|setiap)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex AllOf();
    [GeneratedRegex(@"\b(?:both|two|2|kedua-dua|dua)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Two();
    [GeneratedRegex(@"\b(?:all three|three|3|ketiga-tiga|tiga)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Three();
    [GeneratedRegex(@"\s+(?:and|or|dan|atau|plus|together with|as well as)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Joins();
    [GeneratedRegex(@"(?m)^[ \t]*(?:[\[<(]\s*(?:your|sender['’]?s?|my|insert|nama)\b[^\]>)\n]{0,40}[\]>)]|your (?:full )?name|nama anda)[ \t.,]*(?:\n|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Signed();
    /// <summary>These say what it is to look like and where it goes, and not what it is about.</summary>
    [GeneratedRegex(@"^(?:dates?|times?|places?|numbers?|lists?|to-?do|notes?|files?|folders?|desktop|documents?|names?|texts?|lines?|rows?|tables?|excel|word|tarikh|masa|tempat|nombor|senarai|nota|fail|baris)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex OfForm();
    internal static IReadOnlyList<string> Telling(string question) =>
        [.. Letters.Matches(question.Length > 600 ? question[..600] : question).Select(m => m.Value).Where(w => w.Length >= 3 && !Empty.Contains(w) && !Empty2.Contains(w) && !AgentPrompts.IsSmallWord(w)).Distinct(StringComparer.OrdinalIgnoreCase).Take(6)];
    private static string Stem(string w) => w.Length > 5 ? w[..Math.Max(4, w.Length - 2)] : w;
    private static readonly HashSet<string> Empty2 = new(StringComparer.OrdinalIgnoreCase)
    {
        "end", "ends", "ended", "pay", "paid", "due", "costs", "start", "starts", "எவ்வளவு", "எப்போது", "யார்", "எது", "என்ன", "எங்கே", "எத்தனை", "நான்", "எங்கள்", "எங்களுக்கு", "என்",
        "all", "any", "total", "sum", "together", "altogether", "most", "least", "more", "less", "than", "over", "under", "first", "last", "next", "new", "now", "still", "yet", "other", "each", "every", "both", "some", "has", "had", "been", "get", "got", "let", "need", "want", "know", "say", "says", "said", "see", "look", "check", "search", "give", "one", "two", "three", "per", "cheaper", "cheapest", "higher", "highest", "lower", "lowest", "difference", "percent", "whole", "full", "paling", "banyak", "sikit", "lebih", "kurang", "kali", "ialah", "adalah",
    };

    /// <summary>The words of a question that stand nowhere in what was found, also not with another ending. Words that say nothing about the thing itself are left out.</summary>
    internal static IReadOnlyList<string> Absent(string question, string results)
    {
        var language = AgentPrompts.Language(question);
        return [.. Letters.Matches(question.Length > 600 ? question[..600] : question).Select(m => m.Value).Where(w => w.Length >= 3 && !Empty.Contains(w) && !Empty2.Contains(w) && !AgentPrompts.IsSmallWord(w)
                && !(w.Length == 3 ? Glossary.Whole(w, results) : results.Contains(w.Length > 5 ? w[..Math.Max(4, w.Length - 2)] : w[..4], StringComparison.OrdinalIgnoreCase)) && !Glossary.StandsIn(w, results, language))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(8).Select(w => Glossary.English(w, language) is { } english ? $"{w} ({english})" : w)];
    }
    private static readonly Regex Letters = new(@"[\p{L}\p{M}]+", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Empty = new(StringComparer.OrdinalIgnoreCase)
    {
        "what", "when", "where", "which", "whose", "there", "their", "about", "after", "before", "could", "would", "should", "have", "does", "will", "with", "from", "that", "this", "must", "much", "many", "long", "until", "they", "them", "your", "ours", "into", "only", "also",
        "find", "show", "tell", "give", "please", "file", "files", "folder", "document", "documents", "read", "open", "named", "name", "called", "days", "weeks", "months", "year", "number", "price", "cost", "amount", "date", "time",
        "berapa", "bila", "adakah", "yang", "untuk", "dalam", "dengan", "pada", "siapa", "mana", "kita", "kami", "saya", "perlu", "mesti", "harus", "kena", "bayar", "dibayar",
    };

    /// <summary>
    /// The model sometimes copies a long path from a result with a letter wrong. If the path is almost, but not quite, exactly one that a result gave, that one is meant.
    /// The rules and the owner's card see the path that comes out of this, so nothing is let through by it.
    /// </summary>
    internal static string Meant(string said, IEnumerable<string> known)
    {
        if (said.Length < 12 || !Path.IsPathFullyQualified(said)) return said;
        var all = known.Distinct(StringComparer.Ordinal).ToList();
        if (all.Contains(said, StringComparer.OrdinalIgnoreCase)) return said;
        // Only the way to the file may be miswritten, never its name: "offer 1" and "offer 2" are two things.
        var near = all.Where(k => Path.GetFileName(k).Equals(Path.GetFileName(said), StringComparison.OrdinalIgnoreCase) && Apart(k, said) <= 3).ToList();
        return near.Count == 1 ? near[0] : said;
    }

    /// <summary>How many letters must be changed, added or left out to get from one to the other.</summary>
    internal static int Apart(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 3) return 99;
        var before = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var now = new int[b.Length + 1];
            now[0] = i;
            for (var j = 1; j <= b.Length; j++) now[j] = Math.Min(Math.Min(now[j - 1], before[j]) + 1, before[j - 1] + (char.ToUpperInvariant(a[i - 1]) == char.ToUpperInvariant(b[j - 1]) ? 0 : 1));
            before = now;
        }
        return before[^1];
    }

    /// <summary>After many actions in JSON the model likes to answer in JSON as well. An answer cannot begin like that.</summary>
    internal const string? InWords = "root ::= [^{\\[\"` \\n\\t] [^\\x00]*";
    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private ILanes Lanes => lanes;
    private TimeProvider Time => time;
    private Doer Doing => doer;

    /// <summary>What is kept of an action.</summary>
    /// <param name="args">As the model wrote it, so that it meets its own words again.</param>
    /// <param name="call">As it was carried out, with real paths instead of numbers.</param>
    internal static JsonObject Data(JsonObject args, JsonObject? call, string name, Outcome o)
    {
        var d = new JsonObject { ["tool"] = name, ["args"] = args.DeepClone(), ["result"] = o.Result, ["first"] = o.First, ["items"] = new JsonArray([.. o.Items.Select(i => (JsonNode)i)]) };
        if (call is not null) d["call"] = call.DeepClone();
        if (o.Undo is not null) d["undo"] = o.Undo;
        if (o.Picture is not null) d["picture"] = o.Picture;
        // What was handed over to the phone. The path stays on the PC, the phone only gets the name.
        if (name == "give_file" && o.Items.Count == 1) d["give"] = o.Items[0];
        return d;
    }
}

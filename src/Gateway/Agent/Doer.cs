using System.Text.Json.Nodes;

namespace PcRemote.Gateway;

/// <param name="Line">What the owner reads in the chat.</param>
/// <param name="Result">What the model reads.</param>
public sealed record Outcome(string Line, string Result, int First, IReadOnlyList<string> Items, string? Undo, string? Picture = null, JsonObject? Back = null);

/// <summary>May a file that is there already be written anew? Yes: he asked for that, or it is the AI's own file of this chat. No: refused once, with a hint. Ask: he decides.</summary>
public enum Over { Yes, No, Ask }

/// <summary>
/// The only way from a wish to a deed, for the AI and for saved buttons alike:
/// first the plan, then the judge, then the owner if the judge says so, then the log, and only then it happens.
/// </summary>
public sealed class Doer(IToolbox toolbox, Approvals approvals, Trust trust, Undoer undoer, ChainedLog log, Pictures? pictures = null)
{
    public Task<IReadOnlyList<(string Path, bool Folder)>?> ExactAsync(string name, string? folder, CancellationToken stop)
    {
        log.Write("look", $"Looking whether there is {PathRules.Cut(name)}{(folder is null ? "" : $" in {PathRules.Cut(folder)}")}");
        return toolbox.ExactAsync(name, folder, stop);
    }

    public Task<IReadOnlyList<string>?> NumberedAsync(string noun, string? folder, CancellationToken stop)
    {
        log.Write("look", $"Looking for everything called {PathRules.Cut(noun)} with a number{(folder is null ? "" : $" in {PathRules.Cut(folder)}")}");
        return toolbox.NumberedAsync(noun, folder, stop);
    }

    public Task<IReadOnlyList<string>?> InsideAsync(string words, CancellationToken stop)
    {
        log.Write("look", $"Looking inside files for {PathRules.Cut(words)}");
        return toolbox.InsideAsync(words, stop);
    }

    public Task<IReadOnlyList<string>?> LikeAsync(string words, CancellationToken stop)
    {
        log.Write("look", $"Looking for files whose name holds {PathRules.Cut(words)}");
        return toolbox.LikeAsync(words, stop);
    }

    /// <summary>Shows him the mail, waits for his tap, and sends exactly what stands on the card then.</summary>
    /// <returns>sent, unknown, failed, no, late or again, the mail as it was last, what he wants changed, and why it was not sent.</returns>
    public async Task<(string State, Draft Mail, string? Say, string? Why)> MailAsync(TurnContext turn, PostBox post, Draft draft, string? named, IReadOnlyList<string> doubt, CancellationToken stop)
    {
        var taken = draft;
        string? Check(JsonObject? changed) { try { taken = post.Take(draft, changed); return null; } catch (RefusedException e) { return e.Message; } }
        turn.State("Waiting for your tap");
        var reply = await approvals.AskAsync(turn, "Send this email", [$"From: {draft.From}", $"To: {string.Join(", ", draft.To)}", $"Subject: {draft.Subject}"], "It goes out only when you tap Send, exactly as it stands here.", stop, doubt: doubt, draft: draft.ToJson(post.View().Select(a => a.Address)), check: Check, wait: TimeSpan.FromMinutes(30));
        if (reply.Yes is not true) return (reply.Yes is null ? "late" : reply.Say is { Length: > 0 } ? "again" : "no", taken, reply.Say, reply.Yes is null ? "He did not answer." : "The owner said no.");
        turn.State("Sending the email");
        // Not stopped in the middle: once he has said yes, it goes out or it does not, and he hears which.
        try { var (gone, why) = await post.SendAsync(taken, named, CancellationToken.None); return (gone switch { Gone.Sent => "sent", Gone.Unknown => "unknown", _ => "failed" }, taken, null, why); }
        catch (RefusedException e) { return ("failed", taken, null, e.Message); }
    }

    /// <summary>The whole content of a file that goes with a mail, as it is now.</summary>
    public async Task<Enclosed> FetchAsync(TurnContext turn, string path, long room, CancellationToken stop)
    {
        var name = path.Split('/', '\\')[^1];
        turn.State($"Taking {PathRules.Cut(name)}");
        log.Write("look", $"Taking {PathRules.Cut(path)} for an email");
        try { return new Enclosed(name, path, await toolbox.BytesAsync(path, room, stop)); }
        catch (PipeException e) { throw new RefusedException(e.Message); }
    }

    /// <param name="outside">The conversation holds text that others may have written.</param>
    /// <param name="first">The number for the first thing in a list.</param>
    /// <param name="room">How many letters the result may have.</param>
    /// <param name="doubt">Numbers and dates it would write into a file, though they stand nowhere. Then the owner is asked in any case.</param>
    /// <param name="sure">The watcher found that he asked for exactly this.</param>
    /// <param name="careful">Why the watcher wants the owner to look at it in any case.</param>
    public async Task<Outcome> DoAsync(TurnContext turn, ToolCall call, bool outside, int first, int room, CancellationToken stop, IReadOnlyList<string>? doubt = null, string? careful = null, bool sure = false, Over over = Over.Yes, bool keep = true)
    {
        turn.State(call.Say());
        try
        {
            if (call.Tool.Name == "undo")
            {
                var last = undoer.Last(turn.Chat) ?? throw new RefusedException("Nothing was changed in this chat that could be undone.");
                var result = await undoer.UndoAsync(turn.Chat, last.N, stop);
                return new Outcome($"{call.Say()}: {result.TrimEnd('.')}", $"{last.Text}. {result}", 0, [], null, Back: result == "Undone." && last.Data is not null ? JsonNode.Parse(last.Data) as JsonObject : null);
            }
            if (call.Tool.Level == 0)
            {
                // No log, no action.
                log.Write("look", call.Say());
                var seen = await toolbox.RunAsync(call, first, room, stop);
                return new Outcome($"{call.Say()}: {seen.Brief}", seen.Text, first, seen.Items, null);
            }
            return await ChangeAsync(turn, call, outside, doubt ?? [], careful, sure, over, keep, stop);
        }
        catch (Exception e) when (e is PipeException or RefusedException) { return new Outcome($"{call.Say()}: {e.Message}", "Not done. " + e.Message + (e.Message.Contains("closed to the AI", StringComparison.Ordinal) ? " This is final, and there is no other way to it. Use answer now, and tell him that it is closed to you." : ""), 0, [], null); }
    }

    private async Task<Outcome> ChangeAsync(TurnContext turn, ToolCall call, bool outside, IReadOnlyList<string> doubt, string? careful, bool sure, Over over, bool keep, CancellationToken stop)
    {
        var name = call.Tool.Name;
        var (say, why) = Judge.On(call.Tool, new Facts(outside, trust.Uses(name)));
        if (say == Say.Never) throw new RefusedException(why);
        if (say == Say.Tap && call.Tool.Level == 1 && sure && !trust.Strict) (say, why) = (Say.Go, "You asked for exactly this, and it can be undone.");
        // He has said yes to all of this kind in this message. That holds only for what he asked for in so many words.
        if (say == Say.Tap && sure && turn.YesToAll.Contains(name)) (say, why) = (Say.Go, "You said yes to all of these in this message.");
        if (say == Say.Go && doubt.Count > 0) (say, why) = (Say.Tap, "This can be undone. It asks because of the numbers below.");
        var plan = await toolbox.PlanAsync(call, stop);
        // The AI wants to write a file anew that is there already. He loses nothing, because the old one is kept, but it is not what he asked for.
        if (call.Tool.Name == "write_file" && over != Over.Yes && plan.Lines.Any(l => l.StartsWith("Replace ", StringComparison.Ordinal)))
        {
            if (over == Over.No) throw new RefusedException($"{Path.GetFileName((call.Text("file") ?? "").Replace('\\', '/'))} is there already, and he did not ask to write it anew. To add something use add_to_file, to change words use edit_file.");
            careful = $"That file is there already. It would be written anew, and the old one kept.";
        }
        if (careful is not null) (say, why) = (say == Say.Go ? Say.Tap : say, say == Say.Go ? careful : $"{careful} {why}".Trim());
        JsonObject? proof = null;
        // An administrator helper that asks for no signature would be a fault, so it counts as a no.
        if (say == Say.Passkey && plan.Sign is null) throw new RefusedException("The administrator helper did not ask for a signature, so nothing was done.");
        if (say != Say.Go)
        {
            turn.State(say == Say.Tap ? "Waiting for your tap" : "Waiting for your face or finger");
            (var yes, proof, _, _) = await approvals.AskAsync(turn, call.Say(), plan.Lines, why, stop, plan.Id, say == Say.Passkey ? plan.Sign : null, doubt, all: say == Say.Tap && sure && careful is null ? name : null);
            if (yes is not true) return new Outcome($"{call.Say()}: {(yes is null ? "you did not answer" : "you said no")}", "Not done. The owner said no. Do not try it in another way. Use answer now.", 0, [], null);
            turn.State(call.Say());
        }
        var whole = string.Join(" / ", plan.Lines.Take(20)).ReplaceLineEndings(" ");
        log.Write("change", whole.Length > 900 ? whole[..900] + "…" : whole);
        Carried done;
        try { done = await toolbox.CarryOutAsync(call, plan, proof, stop); }
        catch (PipeException e) when (call.Tool.Where == "hands" && e.Begun)
        {
            // The helper was ended while it worked. Whether it was done must not stay a riddle.
            turn.State("Looking what became of it");
            var (line, told, undo) = await toolbox.FateAsync(plan.Id) switch
            {
                "done" => ("done, although the helper was ended right after it", "Done.", plan.Id),
                "back" => ("cut off, and everything was put back as it was", "Not done. The helper was ended in the middle, and everything was put back as it was.", null),
                "part" => ("cut off, and not everything could be put back", "Not done as planned. The helper was ended in the middle, and not everything could be put back. Tell him to look at it.", plan.Id),
                _ => ("cut off, and it is not known whether it was done", "It is not known whether this was done, because the helper was ended in the middle. Do not do it again. Tell him to look.", (string?)null),
            };
            log.Write("change", $"{call.Say()}: {line}");
            return new Outcome($"{call.Say()}: {line}", told, 0, [], undo);
        }
        // He asked for a sum and not for files. What the script left behind goes again, and only its words count.
        if (name == "run_script" && !keep && done.Undo is { } made)
            try { await toolbox.UndoAsync(made, stop); done = done with { Undo = null, Brief = "it ran", Text = done.Text.Split("\nNew files:\n")[0] + "\n(It also made files. They were not kept, because he asked for none.)" }; }
            catch (PipeException) { /* Then they stay, and the answer names them. */ }
        if (say == Say.Tap) trust.Good(name);
        return new Outcome($"{call.Say()}: {done.Brief}", done.Text, 0, [], done.Undo, done.Picture is { } p ? pictures?.Keep(p) : null);
    }
}

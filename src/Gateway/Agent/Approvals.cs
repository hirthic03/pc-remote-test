using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>Things that wait for the owner's tap. Each can be answered once, by the signed-in phone, and only for a short time.</summary>
public sealed class Approvals(ChainedLog log, TimeProvider time)
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(10);
    private readonly Lock _gate = new();
    private (string Id, bool Sign, Func<JsonObject?, string?>? Check, TaskCompletionSource<Reply> Answer)? _open;

    /// <param name="Yes">Null: nobody answered.</param>
    /// <param name="Proof">The signature, for what needs one. Whoever carries it out checks it, not we.</param>
    /// <param name="All">And to all others of the same kind in this message.</param>
    /// <param name="Say">What he wants changed first. Only with a no.</param>
    public sealed record Reply(bool? Yes, JsonObject? Proof, bool All = false, string? Say = null);

    /// <summary>Shows the owner exactly what would happen, and waits. No answer is a no.</summary>
    /// <param name="sign">What the passkey must sign, or null when a tap is enough.</param>
    /// <param name="doubt">What the owner should look at twice.</param>
    /// <param name="draft">A mail that he can change on the card.</param>
    /// <param name="check">Takes what he changed, and says what is wrong with it.</param>
    /// <param name="wait">How long it waits for him.</param>
    /// <param name="all">The tool for which he may say yes to all of the same kind in this message, or null.</param>
    public async Task<Reply> AskAsync(TurnContext turn, string title, IReadOnlyList<string> lines, string why, CancellationToken stop, string? planId = null, JsonObject? sign = null, IReadOnlyList<string>? doubt = null, string? all = null, JsonObject? draft = null, Func<JsonObject?, string?>? check = null, TimeSpan? wait = null)
    {
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        var answer = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var life = sign?["seconds"]?.GetValue<int>() is { } seconds ? TimeSpan.FromSeconds(seconds) : wait ?? Life;
        lock (_gate) _open = (id, sign is not null, check, answer);
        turn.Tell("ask", title, new JsonObject { ["id"] = id, ["lines"] = new JsonArray([.. lines.Select(l => (JsonNode)l)]), ["why"] = why, ["doubt"] = new JsonArray([.. (doubt ?? []).Select(d => (JsonNode)d)]), ["until"] = (time.GetUtcNow() + life).ToString("O", System.Globalization.CultureInfo.InvariantCulture), ["plan"] = planId, ["sign"] = sign?.DeepClone(), ["all"] = all is not null && sign is null, ["draft"] = draft?.DeepClone() });
        var reply = new Reply(null, null);
        try { reply = await answer.Task.WaitAsync(life, time, stop); }
        catch (TimeoutException) { /* Nobody answered. */ }
        finally
        {
            lock (_gate) _open = null;
            turn.Tell("answered", reply.Yes switch { true => "yes", false => "no", null => "too late" }, new JsonObject { ["id"] = id });
        }
        if (reply is { Yes: true, All: true } && all is not null && sign is null) turn.YesToAll.Add(all);
        log.Write("approval", $"{title}: {reply.Yes switch { true => sign is null ? reply.All ? "yes to all of these" : "yes" : "signed", false => "no", null => "no answer" }}");
        return reply;
    }

    /// <summary>A draft that he changed himself is looked at before his yes counts. Then he can put right what is wrong, and the card stays.</summary>
    /// <returns>What is wrong with it, or null.</returns>
    public string? Wrong(string id, JsonObject? draft) { lock (_gate) return _open is { Check: { } check } o && o.Id == id ? check(draft) : null; }

    public bool Answer(string id, bool yes, JsonObject? proof = null, bool all = false, string? say = null)
    {
        lock (_gate) return _open is { } o && CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(o.Id), System.Text.Encoding.UTF8.GetBytes(id))
            // A tap alone is never enough where a signature is asked for.
            && !(yes && o.Sign && proof is null) && o.Answer.TrySetResult(new Reply(yes, proof, all, yes ? null : say));
    }
}

/// <summary>Remembers how often a tool did well. One undo sets it back to nothing.</summary>
public sealed class Trust(AppPaths paths)
{
    private readonly Lock _gate = new();
    private Dictionary<string, int>? _uses;

    /// <summary>He wants to be asked before every change, also before one that he asked for in so many words and that can be undone.</summary>
    public bool Strict
    {
        get => File.Exists(paths.AskFirst);
        set { if (value) AtomicFile.Write(paths.AskFirst, "1"u8.ToArray()); else File.Delete(paths.AskFirst); }
    }

    private Dictionary<string, int> Read()
    {
        try { return _uses ??= AtomicFile.ReadOrNull(paths.Trust) is { } b ? JsonSerializer.Deserialize(b, GatewayJson.Default.DictionaryStringInt32) ?? [] : []; }
        // Unreadable means unknown, and unknown means that it asks.
        catch (JsonException) { return _uses = []; }
    }

    public int Uses(string tool) { lock (_gate) return Read().GetValueOrDefault(tool); }
    public void Good(string tool) => Set(tool, Uses(tool) + 1);
    public void Reset(string tool) => Set(tool, 0);
    private void Set(string tool, int n) { lock (_gate) { Read()[tool] = n; AtomicFile.Write(paths.Trust, JsonSerializer.SerializeToUtf8Bytes(_uses!, GatewayJson.Default.DictionaryStringInt32)); } }
}

/// <summary>Takes back something that was done in a chat, for the button on the phone and for the words "undo that".</summary>
public sealed class Undoer(ChatStore chats, IToolbox toolbox, Trust trust, ChainedLog log)
{
    public async Task<string> UndoAsync(string chat, long n, CancellationToken stop)
    {
        if (chats.Line(chat, n) is not { UndoId: { } id } line) throw new RefusedException("There is nothing to undo here.");
        log.Write("undo", line.Text);
        var said = await toolbox.UndoAsync(id, stop);
        var data = (JsonObject)JsonNode.Parse(line.Data!)!;
        // What could only be taken back in part can be tried again later.
        if (said == "Undone.") data["undone"] = true;
        if (data["tool"]?.GetValue<string>() is { } tool) trust.Reset(tool);
        chats.Change(chat, n, line.Text.EndsWith(')') && line.Text.Contains(" (Undone", StringComparison.Ordinal) ? line.Text : $"{line.Text} ({said.TrimEnd('.')})", data.ToJsonString());
        return said;
    }

    public ChatLine? Last(string chat) => chats.Lines(chat, int.MaxValue).LastOrDefault(l => l.UndoId is not null);
}

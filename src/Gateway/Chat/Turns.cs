using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Serialization;

namespace PcRemote.Gateway;

/// <param name="Kind">text: words of the answer. clear: the answer starts anew. state: what is going on. step: something was carried out. ask: something waits for the owner's yes. answered: that is settled. done, failed: the end.</param>
public sealed record TurnEvent([property: JsonPropertyName("n")] long N, [property: JsonPropertyName("chat")] string Chat, [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("text")] string Text, [property: JsonPropertyName("data")] System.Text.Json.Nodes.JsonNode? Data = null);

/// <summary>What the one who does the work may tell the phone.</summary>
public sealed class TurnContext(string chat, Action<string, string, System.Text.Json.Nodes.JsonNode?> tell, Func<string, System.Text.Json.Nodes.JsonObject, long>? keep = null)
{
    public string Chat => chat;
    public string? Brain { get; set; }
    /// <summary>The language of his whole message. One thing out of it, such as "Finance folder: move it", may not show it any more.</summary>
    public string? Language { get; set; }
    /// <summary>The main brain is at work, which reads and thinks faster.</summary>
    public bool OnMain { get; set; }
    /// <summary>Everything the owner has seen as the answer so far.</summary>
    public StringBuilder Answer { get; } = new();
    /// <summary>What the check of the answer found. It is kept with the answer.</summary>
    public System.Text.Json.Nodes.JsonObject? Proof { get; set; }
    /// <summary>What was carried out for this question so far.</summary>
    public List<(string Text, System.Text.Json.Nodes.JsonObject Data)> Steps { get; } = [];
    /// <summary>What the watcher stopped, with the reason. It is kept with the answer, so he can see what the AI wanted.</summary>
    public List<string> Stopped { get; private init; } = [];
    /// <summary>Tools to which he has said "yes, and all others like this" for this one message.</summary>
    public HashSet<string> YesToAll { get; private init; } = [];
    public void Stop(string what) { Stopped.Add(what); tell("watch", what, null); }
    /// <summary>One thing out of a message with several. What happens is shown at once, but its answer is collected here.</summary>
    public TurnContext Part() => new(chat, (kind, text, data) => { if (kind is not ("text" or "clear")) tell(kind, text, data); }, (text, data) => { var n = keep?.Invoke(text, data) ?? 0; Steps.Add((text, data)); return n; }) { Stopped = Stopped, YesToAll = YesToAll };
    public void Write(string words) { Answer.Append(words); tell("text", words, null); }
    /// <summary>Only the beginning of the answer stays, with a word about why.</summary>
    public void Keep(int letters, string why) { var said = Answer.ToString()[..letters].TrimEnd() + "\n\n" + why; Clear(); Write(said); }
    /// <summary>The answer starts anew: what was shown of it is taken back.</summary>
    public void Clear() { Proof = null; if (Answer.Length > 0) { Answer.Clear(); tell("clear", "", null); } }
    /// <summary>Something was carried out. It is part of the conversation from now on, also if the rest of the answer fails.</summary>
    /// <returns>The number of the line in the conversation.</returns>
    public long Did(string text, System.Text.Json.Nodes.JsonObject data)
    {
        var n = keep?.Invoke(text, data) ?? 0;
        Steps.Add((text, data));
        tell("step", text, new System.Text.Json.Nodes.JsonObject { ["n"] = n, ["undo"] = data["undo"] is not null, ["picture"] = data["picture"]?.DeepClone(), ["give"] = data["give"] is { } g ? g.GetValue<string>().Split('/', '\\')[^1] : null });
        return n;
    }
    public void State(string text) => tell("state", text, null);
    public void Tell(string kind, string text, System.Text.Json.Nodes.JsonNode? data = null) => tell(kind, text, data);
}

public interface IWorker
{
    Task WorkAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, CancellationToken stop);
    /// <summary>Loads the AI and lets it read what is always the same, before the first question comes.</summary>
    Task WakeAsync(CancellationToken stop);
}

/// <summary>
/// One question at a time. The work goes on when the phone loses its connection or is locked, and the phone catches up when it is back.
/// </summary>
public sealed class Turns(ChatStore chats, IWorker worker, ILogger<Turns> logger) : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<TurnEvent> _events = [];
    private TaskCompletionSource _more = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? _stop;
    private Task _running = Task.CompletedTask;
    private long _n;
    private volatile bool _ending;

    public string? RunningIn { get; private set; }
    private int _listeners;
    /// <summary>How many pages are following right now. A page that is hidden or closed does not follow.</summary>
    public int Listeners => Volatile.Read(ref _listeners);
    /// <summary>begin, and then the kind of every event that is not just words.</summary>
    public event Action<string>? Happened;
    /// <summary>An answer was saved: the chat and the number of its line.</summary>
    public event Action<string, long>? Answered;
    /// <summary>The number of the last event before the question that is being answered now.</summary>
    public long Before { get; private set; }

    /// <summary>Returns the number of the last event before this question, or null when another question is still being answered.</summary>
    /// <param name="other">Who does the work, if not the AI: a saved button.</param>
    public long? TryStart(string chat, string text, IWorker? other = null)
    {
        lock (_gate)
        {
            if (RunningIn is not null) return null;
            chats.Add(chat, "you", text);
            RunningIn = chat;
            _events.Clear();
            _stop?.Dispose();
            _stop = new CancellationTokenSource();
            Before = _n;
            _wakeStop.Cancel();
            Happened?.Invoke("begin");
            var token = _stop.Token;
            _running = Task.Run(() => RunAsync(chat, other ?? worker, token), CancellationToken.None);
            return Before;
        }
    }

    public void Stop() { lock (_gate) _stop?.Cancel(); }

    private Task _waking = Task.CompletedTask;
    private CancellationTokenSource _wakeStop = new();

    /// <summary>The app was opened, so a question is likely. Returns at once.</summary>
    public void Wake()
    {
        lock (_gate)
        {
            if (!_waking.IsCompleted || RunningIn is not null) return;
            _wakeStop.Dispose();
            _wakeStop = new CancellationTokenSource();
            var stop = _wakeStop.Token;
            _waking = Task.Run(async () =>
            {
                try { await worker.WakeAsync(stop); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { /* A question came, and that goes first. */ }
                catch (Exception e) when (e is ModelException or PipeException) { /* The first question will say what is wrong. */ }
                catch (Exception e) { logger.LogError(e, "Waking the AI failed."); }
            });
        }
    }

    private async Task RunAsync(string chat, IWorker one, CancellationToken stop)
    {
        var turn = new TurnContext(chat, (kind, text, data) => Push(chat, kind, text, data), (text, data) => chats.Add(chat, "did", text, null, data.ToJsonString()));
        string kind = "done", why = "";
        try { await one.WorkAsync(turn, chats.Lines(chat, int.MaxValue), stop); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { why = _ending ? ChatStore.Unanswered.Trim('(', ')') : "Stopped."; }
        catch (Exception e) when (e is ModelException or PipeException or LogUnavailableException) { (kind, why) = ("failed", e.Message); }
        catch (Exception e)
        {
            logger.LogError(e, "A question could not be answered.");
            (kind, why) = ("failed", Api.DiskIsFull(e) ? "The disk of the PC is full, so it cannot go on." : "Something went wrong on the PC. The details are in its event log.");
        }
        long? saved = null;
        try
        {
            var said = turn.Answer.ToString().Trim();
            if (why.Length > 0) said = said.Length > 0 ? $"{said}\n\n({why})" : $"({why})";
            if (said.Length > 0 && chats.Exists(chat)) saved = chats.Add(chat, "ai", said, turn.Brain, turn.Proof?.ToJsonString());
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException)
        {
            logger.LogError(e, "An answer could not be saved.");
            (kind, why) = ("failed", Api.DiskIsFull(e) ? "The disk of the PC is full, so the answer could not be saved." : "The answer could not be saved on the PC.");
        }
        lock (_gate) RunningIn = null;
        Push(chat, kind, why, null);
        if (saved is { } n && kind == "done" && why.Length == 0) Answered?.Invoke(chat, n);
    }

    private void Push(string chat, string kind, string text, System.Text.Json.Nodes.JsonNode? data)
    {
        TaskCompletionSource wake;
        lock (_gate)
        {
            // Words that nobody has read apart are joined, so that a long answer stays a short list.
            if (kind == "text" && _events.Count > 0 && _events[^1] is { Kind: "text" } last && last.Text.Length < 400 && last.Chat == chat) _events[^1] = last with { N = ++_n, Text = last.Text + text };
            else _events.Add(new TurnEvent(++_n, chat, kind, text, data));
            (wake, _more) = (_more, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        wake.TrySetResult();
        // What needs a signature has an alert of its own, from the administrator helper.
        if (kind != "text") Happened?.Invoke(kind == "ask" && data?["sign"] is not null ? "sign" : kind);
    }

    /// <summary>
    /// Every event after the given number, and then each new one as it comes. Ends with the turn.
    /// A phone that comes back asks again from the start of the question and draws the answer anew, so nothing is missing and nothing is double.
    /// </summary>
    public async IAsyncEnumerable<TurnEvent> FollowAsync(long after, [EnumeratorCancellation] CancellationToken stop)
    {
        // Joined words grow while we read them: which entry we are in, and how much of it was sent.
        Interlocked.Increment(ref _listeners);
        using var leave = new Leaving(() => Interlocked.Decrement(ref _listeners));
        int entry = 0, sent = 0;
        lock (_gate) if (after > 0) entry = _events.FindIndex(e => e.N > after) is >= 0 and var i ? i : _events.Count;
        while (true)
        {
            Task wait;
            List<TurnEvent> news = [];
            bool over;
            lock (_gate)
            {
                for (; entry < _events.Count; entry++, sent = 0)
                {
                    var e = _events[entry];
                    if (e.Kind != "text") news.Add(e with { Data = e.Data?.DeepClone() });
                    else
                    {
                        if (e.Text.Length > sent) news.Add(e with { Text = e.Text[sent..] });
                        if (entry == _events.Count - 1) { sent = e.Text.Length; break; }
                    }
                }
                wait = _more.Task;
                over = RunningIn is null;
            }
            foreach (var e in news) yield return e;
            if (over && news.Count == 0) yield break;
            if (!over) await wait.WaitAsync(stop);
        }
    }

    private sealed class Leaving(Action work) : IDisposable { public void Dispose() => work(); }

    public void Dispose()
    {
        _ending = true;
        _stop?.Cancel();
        try { _running.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        _wakeStop.Cancel();
        _wakeStop.Dispose();
        _stop?.Dispose();
    }
}

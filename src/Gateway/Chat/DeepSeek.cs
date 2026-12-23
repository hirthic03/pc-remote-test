using System.Text.Json.Nodes;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>
/// Has DeepSeek ready when a hard question comes. If the owner has it loaded in Atomic Chat, that one is asked.
/// Else PC Remote wakes it itself, through the helper in his session, and lets it sleep again when it was not needed for a while.
/// The graphics card holds one big model at a time, so the quick AI leaves the card to it. Whatever else uses the card goes first.
/// </summary>
public sealed class DeepSeek(AtomicChat app, GatewayConfig config, AppPaths paths, IMachine machine, TimeProvider time, ModelNews? news = null) : IThinker
{
    private const string Absent = "DeepSeek can only be woken while you are signed in to Windows on the PC. Open the screen of the PC here in the app and sign in.";
    /// <summary>How long it stays awake without a sign from here. Asked again and again while it is needed.</summary>
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(90);
    internal TimeSpan Pause { get; init; } = TimeSpan.FromMilliseconds(700);
    internal TimeSpan CardPause { get; init; } = TimeSpan.FromSeconds(10);
    internal TimeSpan Longest { get; init; } = TimeSpan.FromMinutes(20);

    private Task<JsonNode?> HandsAsync(string verb, JsonObject body, CancellationToken stop) => Pipe.AskAsync(paths.Pipe("hands"), verb, body, TimeSpan.FromSeconds(45), Absent, stop);
    private JsonObject Want(TimeSpan keep = default) => new() { ["want"] = config.Thinker, ["keep"] = (int)keep.TotalSeconds };
    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public async Task<Glimpse> LookAsync(CancellationToken stop)
    {
        try { return new Glimpse((await app.FindAsync(stop)).Name, true, false, null); }
        catch (ModelException) { /* Not there. Then it is woken from here. */ }
        try
        {
            if (await HandsAsync("deep-look", Want(), stop) is not JsonObject s) return new Glimpse(null, false, true, "The helper on the PC gave no answer.");
            if (Text(s["state"]) == "awake") return new Glimpse(new Loaded(Text(s["model"])!, 0).Name, true, true, null);
            return Text(s["look"]?["model"]) is { } model ? new Glimpse(new Loaded(model, 0).Name, false, true, null) : new Glimpse(null, false, true, Text(s["look"]?["why"]) ?? "DeepSeek was not found on the PC.");
        }
        catch (PipeException e) { return new Glimpse(null, false, true, e.Message); }
    }

    public async Task<Loaded> WakeAsync(Action<string, string?> tell, CancellationToken stop)
    {
        try { return await app.FindAsync(stop); } catch (ModelException) { /* Not there. Then it is woken from here. */ }
        var (woken, tries, until) = (false, 0, time.GetUtcNow() + Longest);
        while (true)
        {
            var s = await StateAsync("deep-state", stop);
            var state = Text(s["state"]);
            if (state == "awake") return new Loaded(Text(s["model"])!, s["context"]!.GetValue<int>(), s["port"]!.GetValue<int>(), Text(s["key"])!);
            if (woken && state == "failed")
            {
                // The card was too full after all. Whatever is on it may end, and then it is tried again. Everything else will not mend itself.
                if (Text(s["code"]) != "memory" || ++tries >= 5) throw new ModelException(Text(s["why"]) ?? "DeepSeek could not be woken.");
                tell("waiting", Text(s["why"]));
                await Task.Delay(CardPause * 3, stop);
            }
            if (state is not "waking")
            {
                await MakeRoomAsync(stop);
                if (await TakenAsync(stop) is { } why)
                {
                    tell("waiting", why);
                    until = time.GetUtcNow() + Longest;
                    await Task.Delay(CardPause, stop);
                    continue;
                }
                tell("waking", null);
                s = await StateAsync("deep-wake", stop);
                woken = true;
            }
            else { await MakeRoomAsync(stop); woken = true; tell("waking", Text(s["step"]) == "engine" ? "This is the first time, so its engine is copied. That takes a few minutes once." : null); }
            if (time.GetUtcNow() > until) { await SleepAsync(stop); throw new ModelException($"DeepSeek did not wake up within {Longest.TotalMinutes:F0} minutes."); }
            await Task.Delay(Pause, stop);
        }
    }

    private async Task<JsonObject> StateAsync(string verb, CancellationToken stop)
    {
        try { return await HandsAsync(verb, Want(Lease), stop) as JsonObject ?? []; }
        catch (PipeException e) { throw new ModelException(e.Message, e); }
    }

    /// <summary>The quick AI moves from the graphics card to the processor. It goes on answering meanwhile.</summary>
    private async Task MakeRoomAsync(CancellationToken stop)
    {
        if (news is not null) await news.LendAsync(Lease, stop);
        try { await Pipe.AskAsync(paths.Pipe("brain"), "lend-card", new JsonObject { ["seconds"] = (int)Lease.TotalSeconds }, TimeSpan.FromSeconds(20), "", stop); }
        catch (PipeException) { /* No quick AI, so it holds no card. */ }
    }

    /// <summary>Null when the card is free enough, else what is said to the owner.</summary>
    private async Task<string?> TakenAsync(CancellationToken stop)
    {
        for (var i = 0; ; i++)
        {
            var (gpu, problem) = await machine.GpuAsync(stop);
            if (gpu is not { UsedMiB: { } used, TotalMiB: { } total }) return problem ?? "The graphics card did not answer.";
            if (total - used >= config.ThinkerNeedMiB) return null;
            // The quick AI needs a moment to leave.
            if (i == 3) return $"Another program holds the graphics card. DeepSeek begins as soon as {config.ThinkerNeedMiB / 1024.0:F1} GB of it are free. Free now: {(total - used) / 1024.0:F1} GB.";
            await Task.Delay(Pause, stop);
        }
    }

    public IAsyncEnumerable<Piece> ThinkAsync(Loaded model, Deep ask, CancellationToken stop) => app.ThinkAsync(model, ask, stop);

    public async Task KeepAsync(TimeSpan time, CancellationToken stop)
    {
        if (news is not null) await news.LendAsync(time, stop);
        try { await HandsAsync("deep-state", Want(time), stop); await Pipe.AskAsync(paths.Pipe("brain"), "lend-card", new JsonObject { ["seconds"] = (int)time.TotalSeconds }, TimeSpan.FromSeconds(20), "", stop); }
        catch (PipeException) { /* Without the helper it sleeps anyway. */ }
    }

    public async Task SleepAsync(CancellationToken stop)
    {
        try { await HandsAsync("deep-sleep", [], stop); } catch (PipeException) { /* Without the helper it sleeps anyway. */ }
        if (news is not null) await news.LendAsync(TimeSpan.Zero, stop);
        try { await Pipe.AskAsync(paths.Pipe("brain"), "lend-card", new JsonObject { ["seconds"] = 0 }, TimeSpan.FromSeconds(20), "", stop); } catch (PipeException) { /* No quick AI. */ }
    }
}

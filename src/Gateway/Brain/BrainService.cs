using System.Text.Json;
using System.Text.Json.Nodes;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>
/// Decides which brain may run. The Night worker always comes first: the main brain only uses the card while that worker is known to be stopped,
/// and it leaves the card within seconds when the worker comes back. Not knowing counts as "the worker needs it".
/// </summary>
public sealed class BrainService(AppPaths paths, IMachine machine, TimeProvider time, ILogger<BrainService> logger) : BackgroundService
{
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(45);
    /// <summary>When the owner frees the card he has a use for it, so the next question must not take it again.</summary>
    public static readonly TimeSpan HandsOff = TimeSpan.FromHours(2);
    private ModelServer? _small, _main;
    private Ears? _ears;
    private ModelSettings? _mainSettings;
    private string? _why;
    private DateTimeOffset _handsOffUntil, _lentUntil;

    private const string NoEars = "The speech model is not on this PC yet. Start the installer again to get it. Until then, use the microphone on the keyboard of your phone.";

    /// <summary>Accounts that may ask. On Windows: the gateway's own account.</summary>
    public IReadOnlyList<string> MayConnect { get; init; } = [ServiceSid.Of(GatewayHost.ServiceName)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = Load();
        _small = settings?.Small is { } s ? new ModelServer(s, paths.BrainLog, time, logger) : null;
        _mainSettings = settings?.Main;
        _ears = settings?.Ears is { } e_ ? new Ears(e_, time, logger) : null;
        _main = _mainSettings is { } m ? new ModelServer(m, paths.BrainLog, time, logger) : null;
        try
        {
            var serve = Pipe.ServeAsync(paths.Pipe("brain"), MayConnect, AnswerAsync, logger, stoppingToken);
            using var beat = new PeriodicTimer(TimeSpan.FromSeconds(3));
            while (await beat.WaitForNextTickAsync(stoppingToken))
            {
                try { await TickAsync(stoppingToken); }
                catch (Exception e) when (e is not OperationCanceledException) { logger.LogError(e, "A look at the brains failed."); }
            }
            await serve;
        }
        catch (OperationCanceledException) { /* The service ends. */ }
        finally { _small?.Dispose(); _main?.Dispose(); _ears?.Dispose(); }
    }

    private BrainSettings? Load()
    {
        try { return AtomicFile.ReadOrNull(paths.BrainSettings) is { } b ? JsonSerializer.Deserialize(b, GatewayJson.Default.BrainSettings) : null; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogError(e, "The settings of the brains cannot be read.");
            return null;
        }
    }

    private async Task TickAsync(CancellationToken stop)
    {
        var now = time.GetUtcNow();
        if (_main is { State: BrainState.Starting or BrainState.Ready })
        {
            if (Worker(now) is { } why) _main.Stop(why);
            else if (now - _main.LastNeeded > IdleLimit) _main.Stop();
        }
        if (_small is { State: BrainState.Ready } && now - _small.LastNeeded > IdleLimit) _small.Stop();
        _ears?.Tick();
        await Task.CompletedTask;
    }

    /// <summary>Null when the worker is known to be stopped, else the reason why the card is not ours.</summary>
    internal string? Worker(DateTimeOffset now) => NightGuard.Why(paths, now);

    private async Task<string?> CardAsync(CancellationToken stop)
    {
        if (time.GetUtcNow() < _lentUntil) return "DeepSeek has the graphics card.";
        if (time.GetUtcNow() < _handsOffUntil) return "You freed the graphics card. The big AI leaves it alone for two hours.";
        if (Worker(time.GetUtcNow()) is { } why) return why;
        var (gpu, problem) = await machine.GpuAsync(stop);
        if (gpu is not { UsedMiB: { } used, TotalMiB: { } total }) return problem ?? "The graphics card did not answer.";
        return total - used >= _mainSettings!.NeedMiB ? null : $"Another program holds the graphics card. Free: {total - used:F0} MB, needed: {_mainSettings.NeedMiB} MB.";
    }

    private async Task<JsonNode?> AnswerAsync(string verb, JsonObject body, CancellationToken stop)
    {
        switch (verb)
        {
            case "status": break;
            case "ears-wake":
                if (_ears is null) throw new PipeException(NoEars);
                await _ears.WakeAsync(stop);
                return new JsonObject { ["awake"] = true };
            case "hear":
                if (_ears is null) throw new PipeException(NoEars);
                return await _ears.HearAsync(Convert.FromBase64String(body["pcm"]!.GetValue<string>()), body["language"]!.GetValue<string>(), body["names"]?.GetValue<string>() ?? "", stop);
            case "need":
                // The main brain when the card is free. The small one answers until it is ready, and whenever it may not run.
                if (_main is not null && _main.State is BrainState.Starting or BrainState.Ready) _main.Need();
                else if (_main is not null && body["main"]?.GetValue<bool>() == true && (_why = await CardAsync(stop)) is null) _main.Need();
                if (_main is not { State: BrainState.Ready }) _small?.Need();
                break;
            // DeepSeek needs the whole card. The small brain goes on answering on the processor.
            case "lend-card":
                _lentUntil = time.GetUtcNow() + TimeSpan.FromSeconds(Math.Clamp(body["seconds"]?.GetValue<int>() ?? 0, 0, 3600));
                if (_lentUntil > time.GetUtcNow() && _main is { State: BrainState.Starting or BrainState.Ready }) _main.Stop(_why = "DeepSeek has the graphics card.");
                else if (_lentUntil <= time.GetUtcNow() && _why == "DeepSeek has the graphics card.") _why = null;
                break;
            case "leave-card":
                _handsOffUntil = time.GetUtcNow() + HandsOff;
                _main?.Stop(_why = "You freed the graphics card. The big AI leaves it alone for two hours.");
                break;
            default: throw new PipeException("The model server does not know that.");
        }
        return new JsonObject { ["small"] = Show(_small), ["main"] = Show(_main), ["why"] = _why, ["ears"] = _ears is null ? null : new JsonObject { ["awake"] = _ears.Awake, ["there"] = _ears.There, ["problem"] = _ears.Problem } };
    }

    private static JsonObject? Show(ModelServer? m) => m is null ? null : new JsonObject
    {
        ["name"] = m.Name, ["state"] = m.State.ToString(), ["problem"] = m.Problem, ["port"] = m.Port, ["key"] = m.Key, ["context"] = m.Context,
    };
}

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>The big model that is the main one on this PC, as Model Keeper said last, and the one whose place it took.</summary>
public sealed record MainModel(string Id, string Name, string? Before, DateTimeOffset At);

/// <summary>
/// Model Keeper is another program of the owner on this PC. It tests every new local AI against the present one and lets only a better one take over.
/// Every minute it is asked which one is the main one, so that PC Remote uses the winner and tells the owner. Without that program all is as before.
/// </summary>
public sealed partial class ModelNews : BackgroundService
{
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(3);
    private readonly AppPaths _paths;
    private readonly GatewayConfig _config;
    private readonly TimeProvider _time;
    private readonly Alerts? _alerts;
    private readonly HttpClient _http;
    private DateTimeOffset _lent;

    public ModelNews(AppPaths paths, GatewayConfig config, TimeProvider time, Alerts? alerts = null, HttpMessageHandler? wire = null)
    {
        (_paths, _config, _time, _alerts) = (paths, config, time, alerts);
        _http = new HttpClient(wire ?? new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { BaseAddress = new Uri($"http://127.0.0.1:{config.KeeperPort}"), Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 64 * 1024 };
        Main = Read(paths);
    }

    /// <summary>Null as long as Model Keeper has never said anything.</summary>
    public MainModel? Main { get; private set; }

    [GeneratedRegex(@"^[\w.-]{1,96}/[\w.-]{1,160}$")] private static partial Regex Id();
    [GeneratedRegex(@"^[\w .,()+-]{1,160}$")] private static partial Regex Name();

    /// <summary>Another program wrote it, so only what looks exactly like it should is taken.</summary>
    internal static MainModel? Parse(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject o || Text(o["model"]) is not { } id || !Id().IsMatch(id) || Text(o["name"]) is not { } name || !Name().IsMatch(name)) return null;
            if (!DateTimeOffset.TryParse(Text(o["changed_at"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return null;
            return new MainModel(id, name, Text((o["replaced"] as JsonObject)?["name"]) is { } b && Name().IsMatch(b) ? b : null, at);
        }
        // A key that stands there twice is an ArgumentException.
        catch (Exception e) when (e is JsonException or ArgumentException) { return null; }
    }
    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    internal static MainModel? Read(AppPaths paths)
    {
        try { return AtomicFile.ReadOrNull(paths.MainModel) is { Length: < 64 * 1024 } b ? Parse(Encoding.UTF8.GetString(b)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>What the page says for three days after a change.</summary>
    internal static string? Notice(AppPaths paths, DateTimeOffset now) => Read(paths) is { Before: { } before } m && now - m.At < Fresh && m.At - now < TimeSpan.FromMinutes(10)
        ? $"Your local AI was updated on {m.At.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}. {m.Name} took the place of {before}. PC Remote uses it from now on." : null;

    /// <summary>Asks once. True when another model is the main one now.</summary>
    internal async Task<bool> AskAsync(CancellationToken stop)
    {
        string text;
        try { using var r = await _http.GetAsync(new Uri("/brain?app=PC%20Remote", UriKind.Relative), stop); if (!r.IsSuccessStatusCode) return false; text = await r.Content.ReadAsStringAsync(stop); }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or IOException || e is OperationCanceledException && !stop.IsCancellationRequested) { return false; /* It is not there, it starts just now, or something else answers there. */ }
        if (Parse(text) is not { } now || now == Main) return false;
        try { AtomicFile.Write(_paths.MainModel, Encoding.UTF8.GetBytes(new JsonObject { ["model"] = now.Id, ["name"] = now.Name, ["changed_at"] = now.At.ToString("O", CultureInfo.InvariantCulture), ["replaced"] = now.Before is null ? null : new JsonObject { ["name"] = now.Before } }.ToJsonString())); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; /* The next minute. */ }
        var other = now.Id != Main?.Id;
        Main = now;
        return other;
    }

    /// <summary>The owner's question goes before a test of a new model: Model Keeper leaves the graphics card within seconds, and goes on later.</summary>
    public async Task LendAsync(TimeSpan keep, CancellationToken stop)
    {
        var now = _time.GetUtcNow();
        if (Main is null || keep > TimeSpan.Zero && now < _lent) return;
        _lent = keep > TimeSpan.Zero ? now + TimeSpan.FromSeconds(20) : default;
        try { using var body = new StringContent(new JsonObject { ["app"] = "PC Remote", ["seconds"] = (int)keep.TotalSeconds }.ToJsonString(), Encoding.UTF8, "application/json"); using var r = await _http.PostAsync(new Uri("/lend", UriKind.Relative), body, stop); }
        catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException && !stop.IsCancellationRequested) { /* It is not running, so it holds no card. */ }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                try { if (await AskAsync(stoppingToken) && Main?.Before is not null && _alerts is not null) await _alerts.SendAsync(Alerts.Notice, stoppingToken); }
                // The name of a model is never worth the whole program.
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested) { System.Diagnostics.Trace.TraceWarning("The news about the models could not be read: " + e.Message); }
                await Task.Delay(TimeSpan.FromMinutes(1), _time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { /* The end. */ }
    }

    public override void Dispose() { _http.Dispose(); base.Dispose(); }
}

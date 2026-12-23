using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <param name="Fixed">The beginning that is the same for every question of its kind. The server reads it once and keeps it: reading is the slow part on a processor.</param>
/// <param name="Schema">When set, the server lets the model write nothing but JSON of this shape.</param>
public sealed record ModelAsk(string Fixed, string Rest, JsonNode? Schema, int MaxTokens, double Temperature)
{
    /// <summary>Another way to force a shape: rules for the letters themselves.</summary>
    public string? Grammar { get; init; }
}

public sealed class ModelException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The server went away. Asking again, perhaps another brain, can work.</summary>
    public bool Lost { get; init; }
}

public interface IBrain
{
    /// <summary>The name shown to the owner, for example "qwen3.5:4b".</summary>
    string Name { get; }
    bool IsMain { get; }
    int Context { get; }
    IAsyncEnumerable<string> WriteAsync(ModelAsk ask, CancellationToken stop);
    /// <summary>Lets the server read a fixed beginning now, so that the first question does not wait for it.</summary>
    Task WarmAsync(string fixedPart, CancellationToken stop);
}

/// <summary>Our own llama-server, asked through its /completion address.</summary>
public sealed class LlamaBrain(HttpClient http, string name, bool isMain, int port, string key, int context, ConcurrentDictionary<string, byte>? warm = null) : IBrain
{
    public string Name => name;
    public bool IsMain => isMain;
    public int Context => context;

    /// <summary>
    /// This family of models can only go on from a point where it once stopped reading. So the fixed part is sent alone once, and the server keeps that point.
    /// Measured with qwen3.5:4b: the first word of an answer then comes after about 1 second instead of 17.
    /// </summary>
    public async Task WarmAsync(string fixedPart, CancellationToken stop)
    {
        if (warm is null || !warm.TryAdd(fixedPart, 0)) return;
        try { await foreach (var _ in SendAsync(fixedPart, null, null, 0, 0, stop)) { } }
        catch { warm.TryRemove(fixedPart, out _); throw; }
    }

    public async IAsyncEnumerable<string> WriteAsync(ModelAsk ask, [EnumeratorCancellation] CancellationToken stop)
    {
        await WarmAsync(ask.Fixed, stop);
        await foreach (var words in SendAsync(ask.Fixed + ask.Rest, ask.Schema, ask.Grammar, ask.MaxTokens, ask.Temperature, stop)) yield return words;
    }

    private async IAsyncEnumerable<string> SendAsync(string prompt, JsonNode? schema, string? grammar, int maxTokens, double temperature, [EnumeratorCancellation] CancellationToken stop)
    {
        var body = new JsonObject
        {
            ["prompt"] = prompt, ["stream"] = true, ["n_predict"] = maxTokens, ["temperature"] = temperature,
            ["top_k"] = 20, ["top_p"] = 0.9, ["cache_prompt"] = true, ["stop"] = new JsonArray("<|im_end|>", "<|im_start|>", "<|endoftext|>"),
        };
        if (schema is not null) body["json_schema"] = schema.DeepClone();
        if (grammar is not null) body["grammar"] = grammar;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/completion") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

        HttpResponseMessage reply;
        try { reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop); }
        catch (HttpRequestException e) { throw new ModelException("The AI on the PC did not answer.", e) { Lost = true }; }
        using var held = reply;
        if (!reply.IsSuccessStatusCode) throw new ModelException($"The AI on the PC refused the question ({(int)reply.StatusCode}). {Reason(await reply.Content.ReadAsStringAsync(stop))}");
        using var reader = new StreamReader(await reply.Content.ReadAsStreamAsync(stop), Encoding.UTF8);
        while (true)
        {
            string? line;
            try { line = await reader.ReadLineAsync(stop); }
            catch (Exception e) when (e is IOException or HttpRequestException) { throw new ModelException("The AI on the PC stopped in the middle of its answer.", e) { Lost = true }; }
            if (line is null) throw new ModelException("The AI on the PC stopped in the middle of its answer.") { Lost = true };
            if (line.StartsWith("error:", StringComparison.Ordinal)) throw new ModelException("The AI on the PC reported a fault. " + Reason(line[6..]));
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            using var piece = JsonDocument.Parse(line.AsMemory(5));
            if (piece.RootElement.TryGetProperty("error", out var fault)) throw new ModelException("The AI on the PC reported a fault. " + Reason(fault.GetRawText()));
            if (piece.RootElement.TryGetProperty("content", out var text) && text.GetString() is { Length: > 0 } words) yield return words;
            if (piece.RootElement.TryGetProperty("stop", out var end) && end.ValueKind == JsonValueKind.True) yield break;
        }
    }

    private static string Reason(string json)
    {
        try
        {
            using var d = JsonDocument.Parse(json);
            var e = d.RootElement.TryGetProperty("error", out var inner) ? inner : d.RootElement;
            return e.TryGetProperty("message", out var m) ? (m.GetString() is { Length: > 200 } s ? s[..200] : m.GetString()) ?? "" : "";
        }
        catch (JsonException) { return ""; }
    }
}

/// <summary>Which brain answers now, or why none can.</summary>
public interface ILanes
{
    Task<IBrain> PickAsync(bool wantMain, Action<string> tell, CancellationToken stop);
    Task<JsonNode?> StateAsync(CancellationToken stop);
    Task<JsonNode?> LeaveCardAsync(CancellationToken stop);
}

public sealed class Lanes(AppPaths paths, TimeProvider time) : ILanes, IDisposable
{
    private const string Absent = "The part of PC Remote that runs the AI is not running on the PC.";
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5), ResponseDrainTimeout = TimeSpan.Zero }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Waits until a brain is ready, and says so while it is still loading.</summary>
    public async Task<IBrain> PickAsync(bool wantMain, Action<string> tell, CancellationToken stop)
    {
        var until = time.GetUtcNow() + ModelServer.StartLimit;
        var told = false;
        while (true)
        {
            var s = await AskAsync("need", new JsonObject { ["main"] = wantMain }, stop);
            if (Ready(s["main"], true) is { } main) return main;
            if (Ready(s["small"], false) is { } small) return small;
            if (s["small"] is null && s["main"] is null) throw new ModelException("No AI model is set up on the PC yet.");
            if (!Starting(s["small"]) && !Starting(s["main"])) throw new ModelException("The AI on the PC cannot start. " + (s["small"]?["problem"] ?? s["why"] ?? s["main"]?["problem"])?.GetValue<string>());
            if (time.GetUtcNow() > until) throw new ModelException("The AI on the PC did not get ready in time.");
            if (!told) { tell("Waking up the AI. The first answer takes a little longer."); told = true; }
            await Task.Delay(400, stop);
        }
    }

    private static bool Starting(JsonNode? s) => s?["state"]?.GetValue<string>() == "Starting";

    public async Task<JsonNode?> StateAsync(CancellationToken stop) => Public(await AskAsync("status", [], stop));
    public async Task<JsonNode?> LeaveCardAsync(CancellationToken stop) => Public(await AskAsync("leave-card", [], stop));

    private async Task<JsonObject> AskAsync(string verb, JsonObject body, CancellationToken stop)
    {
        try { return (await Pipe.AskAsync(paths.Pipe("brain"), verb, body, TimeSpan.FromSeconds(20), Absent, stop)) as JsonObject ?? []; }
        catch (PipeException e) { throw new ModelException(e.Message, e); }
    }

    /// <summary>The phone gets names and states, never the key.</summary>
    private static JsonObject Public(JsonObject s)
    {
        foreach (var part in new[] { s["small"], s["main"] }.OfType<JsonObject>()) { part.Remove("key"); part.Remove("port"); }
        return s;
    }

    // What each server has read already. A server that was started anew has a new key and knows nothing.
    private readonly Lock _gate = new();
    private readonly Dictionary<bool, (string Key, ConcurrentDictionary<string, byte> Warm)> _read = [];

    private LlamaBrain? Ready(JsonNode? s, bool main)
    {
        if (s is not JsonObject o || o["state"]?.GetValue<string>() != "Ready") return null;
        var key = o["key"]!.GetValue<string>();
        ConcurrentDictionary<string, byte> warm;
        lock (_gate)
        {
            if (!_read.TryGetValue(main, out var known) || known.Key != key) _read[main] = known = (key, new ConcurrentDictionary<string, byte>());
            warm = known.Warm;
        }
        return new LlamaBrain(_http, o["name"]!.GetValue<string>(), main, o["port"]!.GetValue<int>(), key, o["context"]!.GetValue<int>(), warm);
    }

    public void Dispose() => _http.Dispose();
}

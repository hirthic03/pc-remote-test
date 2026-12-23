using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PcRemote.Gateway;

/// <summary>The big model that is awake, and how much it can hold in its head at once.</summary>
/// <param name="Port">Where it listens on this PC. 0: in Atomic Chat, where the owner loaded it himself.</param>
/// <param name="Key">Its key for this one time. Null: Atomic Chat asks for none.</param>
public sealed record Loaded(string Id, int Context, int Port = 0, string? Key = null)
{
    /// <summary>Woken by PC Remote, so it is also put to sleep by it.</summary>
    public bool Own => Key is not null;
    private static readonly string[] Ends = ["-Uncensored", "-GSQ", "-IQ", "-Q", "_", ".gguf"];
    /// <summary>"DeepSeek-V4.1-Flash-1214" out of the long name of the file.</summary>
    public string Name
    {
        get
        {
            var last = Id.Split('/')[^1];
            var cut = Ends.Select(e => last.IndexOf(e, StringComparison.OrdinalIgnoreCase)).Where(i => i > 0).DefaultIfEmpty(last.Length).Min();
            return last[..Math.Min(cut, 40)];
        }
    }
}

/// <param name="Think">With thinking first, or an answer at once.</param>
public sealed record Deep(string System, string User, bool Think, int MaxTokens);
/// <param name="Full">The end came because it had no more room, not because it was finished.</param>
public readonly record struct Piece(string Thought, string Word, bool Full = false);

/// <param name="Name">The model that is awake or would be woken. Null when there is none.</param>
/// <param name="Awake">It could answer at once.</param>
/// <param name="Why">Why there is none.</param>
public sealed record Glimpse(string? Name, bool Awake, bool Own, string? Why);

/// <summary>A big and slow model for questions that need thought. It gets text and gives text. It has no tools at all.</summary>
public interface IThinker
{
    /// <summary>Only a look. It wakes nothing.</summary>
    Task<Glimpse> LookAsync(CancellationToken stop);
    /// <summary>Has it ready to answer, and wakes it for that if needed. Throws with a plain reason when it cannot be woken.</summary>
    /// <param name="tell">What is happening meanwhile: "waiting" with the reason, or "waking".</param>
    Task<Loaded> WakeAsync(Action<string, string?> tell, CancellationToken stop);
    IAsyncEnumerable<Piece> ThinkAsync(Loaded model, Deep ask, CancellationToken stop);
    /// <summary>It is still needed for so long. After that it goes to sleep by itself and frees the graphics card.</summary>
    Task KeepAsync(TimeSpan time, CancellationToken stop);
    /// <summary>Frees the graphics card now.</summary>
    Task SleepAsync(CancellationToken stop);
}

/// <summary>
/// Speaks with a big model on this PC: with the one that PC Remote woke itself, or with the one that the owner has loaded in Atomic Chat, through the address the app opens for other programs.
/// Atomic Chat can also hand questions on to companies on the internet. Such a model is never used, because the owner's papers must not leave the PC.
/// </summary>
public sealed class AtomicChat(GatewayConfig config, HttpMessageHandler? wire = null, ModelNews? news = null) : IDisposable
{
    /// <summary>The names under which Atomic Chat lists the programs that run a model on this PC itself.</summary>
    private static readonly HashSet<string> OnThisPc = new(StringComparer.Ordinal) { "atomic-engine", "llama.cpp", "llama.cpp-upstream", "strata" };
    private readonly HttpClient _http = new(wire ?? // Whoever turns away wants it to stop at once, not after the rest was read.
        new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ResponseDrainTimeout = TimeSpan.Zero }) { Timeout = Timeout.InfiniteTimeSpan };
    private string Address => $"http://127.0.0.1:{config.ThinkerPort}/v1";

    public async Task<Loaded> FindAsync(CancellationToken stop)
    {
        JsonArray models;
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(stop);
        soon.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var reply = await _http.GetAsync($"{Address}/models", soon.Token);
            if (reply.StatusCode == HttpStatusCode.Unauthorized) throw new ModelException("Atomic Chat on the PC asks for a key. Take the key out of its settings for the local server, then it works.");
            if (!reply.IsSuccessStatusCode) throw new ModelException($"Atomic Chat on the PC refused ({(int)reply.StatusCode}).");
            models = (JsonNode.Parse(await reply.Content.ReadAsStringAsync(soon.Token)) as JsonObject)?["data"] as JsonArray ?? [];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is OperationCanceledException && !stop.IsCancellationRequested) { throw new ModelException("Atomic Chat is not open on the PC. Open it there and load DeepSeek.", e); }
        var here = models.OfType<JsonObject>().Where(m => OnThisPc.Contains(Text(m["owned_by"])) && Text(m["id"]).Length > 0).ToList();
        if ((here.FirstOrDefault(m => Text(m["id"]) == news?.Main?.Id) ?? here.FirstOrDefault(m => Text(m["id"]).Contains(config.Thinker, StringComparison.OrdinalIgnoreCase))) is { } found)
            return new Loaded(Text(found["id"]), found["context_length"] is JsonValue v && v.TryGetValue<int>(out var c) && c >= 1024 ? c : 4096);
        throw new ModelException(here.Count == 0 ? "DeepSeek is not loaded. Open Atomic Chat on the PC and load it." : $"Atomic Chat has another model loaded, {new Loaded(Text(here[0]["id"]), 0).Name}. Load {config.Thinker} there.");
    }

    private static string Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    public async IAsyncEnumerable<Piece> ThinkAsync(Loaded model, Deep ask, [EnumeratorCancellation] CancellationToken stop)
    {
        var body = new JsonObject
        {
            ["model"] = model.Id, ["stream"] = true, ["max_tokens"] = ask.MaxTokens, ["temperature"] = 0.2,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = ask.System }, new JsonObject { ["role"] = "user", ["content"] = ask.User }),
            // On a scale from 1 to 100. With its usual 75 the thoughts alone would often fill a small head.
            ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = ask.Think, ["reasoning_effort"] = model.Context > 6000 ? 75 : 50 },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{(model.Own ? $"http://127.0.0.1:{model.Port}/v1" : Address)}/chat/completions") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        // Atomic Chat would shorten a text that is too long by letting the same slow model sum it up. That is done here, by code.
        if (model.Own) request.Headers.Authorization = new("Bearer", model.Key); else request.Headers.Add("x-atomic-compaction", "off");
        var who = model.Own ? "DeepSeek" : "Atomic Chat";
        HttpResponseMessage reply;
        try { reply = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop); }
        catch (HttpRequestException e) { throw new ModelException(model.Own ? "DeepSeek ended by itself." : "Atomic Chat was closed, or it ended by itself.", e) { Lost = true }; }
        using var held = reply;
        if (reply.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable) throw new ModelException("DeepSeek is not loaded in Atomic Chat any more.") { Lost = true };
        if (!reply.IsSuccessStatusCode) throw new ModelException($"{who} refused the question ({(int)reply.StatusCode}). {Reason(await reply.Content.ReadAsStringAsync(stop))}".TrimEnd());
        using var reader = new StreamReader(await reply.Content.ReadAsStreamAsync(stop), Encoding.UTF8);
        while (true)
        {
            string? line;
            try { line = await reader.ReadLineAsync(stop); }
            catch (Exception e) when (e is IOException or HttpRequestException) { throw new ModelException("DeepSeek stopped in the middle.", e) { Lost = true }; }
            if (line is null) throw new ModelException("DeepSeek stopped in the middle.") { Lost = true };
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var said = line[5..].Trim();
            if (said == "[DONE]") yield break;
            JsonObject? piece;
            try { piece = JsonNode.Parse(said) as JsonObject; } catch (JsonException) { continue; }
            if (piece?["error"] is not null) throw new ModelException($"DeepSeek reported a fault. {Reason(said)}".TrimEnd()) { Lost = model.Own };
            if (piece?["choices"] is not JsonArray { Count: > 0 } choices || choices[0] is not JsonObject choice) continue;
            var delta = choice["delta"] as JsonObject;
            var full = Text(choice["finish_reason"]) == "length";
            if (Text(delta?["reasoning_content"]) is var thought && Text(delta?["content"]) is var word && (thought.Length + word.Length > 0 || full)) yield return new Piece(thought, word, full);
        }
    }

    private static string Reason(string json)
    {
        try { return (JsonNode.Parse(json) as JsonObject)?["error"] is { } e ? Text(e is JsonObject o ? o["message"] : e) is { Length: > 200 } s ? s[..200] : Text(e is JsonObject o2 ? o2["message"] : e) : ""; }
        catch (JsonException) { return ""; }
    }

    public void Dispose() => _http.Dispose();
}

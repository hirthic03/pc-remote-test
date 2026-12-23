using System.IO.Pipes;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>
/// The middle of the line between the phone and the live screen. The gateway only passes on what comes. It cannot open the screen itself: for that the administrator helper wants a signature of the phone.
/// </summary>
public sealed class LiveLink(AppPaths paths, Sessions sessions, PhoneStore phones, ChainedLog log, TimeProvider time, ILogger<LiveLink> logger)
{
    internal const string Absent = "The administrator helper on the PC does not answer. Restart the PC once.";
    private readonly Lock _gate = new();
    private string? _pipe;
    private CancellationTokenSource? _line;

    private Task<JsonNode?> AdminAsync(string verb, JsonObject body, CancellationToken stop) => Pipe.AskAsync(paths.Pipe("admin"), verb, body, TimeSpan.FromSeconds(30), Absent, stop);

    public Task<JsonNode?> StateAsync(CancellationToken stop) => AdminAsync("live-state", [], stop);
    public Task<JsonNode?> PlanAsync(CancellationToken stop) => AdminAsync("live-plan", [], stop);
    public Task<JsonNode?> AttentionAsync(CancellationToken stop) => AdminAsync("live-attention", [], stop);

    public async Task StartAsync(string plan, JsonObject proof, CancellationToken stop)
    {
        // No log, no action.
        log.Write("live", "the phone asks for the screen of the PC");
        var pipe = (await AdminAsync("live-start", new JsonObject { ["plan"] = plan, ["proof"] = proof }, stop))?["pipe"]?.GetValue<string>();
        lock (_gate) { _line?.Cancel(); _pipe = pipe; }
    }

    /// <summary>Ends it, whatever happens: also when nobody waits for the answer.</summary>
    public void Close()
    {
        lock (_gate) { _line?.Cancel(); _tickets.Clear(); if (_pipe is null) return; _pipe = null; }
        _ = Task.Run(async () => { try { await AdminAsync("live-stop", [], CancellationToken.None); } catch (PipeException e) { logger.LogWarning(e, "The live screen could not be told to end. It ends by itself after a minute."); } });
    }

    // ------------------------------------------------------------------ files

    /// <summary>A download that the phone was given. Whoever has this long random name may fetch it, so that also the phone's own download program can do it. Only this phone gets as far as here.</summary>
    public const string NotOpen = "Open the PC first, with your face or finger.";
    private sealed class Ticket { public required string Mark, Name; public required long Size; public required string Id; public string? Path, Written; public DateTimeOffset Until; /* Handed over in the chat: then the helper of the AI reads it, by its rules, and the PC need not be open. */ public bool Given; }
    private readonly Dictionary<string, Ticket> _tickets = [];
    private static readonly TimeSpan TicketLife = TimeSpan.FromMinutes(20);

    public async Task<JsonNode?> FilesAsync(string verb, JsonObject body, CancellationToken stop)
    {
        string? pipe;
        lock (_gate) pipe = _pipe;
        if (pipe is null) throw new PipeException(NotOpen);
        var owner = paths.PipePrefix == "PcRemote" ? ServiceSid.System : null;
        return await Pipe.AskAsync(new PipeAddress(LiveHost.FilesOf(pipe), owner), verb, body, TimeSpan.FromMinutes(4), NotOpen, stop);
    }

    /// <summary>A file that he asked for in the chat.</summary>
    public async Task<JsonObject> OfferGivenAsync(string path, CancellationToken stop)
    {
        var o = await GivenAsync(new JsonObject { ["path"] = path }, stop);
        return Offer(new JsonObject { ["id"] = "", ["name"] = o!["name"]!.DeepClone(), ["size"] = o["size"]!.DeepClone(), ["path"] = path, ["written"] = o["written"]!.DeepClone() }, given: true);
    }
    private Task<JsonNode?> GivenAsync(JsonObject body, CancellationToken stop) => Pipe.AskAsync(paths.Pipe("hands"), "piece", body, TimeSpan.FromMinutes(2), "The helper in your Windows session is not running. It starts when you sign in to Windows.", stop);

    public JsonObject Offer(JsonObject opened, bool given = false)
    {
        lock (_gate) if (_pipe is null && !given) throw new PipeException(NotOpen);
        var name = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var t = new Ticket { Mark = name[..16], Id = opened["id"]!.GetValue<string>(), Name = opened["name"]!.GetValue<string>(), Size = opened["size"]!.GetValue<long>(), Path = opened["path"]?.GetValue<string>(), Written = opened["written"]?.GetValue<string>(), Until = time.GetUtcNow() + TicketLife, Given = given };
        lock (_gate)
        {
            foreach (var old in _tickets.Where(x => x.Value.Until < time.GetUtcNow()).Select(x => x.Key).ToList()) _tickets.Remove(old);
            _tickets[name] = t;
        }
        log.Write("file", $"to the phone: {(t.Name.Length > 200 ? t.Name[..200] : t.Name)}, {t.Size} bytes");
        return new JsonObject { ["url"] = $"/api/take/{name}/{Uri.EscapeDataString(t.Name)}", ["name"] = t.Name, ["size"] = t.Size, ["left"] = opened["left"]?.DeepClone() };
    }

    /// <summary>Sends a file, the whole or the part that was asked for. A download that broke off goes on where it was.</summary>
    public async Task TakeAsync(string ticket, HttpContext http)
    {
        Ticket? t;
        lock (_gate) if (_tickets.TryGetValue(ticket, out t)) { if (t.Until < time.GetUtcNow()) t = null; else t.Until = time.GetUtcNow() + TicketLife; }
        if (t is null) { http.Response.StatusCode = 410; http.Response.ContentType = "text/plain; charset=utf-8"; await http.Response.WriteAsync("This download is over. Start it again in PC Remote."); return; }
        var (from, to, part) = (0L, t.Size - 1, false);
        var mark = $"\"{t.Mark}\"";
        // "Go on where I was, if it is still the same file." If it is not, the whole one goes out.
        var same = http.Request.Headers.IfRange is not [{ } known] || known == mark;
        if (same && http.Request.Headers.Range is [{ } asked] && System.Net.Http.Headers.RangeHeaderValue.TryParse(asked, out var range) && range is { Unit: "bytes", Ranges.Count: 1 })
        {
            var r = range.Ranges.First();
            (from, to) = r.From is { } a ? (a, Math.Min(r.To ?? t.Size - 1, t.Size - 1)) : (Math.Max(0, t.Size - (r.To ?? 0)), t.Size - 1);
            part = true;
            if (from >= t.Size || to < from) { http.Response.StatusCode = 416; http.Response.Headers.ContentRange = $"bytes */{t.Size}"; return; }
        }
        var h = http.Response.Headers;
        http.Response.StatusCode = part ? 206 : 200;
        if (part) h.ContentRange = $"bytes {from}-{to}/{t.Size}";
        h.AcceptRanges = "bytes";
        h.ETag = mark;
        h.ContentLength = t.Size == 0 ? 0 : to - from + 1;
        http.Response.ContentType = KindOf(t.Name);
        h.ContentDisposition = new System.Net.Mime.ContentDisposition { DispositionType = "attachment" } + $"; filename*=UTF-8''{Uri.EscapeDataString(t.Name)}";
        if (t.Size == 0 || HttpMethods.IsHead(http.Request.Method)) return;
        async Task<JsonNode?> Next(long at)
        {
            if (t.Given) return await GivenAsync(new JsonObject { ["path"] = t.Path, ["written"] = t.Written, ["size"] = t.Size, ["from"] = at, ["count"] = (int)Math.Min(LiveFiles.Chunk, to - at + 1) }, http.RequestAborted);
            Task<JsonNode?> Ask() => FilesAsync("read", new JsonObject { ["id"] = t.Id, ["from"] = at, ["count"] = (int)Math.Min(LiveFiles.Chunk, to - at + 1) }, http.RequestAborted);
            try { return await Ask(); }
            catch (PipeException e) when (e.Message == LiveFiles.Unknown && t.Path is not null)
            {
                // The program that reads the files was started anew, for example because he signed in to Windows. The same file goes on, a changed one does not.
                var again = await FilesAsync("open", new JsonObject { ["path"] = t.Path }, http.RequestAborted);
                if (again?["size"]?.GetValue<long>() != t.Size || again["written"]?.GetValue<string>() != t.Written) throw new PipeException("That file changed on the PC while it was being sent. Start it again.");
                t.Id = again["id"]!.GetValue<string>();
                return await Ask();
            }
        }
        try
        {
            // One piece is always fetched ahead, so that the line never waits for the disk.
            for (var (at, coming) = (from, Next(from)); at <= to;)
            {
                var data = Convert.FromBase64String((await coming)!["data"]!.GetValue<string>());
                if (data.Length == 0) throw new PipeException("The file ended too early.");
                at += data.Length;
                if (at <= to) coming = Next(at);
                await http.Response.Body.WriteAsync(data, http.RequestAborted);
                lock (_gate) t.Until = time.GetUtcNow() + TicketLife;
            }
        }
        catch (Exception e) when (e is PipeException or IOException or OperationCanceledException)
        {
            // Half a file must never look like a whole one. The phone sees a broken line and can go on from there.
            if (e is PipeException) logger.LogWarning("A download broke off: {Why}", e.Message);
            http.Abort();
        }
    }

    private static string KindOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf", ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".gif" => "image/gif", ".heic" => "image/heic", ".webp" => "image/webp",
        ".mp4" => "video/mp4", ".mov" => "video/quicktime", ".mp3" => "audio/mpeg", ".m4a" => "audio/mp4", ".wav" => "audio/wav", ".zip" => "application/zip", ".txt" or ".log" or ".md" or ".csv" => "text/plain; charset=utf-8",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        _ => "application/octet-stream",
    };

    public bool Open { get { lock (_gate) return _pipe is not null; } }

    /// <summary>Carries everything both ways until one side is gone. The newest line wins: a phone that comes back after a break takes over from its own old line.</summary>
    public async Task CarryAsync(WebSocket phone, string? token, CancellationToken gone)
    {
        string pipe;
        using var line = CancellationTokenSource.CreateLinkedTokenSource(gone);
        lock (_gate)
        {
            if (_pipe is null) return;
            _line?.Cancel();
            (_line, pipe) = (line, _pipe);
        }
        var why = "The live screen has ended.";
        try
        {
            await using var screen = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
            try { await screen.ConnectAsync(15_000, line.Token); }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
            {
                lock (_gate) if (_pipe == pipe) _pipe = null;
                return;
            }
            if (OperatingSystem.IsWindows() && paths.PipePrefix == "PcRemote" && !Pipe.MadeBy(screen, ServiceSid.System)) { logger.LogError("Another program pretends to be the live screen."); why = "Another program pretends to be the live screen. Restart the PC."; return; }
            var down = Task.Run(async () =>
            {
                while (await LiveWire.ReadAsync(screen, LiveWire.Most, line.Token) is { } m) await phone.SendAsync(m, WebSocketMessageType.Binary, true, line.Token);
            }, CancellationToken.None);
            var up = Task.Run(async () =>
            {
                var room = new byte[64 * 1024];
                using var whole = new MemoryStream();
                while (true)
                {
                    var r = await phone.ReceiveAsync(room, line.Token);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    if (whole.Length + r.Count > LiveWire.MostOrder) return;
                    whole.Write(room, 0, r.Count);
                    if (!r.EndOfMessage) continue;
                    if (whole.Length > 0) await LiveWire.WriteAsync(screen, whole.ToArray(), line.Token);
                    whole.SetLength(0);
                }
            }, CancellationToken.None);
            // Whoever looks at the screen is there, so his session does not grow old meanwhile. Its longest time stays as it is.
            var stay = Task.Run(async () =>
            {
                while (sessions.IsValid(token, phones.Current)) await Task.Delay(TimeSpan.FromSeconds(20), line.Token);
            }, CancellationToken.None);
            var first = await Task.WhenAny(down, up, stay);
            if (first == stay) why = "Your session is over. Unlock again.";
            await line.CancelAsync();
            try { await Task.WhenAll(down, up, stay); }
            catch (Exception e) when (e is OperationCanceledException or IOException or WebSocketException or ObjectDisposedException) { /* The line is over. */ }
        }
        catch (OperationCanceledException) { /* The line is over. */ }
        finally
        {
            lock (_gate) if (_line == line) _line = null;
            if (phone.State is WebSocketState.Open or WebSocketState.CloseReceived)
                try { using var soon = new CancellationTokenSource(2000); await phone.CloseAsync(WebSocketCloseStatus.NormalClosure, why, soon.Token); } catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException) { /* Gone already. */ }
        }
    }
}

internal static class LiveApi
{
    public static void Map(RouteGroupBuilder signedIn)
    {
        signedIn.MapGet("/live", (LiveLink live, HttpContext http) => TryAsync(() => live.StateAsync(http.RequestAborted)));
        signedIn.MapPost("/live/plan", (LiveLink live, HttpContext http) => TryAsync(() => live.PlanAsync(http.RequestAborted)));
        signedIn.MapPost("/live/start", async (LiveLink live, HttpContext http) =>
        {
            JsonObject? body;
            try { body = await JsonNode.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted) as JsonObject; } catch (JsonException) { body = null; }
            if (body?["plan"] is not JsonValue p || !p.TryGetValue<string>(out var plan) || body["proof"] is not JsonObject proof) return Api.Say(400, "That did not work. Try again.");
            return await TryAsync(async () => { await live.StartAsync(plan, (JsonObject)proof.DeepClone(), http.RequestAborted); return new JsonObject { ["open"] = true }; });
        });
        signedIn.MapPost("/live/stop", (LiveLink live) => { live.Close(); return Results.NoContent(); });
        signedIn.MapPost("/live/attention", (LiveLink live, HttpContext http) => TryAsync(() => live.AttentionAsync(http.RequestAborted)));
        // Only looking and changing one thing at a time. "read" is not here: the content of a file goes out as a download only.
        string[] asks = ["places", "list", "search", "packed", "folder", "rename", "recycle", "begin", "end", "forget"];
        signedIn.MapPost("/files/{verb}", async (string verb, LiveLink live, ChainedLog log, HttpContext http) =>
        {
            if (!asks.Contains(verb) && verb is not ("download" or "pack")) return Results.NotFound();
            JsonObject body;
            // Four thousand chosen things have long names together.
            if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } most) most.MaxRequestBodySize = LiveFiles.Chunk;
            try { body = await JsonNode.ParseAsync(http.Request.Body, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }, cancellationToken: http.RequestAborted) as JsonObject ?? []; }
            catch (Exception e) when (e is JsonException or BadHttpRequestException) { return Api.Say(400, "Something is wrong in that request."); }
            return await TryAsync(async () =>
            {
                string Named(string field) => body[field] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Length > 300 ? s[..300] : s : "";
                // No log, no action.
                if (verb is "folder" or "rename" or "recycle") log.Write("file", $"{verb}: {Named("path")} {Named("name")}".TrimEnd());
                if (verb == "begin") log.Write("file", $"from the phone: {Named("name")} into {Named("folder")}");
                var said = await live.FilesAsync(verb == "download" ? "open" : verb, body, http.RequestAborted);
                // Both a file and a finished zip are fetched the same way.
                return verb == "download" || verb == "packed" && said?["id"] is not null ? live.Offer((JsonObject)said!) : said;
            });
        });
        signedIn.MapPost("/chats/{id}/give/{n:long}", (string id, long n, ChatStore chats, LiveLink live, HttpContext http) =>
            chats.Line(id, n)?.GivenPath is { } path ? TryAsync(async () => await live.OfferGivenAsync(path, http.RequestAborted)) : Task.FromResult(Api.Say(404, "That file is not offered any more.")));
        signedIn.MapPost("/files/put/{id}/{from:long}", async (string id, long from, LiveLink live, HttpContext http) =>
        {
            if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } most) most.MaxRequestBodySize = LiveFiles.Chunk;
            using var data = new MemoryStream();
            try { await http.Request.Body.CopyToAsync(data, http.RequestAborted); } catch (BadHttpRequestException) { return Api.Say(400, "That piece is too large."); }
            return await TryAsync(() => live.FilesAsync("write", new JsonObject { ["id"] = id, ["from"] = from, ["data"] = Convert.ToBase64String(data.GetBuffer(), 0, (int)data.Length) }, http.RequestAborted));
        });
        signedIn.MapGet("/live/line", async (LiveLink live, HttpContext http) =>
        {
            if (!http.WebSockets.IsWebSocketRequest) return Api.Say(400, "That is a line for the live screen.");
            if (!live.Open) return Api.Say(409, "The live screen is not open.");
            using var line = await http.WebSockets.AcceptWebSocketAsync();
            await live.CarryAsync(line, http.Request.Cookies[Sessions.Cookie], http.RequestAborted);
            return Results.Empty;
        });
    }

    /// <summary>For the phone's own download program, which has no session of its own.</summary>
    public static void MapTake(RouteGroupBuilder api) => api.MapMethods("/take/{ticket}/{name}", ["GET", "HEAD"], (string ticket, string name, LiveLink live, HttpContext http) => live.TakeAsync(ticket, http));

    private static async Task<IResult> TryAsync(Func<Task<JsonNode?>> work)
    {
        try { return Results.Text((await work())?.ToJsonString() ?? "{}", "application/json"); }
        catch (PipeException e) { return Api.Say(409, e.Message); }
    }
}

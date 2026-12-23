using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fido2NetLib;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>
/// Brings this PC over to a new phone. The old phone opens the way for ten minutes and shows a code to scan, the new one makes a key of its own, and the old one signs with its face that this very key takes its place.
/// Until that last signature nothing has changed. After it only the new phone can get in.
/// </summary>
public sealed class MoveTicket(TimeProvider time)
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(10);
    private readonly Lock _gate = new();
    private sealed class Open { public required byte[] Digest, From; public required DateTimeOffset Until; public int Tries; public Phone? New; public JsonObject? Plan; public byte[]? Challenge; }
    private Open? _open;
    private Open? Now => _open is { } o && o.Until > time.GetUtcNow() ? o : _open = null;

    public bool IsOpen { get { lock (_gate) return Now is not null; } }

    /// <returns>The secret for the code. It is shown once and kept here only as a fingerprint.</returns>
    public (string Secret, DateTimeOffset Until) Begin(Phone old)
    {
        var secret = RandomNumberGenerator.GetBytes(16);
        lock (_gate) { _open = new Open { Digest = SHA256.HashData(secret), From = old.CredentialId, Until = time.GetUtcNow() + Life }; return (Base64Url.EncodeToString(secret), _open.Until); }
    }
    public void Close() { lock (_gate) _open = null; }

    /// <summary>Five wrong tries end it.</summary>
    public bool Check(string? secret)
    {
        lock (_gate)
        {
            if (Now is not { } o) return false;
            byte[] said;
            try { said = secret is { Length: > 0 and <= 60 } ? Base64Url.DecodeFromChars(secret) : []; } catch (FormatException) { said = []; }
            if (CryptographicOperations.FixedTimeEquals(SHA256.HashData(said), o.Digest)) return true;
            if (++o.Tries >= 5) _open = null;
            return false;
        }
    }

    /// <summary>The new phone has made its key. A second one takes the place of the first, and the old phone sees which one it is.</summary>
    public bool Offer(Phone phone) { lock (_gate) { if (Now is not { } o) return false; (o.New, o.Plan, o.Challenge) = (phone, null, null); return true; } }
    public Phone? Offered(Phone old) { lock (_gate) return Now is { } o && old.IsSame(o.From) ? o.New : null; }

    public void Plan(JsonObject plan, byte[] challenge) { lock (_gate) if (Now is { } o) (o.Plan, o.Challenge) = (plan, challenge); }
    /// <summary>One try for each plan.</summary>
    public (Phone New, byte[] Challenge)? Take(string id)
    {
        lock (_gate)
        {
            if (Now is not { New: { } n, Challenge: { } c } o || o.Plan?["plan"]?.GetValue<string>() != id) return null;
            (o.Plan, o.Challenge) = (null, null);
            return (n, c);
        }
    }

    /// <summary>Four digits that both phones show. They come from the new key, so nobody can put another phone in between.</summary>
    public static string CodeOf(Phone phone) => (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(SHA256.HashData(phone.PublicKey)) % 10000).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
    public static IReadOnlyList<string> Words(Phone phone) => [$"Move this PC to the new phone \"{Plain(phone.DeviceName)}\"", $"Both phones show the number {CodeOf(phone)}", $"The key of the new phone: {Convert.ToHexStringLower(SHA256.HashData(phone.PublicKey))[..24]}", "This phone cannot get in any more after that"];
    private static string Plain(string s) => new([.. s.Where(c => !char.IsControl(c) && c != '"').Take(60)]);
}

internal static class MoveApi
{
    /// <summary>What a phone that is not known yet may ask while the way is open, and nothing else.</summary>
    public static bool ForNewPhone(HttpRequest q) => q.Path.StartsWithSegments("/api") ? q.Path.Value is "/api/state" or "/api/move/claim" or "/api/move/finish" or "/api/move/wait" : HttpMethods.IsGet(q.Method);

    public static void Map(RouteGroupBuilder api, RouteGroupBuilder signedIn)
    {
        signedIn.MapPost("/move/begin", (PhoneStore phones, MoveTicket move, ChainedLog log) =>
        {
            log.Write("move", "the way for a new phone was opened for ten minutes");
            var (secret, until) = move.Begin(phones.Current!);
            return Json(new JsonObject { ["secret"] = secret, ["until"] = until.ToString("O") });
        });
        signedIn.MapPost("/move/stop", (MoveTicket move) => { move.Close(); return Results.NoContent(); });
        signedIn.MapGet("/move", (PhoneStore phones, MoveTicket move) => Json(move.Offered(phones.Current!) is { } n ? new JsonObject { ["open"] = true, ["phone"] = n.DeviceName, ["code"] = MoveTicket.CodeOf(n) } : new JsonObject { ["open"] = move.IsOpen }));

        // The new phone.
        api.MapPost("/move/claim", async (HttpContext http, MoveTicket move, SetupTicket ticket, Passkeys passkeys, GatewayConfig config, ChainedLog log) =>
        {
            var body = await BodyAsync(http);
            if (!move.IsOpen || !move.Check(Text(body, "secret"))) { log.Write("move", "a wrong or old code for a new phone"); return Api.Say(403, "That code is wrong or too old. Make a new one on your old phone."); }
            var (caller, handle, host) = (Door.CallerOf(http), RandomNumberGenerator.GetBytes(32), config.Sibling(http.Request.Headers.Origin) ?? config.Host);
            ticket.Open(caller.Text, handle, host);
            return Results.Text(passkeys.BeginEnrol(caller.Text, handle, host).ToJson(), "application/json");
        });
        api.MapPost("/move/finish", async (HttpContext http, MoveTicket move, SetupTicket ticket, Passkeys passkeys, TailnetBook book, TimeProvider time, ChainedLog log) =>
        {
            var caller = Door.CallerOf(http);
            AuthenticatorAttestationRawResponse? reply;
            try { reply = (await BodyAsync(http)).Deserialize<AuthenticatorAttestationRawResponse>(); } catch (Exception e) when (e is JsonException or FormatException or NotSupportedException) { reply = null; }
            if (reply is null || ticket.Take(caller.Text) is not { } t || await passkeys.FinishEnrolAsync(caller.Text, reply, http.RequestAborted) is not { } made) return Api.Say(400, "The key of this phone was not accepted. Scan the code again.");
            var (addresses, name) = book.AllOf(caller.Address);
            var phone = new Phone { CredentialId = made.Id, PublicKey = made.PublicKey, SignCount = made.SignCount, UserHandle = t.Handle, Addresses = addresses, DeviceName = name, Synced = made.IsBackupEligible, AddedAt = time.GetUtcNow(), Host = t.Host };
            log.Write("move", $"a new phone waits for the yes of the old one: {name}, {string.Join(" and ", addresses)}");
            return move.Offer(phone) ? Json(new JsonObject { ["code"] = MoveTicket.CodeOf(phone) }) : Api.Say(409, "The ten minutes are over. Make a new code on your old phone.");
        });
        api.MapGet("/move/wait", (HttpContext http, PhoneStore phones, MoveTicket move) => Json(new JsonObject { ["state"] = phones.Current?.Owns(Door.CallerOf(http).Address) == true ? "moved" : move.IsOpen ? "waiting" : "over" }));

        // The old phone again: it signs with its face that this key takes its place. The administrator helper keeps its own copy of the phone's key, so it makes the words and checks the signature itself.
        signedIn.MapPost("/move/plan", async (PhoneStore phones, MoveTicket move, AppPaths paths, GatewayConfig config, HttpContext http) =>
        {
            var old = phones.Current!;
            if (move.Offered(old) is not { } n) return Api.Say(409, "The new phone has not scanned the code yet.");
            JsonObject? plan = null;
            if (File.Exists(paths.AdminPin))
                try { plan = await Pipe.AskAsync(paths.Pipe("admin"), "phone-plan", new JsonObject { ["phone"] = JsonSerializer.SerializeToNode(n, GatewayJson.Default.Phone) }, TimeSpan.FromSeconds(20), LiveLink.Absent, http.RequestAborted) as JsonObject; }
                catch (PipeException e) { return Api.Say(409, e.Message); }
            var words = MoveTicket.Words(n);
            var id = plan?["plan"]?.GetValue<string>() ?? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var challenge = AdminService.ChallengeOf(id, words);
            plan ??= new JsonObject { ["plan"] = id, ["lines"] = new JsonArray([.. words.Select(w => (JsonNode)w)]), ["sign"] = new JsonObject { ["challenge"] = Base64Url.EncodeToString(challenge), ["rpId"] = old.Host ?? config.Host, ["credential"] = Base64Url.EncodeToString(old.CredentialId), ["seconds"] = 120 } };
            move.Plan(plan, challenge);
            return Json((JsonObject)plan.DeepClone());
        });
        signedIn.MapPost("/move/confirm", async (PhoneStore phones, MoveTicket move, AppPaths paths, GatewayConfig config, Sessions sessions, LiveLink live, ChainedLog log, HttpContext http) =>
        {
            var body = await BodyAsync(http);
            var old = phones.Current!;
            if (Text(body, "plan") is not { } id || body["proof"] is not JsonObject proof || move.Take(id) is not { } t) return Api.Say(409, "That does not wait here any more. Tap once more.");
            if (await AdminService.SignedAsync(new AdminPin(old, old.Host ?? config.Host, default), t.Challenge, proof) is null) { log.Write("move", "refused: the signature was not right"); return Api.Say(403, "The signature is not right. Nothing was changed."); }
            // No log, no action.
            log.Write("move", $"moving to the new phone: {t.New.DeviceName}, {string.Join(" and ", t.New.Addresses)}");
            if (File.Exists(paths.AdminPin))
                try { await Pipe.AskAsync(paths.Pipe("admin"), "phone-move", new JsonObject { ["plan"] = id, ["proof"] = proof.DeepClone() }, TimeSpan.FromSeconds(20), LiveLink.Absent, http.RequestAborted); }
                catch (PipeException e) { return Api.Say(409, e.Message); }
            if (!phones.Replace(old.CredentialId, t.New)) return Api.Say(409, "This phone was removed at the PC in the meantime.");
            move.Close();
            sessions.End();
            live.Close();
            return Results.NoContent();
        });
    }

    private static IResult Json(JsonObject o) => Results.Text(o.ToJsonString(), "application/json");
    private static string? Text(JsonObject body, string name) => body[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    internal static async Task<JsonObject> BodyAsync(HttpContext http)
    {
        try { return await JsonNode.ParseAsync(http.Request.Body, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }, cancellationToken: http.RequestAborted) as JsonObject ?? []; }
        catch (Exception e) when (e is JsonException or BadHttpRequestException) { return []; }
    }
}

/// <summary>The other PCs of the owner, for the app that comes from this one. It is only a list of names: every PC keeps its own door, its own key and its own yes.</summary>
internal static class SiblingApi
{
    public const int Most = 10;
    public static void Map(RouteGroupBuilder signedIn)
    {
        signedIn.MapGet("/pcs", (AppPaths paths, GatewayConfig config) => Results.Text(new JsonObject { ["list"] = Read(paths), ["found"] = Found(paths, config), ["network"] = config.Network }.ToJsonString(), "application/json"));
        signedIn.MapPost("/pcs", async (HttpContext http, AppPaths paths, GatewayConfig config, ChainedLog log) =>
        {
            if ((await MoveApi.BodyAsync(http))["list"] is not JsonArray { Count: <= Most } list) return Api.Say(400, $"The most is {Most} PCs.");
            var clean = new JsonArray();
            foreach (var one in list)
            {
                if (one is not JsonObject o || o["host"] is not JsonValue h || !h.TryGetValue<string>(out var host) || !config.IsSibling(host) || host == config.Host) return Api.Say(400, "That is no PC of your private network.");
                if (clean.Any(c => c!["host"]!.GetValue<string>() == host)) return Api.Say(400, "That PC is on the list twice.");
                var name = o["name"] is JsonValue n && n.TryGetValue<string>(out var s) ? new string([.. s.Where(c => !char.IsControl(c)).Take(40)]).Trim() : "";
                clean.Add(new JsonObject { ["host"] = host, ["name"] = name.Length > 0 ? name : host.Split('.')[0] });
            }
            log.Write("pcs", $"the list of your other PCs: {(clean.Count == 0 ? "empty" : string.Join(", ", clean.Select(c => c!["name"])))}");
            AtomicFile.Write(paths.Siblings, System.Text.Encoding.UTF8.GetBytes(clean.ToJsonString()));
            return Results.NoContent();
        });
    }

    private static JsonArray Read(AppPaths paths) { try { return AtomicFile.ReadOrNull(paths.Siblings) is { } b && JsonNode.Parse(b) is JsonArray a ? a : []; } catch (JsonException) { return []; } }

    /// <summary>Other Windows PCs in the private network. Whether PC Remote runs there, the phone finds out by knocking.</summary>
    private static JsonArray Found(AppPaths paths, GatewayConfig config)
    {
        try
        {
            if (AtomicFile.ReadOrNull(paths.TailnetInbox) is not { Length: < 256 * 1024 } bytes || JsonSerializer.Deserialize(bytes, CoreJson.Default.TailnetNote) is not { Devices: { } devices }) return [];
            return [.. devices.Where(d => d is { Os: not null, Dns: not null } && d.Os.Equals("windows", StringComparison.OrdinalIgnoreCase) && config.IsSibling(d.Dns) && d.Dns != config.Host).Take(30).Select(d => (JsonNode)new JsonObject { ["host"] = d.Dns, ["name"] = d.Name, ["online"] = d.Online })];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }
}

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Fido2NetLib;
using PcRemote.Core;

namespace PcRemote.Gateway;

public sealed record StateReply([property: JsonPropertyName("step")] string Step, [property: JsonPropertyName("version")] string Version, [property: JsonPropertyName("name")] string? Name = null);
public sealed record Problem([property: JsonPropertyName("message")] string Message);
public sealed record CodeRequest([property: JsonPropertyName("code")] string? Code);
[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(GatewayConfig))]
[JsonSerializable(typeof(LogEntry))]
[JsonSerializable(typeof(Phone))]
[JsonSerializable(typeof(SetupCodeRecord))]
[JsonSerializable(typeof(StateReply))]
[JsonSerializable(typeof(Problem))]
[JsonSerializable(typeof(CodeRequest))]
[JsonSerializable(typeof(LogView))]
[JsonSerializable(typeof(PcStatus))]
[JsonSerializable(typeof(BrainSettings))]
[JsonSerializable(typeof(FolderRules))]
[JsonSerializable(typeof(Journal))]
[JsonSerializable(typeof(AdminPin))]
[JsonSerializable(typeof(PushRecord))]
[JsonSerializable(typeof(List<Reminder>))]
[JsonSerializable(typeof(IReadOnlyList<ReminderView>))]
[JsonSerializable(typeof(NewReminder))]
[JsonSerializable(typeof(MailBook))]
[JsonSerializable(typeof(EarsSettings))]
[JsonSerializable(typeof(IReadOnlyList<MailView>))]
[JsonSerializable(typeof(NewMail))]
[JsonSerializable(typeof(ThinkSettings))]
[JsonSerializable(typeof(PushAddress))]
[JsonSerializable(typeof(AlertView))]
[JsonSerializable(typeof(IReadOnlyList<Recipe>))]
[JsonSerializable(typeof(SaveRecipe))]
[JsonSerializable(typeof(Pressed))]
[JsonSerializable(typeof(YesNo))]
[JsonSerializable(typeof(Dictionary<string, int>))]
[JsonSerializable(typeof(IReadOnlyList<ChatHead>))]
[JsonSerializable(typeof(ChatView))]
[JsonSerializable(typeof(SayRequest))]
[JsonSerializable(typeof(Switch))]
[JsonSerializable(typeof(Started))]
[JsonSerializable(typeof(TurnEvent))]
internal sealed partial class GatewayJson : JsonSerializerContext;

internal static class Api
{
    public static readonly string Version = typeof(Api).Assembly.GetName().Version!.ToString(3);
    private const int MaxBody = 64 * 1024;

    /// <summary>Windows says it in two ways, Linux in one, and the chat file in its own.</summary>
    public static bool DiskIsFull(Exception e) => e is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 13 } || e is IOException && (e.HResult & 0xFFFF) is 112 or 39 or 28;

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api").AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (LogUnavailableException e)
            {
                // No log, no action.
                return Say(503, e.InnerException is { } inner && DiskIsFull(inner) ? "The disk of the PC is full, so nothing can be written down and nothing is done." : "The log cannot be written, so nothing is done.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or Microsoft.Data.Sqlite.SqliteException)
            {
                context.HttpContext.RequestServices.GetRequiredService<ILogger<Door>>().LogError(e, "A file could not be used.");
                return Say(503, DiskIsFull(e) ? "The disk of the PC is full, so nothing can be saved and nothing is done." : "The PC could not read or save a file, so nothing is done.");
            }
            catch (Exception e) when (e is not OperationCanceledException && !context.HttpContext.Response.HasStarted)
            {
                context.HttpContext.RequestServices.GetRequiredService<ILogger<Door>>().LogError(e, "A request could not be answered.");
                return Say(500, "Something went wrong on the PC. The details are in its event log.");
            }
        });

        api.MapGet("/state", (HttpContext http, PhoneStore phones, Sessions sessions) =>
        {
            var step = phones.Current is null ? "setup" : !phones.Current.Owns(Door.CallerOf(http).Address) ? "new-phone" : sessions.IsValid(http.Request.Cookies[Sessions.Cookie], phones.Current) ? "in" : "sign-in";
            return Json(new StateReply(step, Version, Environment.MachineName), GatewayJson.Default.StateReply);
        });

        api.MapPost("/setup/begin", async (HttpContext http, PhoneStore phones, SetupCode code, Passkeys passkeys, ChainedLog log, SetupTicket ticket) =>
        {
            var caller = Door.CallerOf(http);
            if (await ReadAsync(http, GatewayJson.Default.CodeRequest) is not { Code: { Length: > 0 and <= 40 } typed }) return Say(400, "Type the code shown on the PC.");
            if (phones.Current is not null) return Say(409, "A phone is already added.");
            log.Write("setup", "a setup code was tried");
            if (!code.Check(typed))
            {
                log.Write("setup", "the setup code was wrong or too old");
                return Say(403, "That code is wrong or too old. After five wrong tries a new one must be made at the PC.");
            }
            var (handle, host) = (RandomNumberGenerator.GetBytes(32), http.RequestServices.GetRequiredService<GatewayConfig>().Sibling(http.Request.Headers.Origin));
            ticket.Open(caller.Text, handle, host);
            return Results.Text(passkeys.BeginEnrol(caller.Text, handle, host).ToJson(), "application/json");
        });

        api.MapPost("/setup/finish", async (HttpContext http, PhoneStore phones, Passkeys passkeys, Sessions sessions,
            ChainedLog log, SetupTicket ticket, TailnetBook book, TimeProvider time) =>
        {
            var caller = Door.CallerOf(http);
            var reply = await ReadLibraryAsync<AuthenticatorAttestationRawResponse>(http);
            if (reply is null || ticket.Take(caller.Text) is not { } t) return Say(400, "That did not work. Start again with the code.");
            if (await passkeys.FinishEnrolAsync(caller.Text, reply, http.RequestAborted) is not { } made)
            {
                log.Write("setup", "the phone's passkey was not accepted");
                return Say(400, "The phone's passkey was not accepted. Start again with the code.");
            }
            var (addresses, name) = book.AllOf(caller.Address);
            // Written first: if the log fails, no phone is added.
            log.Write("setup", $"adding this phone: {name}, {string.Join(" and ", addresses)}");
            var phone = new Phone
            {
                CredentialId = made.Id, PublicKey = made.PublicKey, SignCount = made.SignCount, UserHandle = t.Handle, Host = t.Host,
                Addresses = addresses, DeviceName = name, Synced = made.IsBackupEligible, AddedAt = time.GetUtcNow(),
            };
            if (!phones.TryAdd(phone))
            {
                log.Write("setup", "that phone was not added: another one was there first, or the setup was cancelled at the PC");
                return Say(409, "The setup was cancelled at the PC, or another phone was added first.");
            }
            SetCookie(http, sessions.Begin(phone));
            return Json(new StateReply("in", Version), GatewayJson.Default.StateReply);
        });

        api.MapPost("/sign-in/begin", (HttpContext http, PhoneStore phones, Passkeys passkeys) =>
            phones.Current is { } phone
                ? Results.Text(passkeys.BeginSignIn(Door.CallerOf(http).Text, phone).ToJson(), "application/json")
                : Say(409, "No phone is added yet."));

        api.MapPost("/sign-in/finish", async (HttpContext http, PhoneStore phones, Passkeys passkeys, Sessions sessions, ChainedLog log) =>
        {
            var caller = Door.CallerOf(http);
            var reply = await ReadLibraryAsync<AuthenticatorAssertionRawResponse>(http);
            if (reply is null || phones.Current is not { } phone) return Say(400, "That did not work. Try again.");
            if (await passkeys.FinishSignInAsync(caller.Text, phone, reply, http.RequestAborted) is not { } result)
            {
                log.Write("sign-in", "refused: the passkey did not match");
                return Say(403, "The passkey was not accepted. Try again.");
            }
            log.Write("sign-in", $"signed in from {caller.Text}");
            if (!phones.Accept(phone.CredentialId, result.SignCount)) return Say(403, "This phone was removed at the PC.");
            SetCookie(http, sessions.Begin(phone));
            return Json(new StateReply("in", Version), GatewayJson.Default.StateReply);
        });

        var signedIn = api.MapGroup("").AddEndpointFilter(async (context, next) =>
        {
            var services = context.HttpContext.RequestServices;
            return services.GetRequiredService<Sessions>().IsValid(context.HttpContext.Request.Cookies[Sessions.Cookie], services.GetRequiredService<PhoneStore>().Current) ? await next(context) : Say(401, "Sign in again.");
        });

        signedIn.MapGet("/status", async (Telemetry telemetry, HttpContext http) =>
            Json(await telemetry.ReadAsync(http.RequestAborted), GatewayJson.Default.PcStatus));

        signedIn.MapGet("/log", (AppPaths paths, long? known) => Json(ChainedLog.Look(paths.Log, 50, known), GatewayJson.Default.LogView));

        MoveApi.Map(api, signedIn);
        SiblingApi.Map(signedIn);
        ChatApi.Map(signedIn);
        LiveApi.Map(signedIn);
        LiveApi.MapTake(api);

        signedIn.MapPost("/sign-out", (HttpContext http, Sessions sessions, LiveLink live, ChainedLog log) =>
        {
            sessions.End();
            live.Close();
            http.Response.Cookies.Delete(Sessions.Cookie, CookieRules());
            log.Write("sign-out", "signed out");
            return Results.NoContent();
        });

        signedIn.MapPost("/close", (Sessions sessions, ClosedSign closed, LiveLink live, ChainedLog log) =>
        {
            // Closing always works, even when the log does not.
            sessions.End();
            live.Close();
            var kept = closed.PutUp();
            log.Write("closed", "the door was closed from the phone");
            return kept ? Results.NoContent() : Say(503, "The door is closed, but only until the PC restarts: its disk refused to save that.");
        });
    }

    private static IResult Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) => Results.Json(value, type);
    internal static IResult Say(int status, string message) => Results.Json(new Problem(message), GatewayJson.Default.Problem, statusCode: status);

    private static CookieOptions CookieRules() => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/" };
    private static void SetCookie(HttpContext http, string token) => http.Response.Cookies.Append(Sessions.Cookie, token, CookieRules());

    internal static async Task<T?> ReadAsync<T>(HttpContext http, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, int most = MaxBody) where T : class
    {
        if (most > MaxBody && http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = most;
        if (await BodyAsync(http, most) is not { } body) return null;
        try { return JsonSerializer.Deserialize(body, type); }
        catch (JsonException) { return null; }
    }

    private static async Task<T?> ReadLibraryAsync<T>(HttpContext http) where T : class
    {
        if (await BodyAsync(http) is not { } body) return null;
        try { return JsonSerializer.Deserialize<T>(body); }
        catch (Exception e) when (e is JsonException or FormatException or NotSupportedException) { return null; }
    }

    private static async Task<byte[]?> BodyAsync(HttpContext http, int most = MaxBody)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        try
        {
            while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
            {
                if (buffer.Length + read > most) return null;
                buffer.Write(chunk, 0, read);
            }
        }
        catch (BadHttpRequestException) { return null; }
        return buffer.ToArray();
    }
}

/// <summary>Links "the code was right" to "the passkey was made": same phone, once, within two minutes.</summary>
public sealed class SetupTicket(TimeProvider time)
{
    private readonly Lock _gate = new();
    private (string Address, byte[] Handle, string? Host, DateTimeOffset Until)? _open;

    /// <param name="host">The PC from which the app comes. Null: this one.</param>
    public void Open(string address, byte[] handle, string? host = null)
    {
        lock (_gate) _open = (address, handle, host, time.GetUtcNow() + Passkeys.Life);
    }

    public bool IsOpenFor(string address)
    {
        lock (_gate) return _open is { } o && o.Address == address && o.Until > time.GetUtcNow();
    }

    public bool IsOpen { get { lock (_gate) return _open is { } o && o.Until > time.GetUtcNow(); } }

    public (byte[] Handle, string? Host)? Take(string address)
    {
        lock (_gate)
        {
            var open = _open;
            _open = null;
            return open is { } o && o.Address == address && o.Until > time.GetUtcNow() ? (o.Handle, o.Host) : null;
        }
    }
}

/// <summary>Finds the second private address of the same device, so the phone is known whichever one it uses.</summary>
public sealed class TailnetBook(AppPaths paths, TimeProvider time)
{
    public (string[] Addresses, string Name) AllOf(System.Net.IPAddress seen)
    {
        var alone = (new[] { seen.ToString() }, "name unknown");
        try
        {
            if (AtomicFile.ReadOrNull(paths.TailnetInbox) is not { Length: < 256 * 1024 } bytes) return alone;
            var note = JsonSerializer.Deserialize(bytes, CoreJson.Default.TailnetNote);
            if (note?.Devices is null || time.GetUtcNow() - note.ReadAt > TimeSpan.FromMinutes(10)) return alone;
            foreach (var device in note.Devices)
            {
                var all = device.Addresses.Select(a => (Ok: TailnetAddress.TryParse(a, out var ip), Ip: ip)).Where(x => x.Ok).Select(x => x.Ip).Distinct().ToArray();
                if (all.Length <= 2 && all.Contains(seen)) return (all.Select(a => a.ToString()).ToArray(), device.Name);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { /* The address we saw is enough to go on. */ }
        return alone;
    }
}

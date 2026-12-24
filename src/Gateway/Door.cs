using System.Net;
using Microsoft.Extensions.Primitives;

namespace PcRemote.Gateway;

/// <summary>Who is knocking, as reported by Tailscale on this PC.</summary>
public sealed record Caller(IPAddress Address, string Text);

/// <summary>
/// The first lock. Every request must pass it before any page, picture or answer is given.
/// It does not replace the passkey: a program on this PC could fake these headers, but not a Face ID signature.
/// </summary>
public sealed class Door(GatewayConfig config, PhoneStore phones, SetupCode code, SetupTicket ticket, MoveTicket move, ClosedSign closed, ChainedLog log, TimeProvider time, ILogger<Door> logger) : IMiddleware
{
    private const string Key = "pcr.caller";
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _logged = [];

    public static Caller CallerOf(HttpContext http) =>
        http.Items[Key] as Caller ?? throw new InvalidOperationException("The door was not passed.");

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var http = context;
        SetHeaders(http.Response.Headers, config.Network);
        if (Refusal(http, out var caller, out var app, out var fault) is { } reason)
        {
            Note(reason, fault);
            // The same bare answer for every reason, so a stranger learns nothing.
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        // The app of this phone comes from another PC of its owner. Only that one address may read the answers.
        if (app is not null)
        {
            var h = http.Response.Headers;
            (h.AccessControlAllowOrigin, h.AccessControlAllowCredentials, h.Vary) = (app, "true", "Origin");
            h.AccessControlExposeHeaders = "Content-Range, ETag, Content-Disposition";
            if (HttpMethods.IsOptions(http.Request.Method))
            {
                (h.AccessControlAllowMethods, h.AccessControlAllowHeaders, h.AccessControlMaxAge) = ("GET, POST", "Content-Type, Range", "600");
                http.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
        }
        http.Items[Key] = caller;
        await next(http);
    }

    /// <param name="app">The address of the app, when it comes from another PC of the owner.</param>
    private string? Refusal(HttpContext http, out Caller? caller, out string? app, out Exception? fault)
    {
        (caller, app, fault) = (null, null, null);
        var request = http.Request;
        if (closed.IsUp) return "the door is closed";
        if (http.Connection.RemoteIpAddress is not { } from || !IPAddress.IsLoopback(from)) return "not from this PC's own Tailscale";
        // Stops a web page open on this PC from reaching us under another name.
        if (!string.Equals(request.Host.Value, config.Host, StringComparison.Ordinal)) return "wrong address name";
        if (One(request.Headers["X-Forwarded-Proto"]) != "https") return "not https";
        // These header names and rules were read in Tailscale's own source (ipn/ipnlocal/serve.go): Serve overwrites whatever the caller sent.
        // Funnel is Tailscale's public option. It must never lead here.
        if (request.Headers.ContainsKey("Tailscale-Funnel-Request")) return "came from the public internet";
        if (!TailnetAddress.TryParse(One(request.Headers["X-Forwarded-For"]), out var address)) return "not from the private network";
        if (!string.Equals(One(request.Headers["Tailscale-User-Login"]), config.OwnerLogin, StringComparison.OrdinalIgnoreCase)) return "another person";
        Phone? phone;
        try { phone = phones.Current; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // In doubt, nobody gets in.
            fault = e;
            return "a record on the PC cannot be read";
        }
        // His app may come from another of his PCs: the one that this phone was added with, or any of his while a new phone is being added.
        var origin = One(request.Headers.Origin);
        if (origin is not null && origin != config.Origin && config.Sibling(origin) is { } sibling && request.Path.StartsWithSegments("/api") && (phone is null ? code.IsOpen || ticket.IsOpen : (phone.Host ?? config.Host) == sibling)) app = origin;
        if (HttpMethods.IsOptions(request.Method)) { if (app is null) return "asked by another website"; }
        // Download programs first ask how large a file is.
        else if (!HttpMethods.IsGet(request.Method) && !(HttpMethods.IsHead(request.Method) && request.Path.StartsWithSegments("/api/take")))
        {
            if (!HttpMethods.IsPost(request.Method)) return "unusual request";
            if (origin != config.Origin && app is null) return "sent by another website";
            // Pieces of a file have a kind of their own. Like JSON, another website cannot send it without being asked first.
            if (request.ContentType is not "application/json" && !(request.ContentType == "application/octet-stream" && (request.Path.StartsWithSegments("/api/files/put") || request.Path.StartsWithSegments("/api/ears")))) return "unusual content";
        }
        // Browsers let any website open such a line to anywhere. They only tell who it was.
        if (request.Headers.ContainsKey("Upgrade") && origin != config.Origin && app is null) return "a line opened by another website";
        // A link to the front page may be tapped anywhere. Everything else must come from our own page.
        if (One(request.Headers["Sec-Fetch-Site"]) is { } site && site is not ("same-origin" or "none") && !(site == "same-site" && (app is not null || request.Path.StartsWithSegments("/api/take"))) && !IsFrontPageLink(request)) return "asked by another website";

        try
        {
            if (phone is not null)
            {
                // While he moves to a new phone, that one may show its key, and nothing else.
                if (!phone.Owns(address) && !(move.IsOpen && MoveApi.ForNewPhone(request))) return "another device";
            }
            else if (!code.IsOpen && !ticket.IsOpenFor(address.ToString())) return "no phone is added and no setup code is open";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { fault = e; return "a record on the PC cannot be read"; }

        caller = new Caller(address, address.ToString());
        return null;
    }

    private static bool IsFrontPageLink(HttpRequest request) =>
        HttpMethods.IsGet(request.Method) && request.Path == "/" && One(request.Headers["Sec-Fetch-Mode"]) == "navigate" && One(request.Headers["Sec-Fetch-Dest"]) == "document";

    private static string? One(StringValues values) => values.Count == 1 ? values[0] : null;

    private void Note(string reason, Exception? fault)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            // One line an hour for each reason: a flood of knocks must not fill the disk. There are about fifteen reasons, all written above.
            if (_logged.TryGetValue(reason, out var at) && now - at < TimeSpan.FromHours(1)) return;
            _logged[reason] = now;
        }
        if (fault is not null) logger.LogError(fault, "A record in the private folder cannot be read.");
        try { log.Write("refused", reason); }
        catch (LogUnavailableException e) { logger.LogError(e, "The log cannot be written."); }
    }

    private static void SetHeaders(IHeaderDictionary h, string network)
    {
        // The page may also speak to the owner's other PCs, and to nobody else.
        h.ContentSecurityPolicy = $"default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' blob:; font-src 'self'; connect-src 'self' https://*.{network} wss://*.{network}; manifest-src 'self'; worker-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        h.StrictTransportSecurity = "max-age=31536000";
        h.XContentTypeOptions = "nosniff";
        h.XFrameOptions = "DENY";
        h["Referrer-Policy"] = "no-referrer";
        h["Cross-Origin-Opener-Policy"] = "same-origin";
        h["Cross-Origin-Resource-Policy"] = "same-origin";
        h["Permissions-Policy"] = "camera=(), microphone=(self), geolocation=(), payment=(), usb=(), publickey-credentials-get=(self), publickey-credentials-create=(self)";
        h.CacheControl = "no-store";
    }
}

/// <summary>The stop button. Once it is pressed on the phone, only someone at the PC can open the door again.</summary>
public sealed class ClosedSign(PcRemote.Core.AppPaths paths, TimeProvider time)
{
    private volatile bool _upInMemory;

    public bool IsUp
    {
        get
        {
            if (_upInMemory) return true;
            try
            {
                File.GetAttributes(paths.Closed);
                return true;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
            // Not being able to look counts as closed.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
        }
    }

    /// <summary>Always closes. If the disk refuses the sign, the door stays shut in memory until the gateway restarts, and the caller is told.</summary>
    public bool PutUp()
    {
        try
        {
            PcRemote.Core.AtomicFile.Write(paths.Closed, System.Text.Encoding.UTF8.GetBytes($$"""{"closedAt":"{{time.GetUtcNow():O}}"}"""));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _upInMemory = true;
            return false;
        }
    }

    public bool TakeDown()
    {
        if (!IsUp) return false;
        File.Delete(paths.Closed);
        return true;
    }
}

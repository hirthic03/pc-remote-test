using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>Where the phone can be reached, as its browser says, and our own key that proves the alert is from us.</summary>
public sealed record PushRecord
{
    [JsonPropertyName("privateKey")] public required string PrivateKey { get; set; }
    [JsonPropertyName("phone")] public string? Phone { get; set; }
    [JsonPropertyName("endpoint")] public string? Endpoint { get; set; }
    [JsonPropertyName("p256dh")] public string? P256dh { get; set; }
    [JsonPropertyName("auth")] public string? Auth { get; set; }
}
public sealed record PushAddress([property: JsonPropertyName("endpoint")] string? Endpoint, [property: JsonPropertyName("p256dh")] string? P256dh, [property: JsonPropertyName("auth")] string? Auth);
public sealed record AlertView([property: JsonPropertyName("key")] string Key, [property: JsonPropertyName("on")] bool On);

/// <summary>
/// Tells the phone that something waits, through the push service of its browser (Apple, Google, Mozilla or Microsoft). Free, no account.
/// The alert never says what it is about. It is encrypted for the phone, and the details stay inside the app.
/// </summary>
public sealed class Alerts(AppPaths paths, PhoneStore phones, GatewayConfig config, TimeProvider time, ILogger<Alerts> logger, HttpMessageHandler? wire = null) : IDisposable
{
    public const string Off = "Alerts are off.", Waits = "Something waits for your yes.", Ready = "Your answer is ready.", Test = "Alerts work.", Notice = "There is a notice about your PC. Look at the page PC.";
    private readonly HttpClient _http = new(wire ?? new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
    private readonly Lock _gate = new();

    /// <summary>The page names the address, so it is checked: only the push services themselves, never a place inside the house.</summary>
    internal static bool Known(string? endpoint) => endpoint is { Length: < 2000 } && Uri.TryCreate(endpoint, UriKind.Absolute, out var u) && u.Scheme == "https" && u.IsDefaultPort && u.UserInfo.Length == 0
        && (u.Host is "fcm.googleapis.com" or "web.push.apple.com" or "updates.push.services.mozilla.com" || u.Host.EndsWith(".push.apple.com", StringComparison.Ordinal) || u.Host.EndsWith(".notify.windows.com", StringComparison.Ordinal));

    private string? PhoneId() => phones.Current is { } p ? Convert.ToHexStringLower(p.CredentialId) : null;

    private PushRecord Read()
    {
        try { if (AtomicFile.ReadOrNull(paths.Push) is { } b && JsonSerializer.Deserialize(b, GatewayJson.Default.PushRecord) is { } r) return r; }
        catch (JsonException) { /* A new key is made, and the phone has to turn alerts on again. */ }
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var fresh = new PushRecord { PrivateKey = Convert.ToBase64String(key.ExportPkcs8PrivateKey()) };
        Write(fresh);
        return fresh;
    }
    private void Write(PushRecord r) => AtomicFile.Write(paths.Push, JsonSerializer.SerializeToUtf8Bytes(r, GatewayJson.Default.PushRecord));

    private static byte[] Point(ECParameters p) => [4, .. p.Q.X!, .. p.Q.Y!];

    public AlertView View()
    {
        lock (_gate)
        {
            var r = Read();
            using var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(Convert.FromBase64String(r.PrivateKey), out _);
            return new AlertView(Base64Url.EncodeToString(Point(key.ExportParameters(false))), r.Endpoint is not null && r.Phone == PhoneId());
        }
    }

    public void TurnOn(PushAddress a)
    {
        if (!Known(a.Endpoint)) throw new RefusedException("This browser's alert service is not known here.");
        try { if (Base64Url.DecodeFromChars(a.P256dh).Length != 65 || Base64Url.DecodeFromChars(a.Auth).Length != 16) throw new FormatException(); }
        catch (FormatException) { throw new RefusedException("The browser gave an address that cannot be used."); }
        lock (_gate) { var r = Read(); Write(r with { Endpoint = a.Endpoint, P256dh = a.P256dh, Auth = a.Auth, Phone = PhoneId() }); }
    }

    public void TurnOff() { lock (_gate) { var r = Read(); Write(r with { Endpoint = null, P256dh = null, Auth = null, Phone = null }); } }

    /// <summary>Returns null when the push service took it, else the reason. It never disturbs the work that it tells about.</summary>
    /// <param name="tag">Names one of several alerts that shall stand side by side. Without it, a new one takes the place of the last.</param>
    /// <param name="life">How long the push service keeps it for a phone that is off.</param>
    public async Task<string?> SendAsync(string text, CancellationToken stop, string? tag = null, TimeSpan? life = null)
    {
        PushRecord r;
        lock (_gate) r = Read();
        if (r is not { Endpoint: { } endpoint, P256dh: { } p256dh, Auth: { } auth }) return Off;
        // An address left behind by a phone that was removed is not used any more.
        if (r.Phone != PhoneId() || !Known(endpoint)) { TurnOff(); return Off; }
        try
        {
            using var m = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(Seal(Encoding.UTF8.GetBytes(tag is null ? text : new System.Text.Json.Nodes.JsonObject { ["text"] = text, ["tag"] = tag }.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })), Base64Url.DecodeFromChars(p256dh), Base64Url.DecodeFromChars(auth), null, null)) };
            m.Content.Headers.Add("Content-Encoding", "aes128gcm");
            m.Content.Headers.ContentType = new("application/octet-stream");
            m.Headers.TryAddWithoutValidation("Authorization", Sign(r.PrivateKey, new Uri(endpoint).GetLeftPart(UriPartial.Authority)));
            m.Headers.TryAddWithoutValidation("TTL", ((int)(life ?? TimeSpan.FromMinutes(10)).TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture));
            m.Headers.TryAddWithoutValidation("Urgency", "high");
            m.Headers.TryAddWithoutValidation("Topic", tag ?? "pcremote");
            using var reply = await _http.SendAsync(m, stop);
            if (reply.IsSuccessStatusCode) return null;
            if (reply.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) { TurnOff(); return "The phone does not take alerts any more. Turn them on again in the app."; }
            logger.LogWarning("The push service answered {Status}.", (int)reply.StatusCode);
            return $"The alert service answered with {(int)reply.StatusCode}.";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !stop.IsCancellationRequested) { return "The alert service cannot be reached. Is the PC online?"; }
    }

    /// <summary>VAPID (RFC 8292): a short signed note that says who sends, and to which service.</summary>
    private string Sign(string privateKey, string audience)
    {
        using var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(Convert.FromBase64String(privateKey), out _);
        var note = Base64Url.EncodeToString("""{"typ":"JWT","alg":"ES256"}"""u8) + "." + Base64Url.EncodeToString(Encoding.UTF8.GetBytes($$"""{"aud":"{{audience}}","exp":{{(time.GetUtcNow() + TimeSpan.FromHours(6)).ToUnixTimeSeconds()}},"sub":"{{config.Origin}}"}"""));
        return $"vapid t={note}.{Base64Url.EncodeToString(key.SignData(Encoding.ASCII.GetBytes(note), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))}, k={Base64Url.EncodeToString(Point(key.ExportParameters(false)))}";
    }

    /// <summary>RFC 8291 and RFC 8188: only the phone can open it, not the push service. The last two are given only by the test with the published example.</summary>
    internal static byte[] Seal(byte[] text, byte[] phoneKey, byte[] phoneSecret, ECDiffieHellman? ours, byte[]? salt)
    {
        using var made = ours is null ? ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256) : null;
        var mine = ours ?? made!;
        salt ??= RandomNumberGenerator.GetBytes(16);
        using var phone = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = phoneKey[1..33], Y = phoneKey[33..65] } });
        var me = Point(mine.ExportParameters(false));
        var shared = mine.DeriveRawSecretAgreement(phone.PublicKey);
        var first = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, phoneSecret, [.. "WebPush: info\0"u8, .. phoneKey, .. me]);
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, first, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, first, 12, salt, "Content-Encoding: nonce\0"u8.ToArray());
        byte[] plain = [.. text, 2];
        var (secret, tag) = (new byte[plain.Length], new byte[16]);
        using (var gcm = new AesGcm(key, 16)) gcm.Encrypt(nonce, plain, secret, tag);
        var head = new byte[21];
        salt.CopyTo(head, 0);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(16), 4096);
        head[20] = 65;
        return [.. head, .. me, .. secret, .. tag];
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>Decides when an alert is worth it: something waits or is ready, and the owner is not looking at it.</summary>
public sealed class AlertWatch(Turns turns, Alerts alerts, Notices notices, TimeProvider time) : IHostedService, IDisposable
{
    private long _began, _waiting;
    private ITimer? _daily;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        turns.Happened += On;
        // Once a day, in case he does not open the page for weeks.
        _daily = time.CreateTimer(_ => { if (notices.Read().Count > 0) _ = alerts.SendAsync(Alerts.Notice, CancellationToken.None); }, null, TimeSpan.FromMinutes(20), TimeSpan.FromHours(24));
        return Task.CompletedTask;
    }
    public Task StopAsync(CancellationToken cancellationToken) { turns.Happened -= On; return Task.CompletedTask; }
    public void Dispose() => _daily?.Dispose();

    private void On(string kind)
    {
        switch (kind)
        {
            case "begin": _began = time.GetTimestamp(); break;
            case "ask": _ = AskAsync(Interlocked.Increment(ref _waiting)); break;
            case "answered": Interlocked.Increment(ref _waiting); break;
            case "done" or "failed" when time.GetElapsedTime(_began) > TimeSpan.FromSeconds(15): _ = ReadyAsync(); break;
            default: break;
        }
    }

    private async Task AskAsync(long mine)
    {
        // Three seconds for a phone that only switches from one page to the other. If somebody looks but does not answer, he is told half a minute later.
        await Task.Delay(TimeSpan.FromSeconds(3), time);
        if (turns.Listeners > 0) await Task.Delay(TimeSpan.FromSeconds(30), time);
        if (Interlocked.Read(ref _waiting) == mine) await alerts.SendAsync(Alerts.Waits, CancellationToken.None);
    }

    private async Task ReadyAsync()
    {
        if (turns.Listeners > 0) return;
        await Task.Delay(TimeSpan.FromSeconds(3), time);
        if (turns.Listeners == 0 && turns.RunningIn is null) await alerts.SendAsync(Alerts.Ready, CancellationToken.None);
    }
}

using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;

namespace PcRemote.Gateway.Tests;

public sealed class AlertTests
{
    private static byte[] B(string s) => Base64Url.DecodeFromChars(s);

    /// <summary>What a phone does: opens the sealed message with its own keys, written here apart from the code that seals.</summary>
    private static string Open(byte[] body, ECDiffieHellman phone, byte[] secret)
    {
        var (salt, theirs) = (body[..16], body[21..86]);
        Assert.Equal(65, body[20]);
        using var sender = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = theirs[1..33], Y = theirs[33..65] } });
        var q = phone.ExportParameters(false).Q;
        static byte[] Mac(byte[] key, params byte[][] parts) => HMACSHA256.HashData(key, parts.SelectMany(p => p).ToArray());
        var ikm = Mac(Mac(secret, phone.DeriveRawSecretAgreement(sender.PublicKey)), Encoding.ASCII.GetBytes("WebPush: info\0"), [4, .. q.X!, .. q.Y!], theirs, [1]);
        var prk = Mac(salt, ikm);
        var (key, nonce) = (Mac(prk, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"), [1])[..16], Mac(prk, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"), [1])[..12]);
        var plain = new byte[body.Length - 86 - 16];
        using var gcm = new AesGcm(key, 16);
        gcm.Decrypt(nonce, body.AsSpan(86, plain.Length), body.AsSpan(body.Length - 16), plain);
        Assert.Equal(2, plain[^1]);
        return Encoding.UTF8.GetString(plain[..^1]);
    }

    [Fact]
    public void The_published_example_of_the_standard_comes_out_letter_by_letter()
    {
        // RFC 8291, appendix A.
        var pub = B("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        using var ours = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = B("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"), Q = new ECPoint { X = pub[1..33], Y = pub[33..] } });
        var sealed_ = Alerts.Seal(Encoding.UTF8.GetBytes("When I grow up, I want to be a watermelon"), B("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4"), B("BTBZMqHH6r4Tts7J_aSIgg"), ours, B("DGv6ra1nlYgDCS1FRnbzlw"));
        Assert.Equal("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN", Base64Url.EncodeToString(sealed_));
    }

    private sealed class Wire : HttpMessageHandler
    {
        public readonly List<(HttpRequestMessage Ask, byte[] Body)> Sent = [];
        public HttpStatusCode Answer = HttpStatusCode.Created;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) { Sent.Add((request, await request.Content!.ReadAsByteArrayAsync(cancellationToken))); return new HttpResponseMessage(Answer); }
    }

    [Fact]
    public async Task The_phone_can_open_it_the_service_can_check_it_and_nobody_else_learns_anything()
    {
        await using var rig = await Rig.StartAsync();
        var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        var wire = new Wire();
        using var alerts = new Alerts(rig.Paths, rig.Get<PhoneStore>(), new GatewayConfig { Host = Rig.Host, OwnerLogin = Rig.Owner, Port = 1 }, rig.Time, NullLogger<Alerts>.Instance, wire);
        Assert.Equal("Alerts are off.", await alerts.SendAsync(Alerts.Waits, default));
        using var keys = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var q = keys.ExportParameters(false).Q;
        var secret = RandomNumberGenerator.GetBytes(16);
        var address = new PushAddress("https://web.push.apple.com/QOabc", Base64Url.EncodeToString([4, .. q.X!, .. q.Y!]), Base64Url.EncodeToString(secret));
        alerts.TurnOn(address);
        Assert.True(alerts.View().On);
        Assert.Null(await alerts.SendAsync(Alerts.Waits, default));
        var (ask, body) = Assert.Single(wire.Sent);
        Assert.Equal(Alerts.Waits, Open(body, keys, secret));
        // The signature, checked with the key that the browser was given.
        var note = ask.Headers.GetValues("Authorization").Single();
        var (token, key) = (note.Split("t=")[1].Split(',')[0], note.Split("k=")[1]);
        Assert.Equal(alerts.View().Key, key);
        var p = token.Split('.');
        using var check = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = B(key)[1..33], Y = B(key)[33..] } });
        Assert.True(check.VerifyData(Encoding.ASCII.GetBytes($"{p[0]}.{p[1]}"), B(p[2]), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var claims = JsonNode.Parse(B(p[1]))!;
        Assert.Equal(("https://web.push.apple.com", Rig.Origin), (claims["aud"]!.GetValue<string>(), claims["sub"]!.GetValue<string>()));
        Assert.InRange(claims["exp"]!.GetValue<long>() - rig.Time.GetUtcNow().ToUnixTimeSeconds(), 60, 24 * 3600);
        Assert.DoesNotContain(Rig.Owner, note + claims, StringComparison.Ordinal);

        // A phone that was removed is not told anything any more, and an address that is gone is forgotten.
        wire.Answer = HttpStatusCode.Gone;
        Assert.Contains("Turn them on again", await alerts.SendAsync(Alerts.Waits, default), StringComparison.Ordinal);
        Assert.False(alerts.View().On);
        wire.Answer = HttpStatusCode.Created;
        alerts.TurnOn(address);
        rig.Get<PhoneStore>().Forget();
        Assert.Equal("Alerts are off.", await alerts.SendAsync(Alerts.Waits, default));
        Assert.Equal(2, wire.Sent.Count);
        Assert.NotNull(cookie);
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc", true)] [InlineData("https://updates.push.services.mozilla.com/wpush/v2/x", true)] [InlineData("https://db5p.notify.windows.com/w/?token=x", true)]
    [InlineData("http://fcm.googleapis.com/x", false)] [InlineData("https://127.0.0.1/x", false)] [InlineData("https://fcm.googleapis.com.evil.example/x", false)] [InlineData("https://evil.example/fcm.googleapis.com", false)]
    [InlineData("https://fcm.googleapis.com:8443/x", false)] [InlineData("https://a@fcm.googleapis.com/x", false)] [InlineData("https://evilnotify.windows.com/x", false)] [InlineData("file:///c:/x", false)] [InlineData("", false)] [InlineData(null, false)]
    public void Only_the_push_services_themselves_are_ever_called(string? endpoint, bool known) => Assert.Equal(known, Alerts.Known(endpoint));
}

using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using PcRemote.Core;

namespace PcRemote.Gateway.Tests;

public sealed class PasskeyTests
{
    [Fact]
    public async Task The_right_phone_gets_in_and_sees_the_status()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        await rig.AddPhone(phone);
        var (status, cookie) = await rig.SignIn(phone);
        Assert.Equal(HttpStatusCode.OK, status);
        var page = await rig.Send("GET", "/api/status", cookie: cookie);
        Assert.Equal(61, page.Body!["gpu"]!["tempC"]!.GetValue<double>());
        Assert.Equal("in", (await rig.Send("GET", "/api/state", cookie: cookie)).Body!["step"]!.GetValue<string>());
    }

    public static TheoryData<string> Cheats => new()
    {
        "wrong website", "wrong network name", "own challenge", "wrong type", "no face or finger", "no touch", "broken signature", "another key", "another id", "another owner", "inside another page",
    };

    private static SoftPhone.Cheat Of(string name, ECDsa other) => name switch
    {
        "wrong website" => new() { Origin = "https://evil.example.com" },
        "wrong network name" => new() { RpId = "evil.example.com" },
        "own challenge" => new() { Challenge = new byte[32] },
        "wrong type" => new() { Type = "payment.get" },
        "no face or finger" => new() { NoFace = true },
        "no touch" => new() { NoTouch = true },
        "broken signature" => new() { BrokenSignature = true },
        "another key" => new() { OtherKey = other },
        "another id" => new() { OtherId = new byte[32] },
        "another owner" => new() { OtherHandle = new byte[32] },
        "inside another page" => new() { CrossOrigin = true },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory, MemberData(nameof(Cheats))]
    public async Task A_cheating_sign_in_is_refused(string cheat)
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await rig.AddPhone(phone);
        var (status, cookie) = await rig.SignIn(phone, Of(cheat, other));
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Null(cookie);
        Assert.Contains(ChainedLog.Look(rig.Paths.Log, 5, null).Entries, e => e.Detail.StartsWith("refused", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.OK, (await rig.SignIn(phone)).Status);
    }

    [Theory]
    [InlineData("wrong website")]
    [InlineData("wrong network name")]
    [InlineData("own challenge")]
    [InlineData("wrong type")]
    [InlineData("no face or finger")]
    [InlineData("no touch")]
    [InlineData("inside another page")]
    public async Task A_cheating_setup_adds_no_phone(string cheat)
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var begin = await rig.Send("POST", "/api/setup/begin", $$"""{"code":"{{rig.NewCode()}}"}""");
        var finish = await rig.Send("POST", "/api/setup/finish", phone.Make(begin.Body!, Rig.Origin, Of(cheat, phone.Key)));
        Assert.Equal(HttpStatusCode.BadRequest, finish.Status);
        Assert.Null(rig.Get<PhoneStore>().Current);
    }

    [Fact]
    public async Task A_recorded_sign_in_cannot_be_played_again()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        await rig.AddPhone(phone);
        var begin = await rig.Send("POST", "/api/sign-in/begin");
        var proof = phone.Sign(begin.Body!, Rig.Origin);
        Assert.Equal(HttpStatusCode.OK, (await rig.Send("POST", "/api/sign-in/finish", proof)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.Send("POST", "/api/sign-in/finish", proof)).Status);
        await rig.Send("POST", "/api/sign-in/begin");
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.Send("POST", "/api/sign-in/finish", proof)).Status);
    }

    [Fact]
    public async Task A_late_answer_is_refused()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        await rig.AddPhone(phone);
        var begin = await rig.Send("POST", "/api/sign-in/begin");
        rig.Time.Advance(Passkeys.Life);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.Send("POST", "/api/sign-in/finish", phone.Sign(begin.Body!, Rig.Origin))).Status);
    }

    [Fact]
    public async Task A_copied_passkey_is_noticed_by_its_counter()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone { Count = 5 };
        await rig.AddPhone(phone);
        Assert.Equal(HttpStatusCode.OK, (await rig.SignIn(phone, new() { Count = 6 })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.SignIn(phone, new() { Count = 6 })).Status);
        Assert.Equal(HttpStatusCode.OK, (await rig.SignIn(phone, new() { Count = 7 })).Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("""{"id":"AA","rawId":"AA","type":"public-key","response":null}""")]
    [InlineData("""{"id":"AA","rawId":"***","type":"public-key","response":{}}""")]
    [InlineData("""{"id":"AA","rawId":"AA","type":"public-key","response":{"authenticatorData":"AA","clientDataJSON":"AA","signature":"AA","userHandle":"AA"}}""")]
    [InlineData("""{"id":"AA","rawId":"AA","type":"public-key","response":{"attestationObject":"AA","clientDataJSON":"e30"}}""")]
    public async Task Rubbish_is_refused_calmly(string body)
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        await rig.Send("GET", "/");
        var begin = await rig.Send("POST", "/api/setup/begin", $$"""{"code":"{{rig.NewCode()}}"}""");
        Assert.Equal(HttpStatusCode.OK, begin.Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Send("POST", "/api/setup/finish", body)).Status);
        await rig.AddPhone(phone);
        await rig.Send("POST", "/api/sign-in/begin");
        Assert.InRange((int)(await rig.Send("POST", "/api/sign-in/finish", body)).Status, 400, 403);
    }

    [Fact]
    public async Task An_oversized_body_is_refused()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        await rig.AddPhone(phone);
        var r = await rig.Send("POST", "/api/sign-in/finish", "{\"a\":\"" + new string('x', 70_000) + "\"}");
        Assert.InRange((int)r.Status, 400, 413);
    }

    [Fact]
    public async Task Both_addresses_of_the_phone_are_known_and_no_others()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var note = new TailnetNote(rig.Time.GetUtcNow(), [
            new("n1", "iPhone", "iOS", [Rig.PhoneV4, Rig.PhoneV6]),
            new("n2", "tablet", "iOS", ["100.64.0.2", "fd7a:115c:a1e0::2"])]);
        File.WriteAllBytes(rig.Paths.TailnetInbox, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(note, CoreJson.Default.TailnetNote));
        await rig.AddPhone(phone);
        Assert.Equal(HttpStatusCode.OK, (await rig.SignIn(phone, from: Rig.PhoneV6)).Status);
        Assert.Equal(HttpStatusCode.OK, (await rig.SignIn(phone, from: Rig.PhoneV4)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.SignIn(phone, from: "100.64.0.2")).Status);
        Assert.Equal("iPhone", rig.Get<PhoneStore>().Current!.DeviceName);
    }

    [Fact]
    public async Task A_second_phone_cannot_be_added_over_the_first()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        using var second = new SoftPhone();
        await rig.AddPhone(phone);
        Assert.Equal(HttpStatusCode.Conflict, (await rig.Send("POST", "/api/setup/begin", $$"""{"code":"{{rig.NewCode()}}"}""")).Status);
        Assert.Equal(1, AtThePc.NewCode(rig.Paths));
        Assert.False(rig.Get<PhoneStore>().TryAdd(rig.Get<PhoneStore>().Current! with { CredentialId = second.Id }));
    }

    [Fact]
    public async Task A_removed_phone_is_out_at_once_even_while_signed_in()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        Assert.Equal(HttpStatusCode.OK, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
        Assert.Equal(0, AtThePc.ForgetPhone(rig.Paths));
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
        // Even while a new phone is being added, the old session must not come back to life.
        rig.NewCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
        using var next = new SoftPhone();
        await rig.AddPhone(next);
        Assert.Equal(HttpStatusCode.OK, (await rig.SignIn(next)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.SignIn(phone)).Status);
    }

    [Fact]
    public async Task Removing_the_phone_wins_over_a_sign_in_that_is_half_way()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone { Count = 1 };
        await rig.AddPhone(phone);
        var record = rig.Get<PhoneStore>().Current!;
        AtThePc.ForgetPhone(rig.Paths);
        Assert.False(rig.Get<PhoneStore>().Accept(record.CredentialId, 9));
        Assert.Null(rig.Get<PhoneStore>().Current);
    }

    [Fact]
    public async Task Cancelling_at_the_PC_wins_over_a_setup_that_is_half_way()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var begin = await rig.Send("POST", "/api/setup/begin", $$"""{"code":"{{rig.NewCode()}}"}""");
        AtThePc.ForgetPhone(rig.Paths);
        var finish = await rig.Send("POST", "/api/setup/finish", phone.Make(begin.Body!, Rig.Origin));
        Assert.Equal(HttpStatusCode.Conflict, finish.Status);
        Assert.Null(finish.Cookie);
        Assert.Null(rig.Get<PhoneStore>().Current);
    }
}

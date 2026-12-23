using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using PcRemote.Core;

namespace PcRemote.Gateway.Tests;

/// <summary>A new phone takes over, and one app speaks to several PCs. Mostly what must not work.</summary>
public sealed class MovingTests : IAsyncLifetime
{
    private const string NewV4 = "100.101.102.109", Home = "home.tail1234.ts.net", HomeOrigin = "https://" + Home;
    private Rig _rig = null!;
    private readonly SoftPhone _old = new(), _new = new();
    private string _cookie = null!;

    public async ValueTask InitializeAsync() { _rig = await Rig.StartAsync(); _cookie = await _rig.AddPhone(_old); }
    public async ValueTask DisposeAsync() { _old.Dispose(); _new.Dispose(); await _rig.DisposeAsync(); }

    private string Record => File.ReadAllText(_rig.Paths.Phone);
    private async Task<string> Begin() => (await _rig.Send("POST", "/api/move/begin", cookie: _cookie)).Body!["secret"]!.GetValue<string>();
    private Task<(HttpStatusCode Status, JsonNode? Body, string? Cookie, HttpResponseMessage Raw)> Claim(string secret, string from = NewV4) => _rig.Send("POST", "/api/move/claim", $$"""{"secret":"{{secret}}"}""", from: from);
    private async Task<string> Offer(string secret, SoftPhone? phone = null, string from = NewV4)
    {
        var claim = await Claim(secret, from);
        Assert.Equal(HttpStatusCode.OK, claim.Status);
        var made = await _rig.Send("POST", "/api/move/finish", (phone ?? _new).Make(claim.Body!, Rig.Origin), from: from);
        Assert.Equal(HttpStatusCode.OK, made.Status);
        Assert.Null(made.Cookie);
        return made.Body!["code"]!.GetValue<string>();
    }
    private async Task<JsonNode> Plan() { var p = await _rig.Send("POST", "/api/move/plan", cookie: _cookie); Assert.Equal(HttpStatusCode.OK, p.Status); return p.Body!; }
    private Task<(HttpStatusCode Status, JsonNode? Body, string? Cookie, HttpResponseMessage Raw)> Confirm(JsonNode plan, SoftPhone.Cheat? cheat = null) =>
        _rig.Send("POST", "/api/move/confirm", new JsonObject { ["plan"] = plan["plan"]!.GetValue<string>(), ["proof"] = JsonNode.Parse(_old.Sign(plan["sign"]!, Rig.Origin, cheat)) }.ToJsonString(), _cookie);

    [Fact]
    public async Task Only_after_the_old_phones_signature_the_new_one_is_in_and_the_old_one_out()
    {
        var before = Record;
        var code = await Offer(await Begin());
        Assert.Equal(before, Record);
        Assert.Equal(code, (await _rig.Send("GET", "/api/move", cookie: _cookie)).Body!["code"]!.GetValue<string>());
        Assert.Equal("waiting", (await _rig.Send("GET", "/api/move/wait", from: NewV4)).Body!["state"]!.GetValue<string>());
        var plan = await Plan();
        // The words that are signed hold the number and the key, so the signature is good for this phone alone.
        Assert.Contains(plan["lines"]!.AsArray(), l => l!.GetValue<string>().Contains(code, StringComparison.Ordinal));
        Assert.Equal(SoftPhone.To64(AdminService.ChallengeOf(plan["plan"]!.GetValue<string>(), [.. plan["lines"]!.AsArray().Select(l => l!.GetValue<string>())])), plan["sign"]!["challenge"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NoContent, (await Confirm(plan)).Status);
        Assert.NotEqual(before, Record);
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("GET", "/api/state", cookie: _cookie)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.SignIn(_old)).Status);
        // The old session is worth nothing on the new phone either.
        Assert.Equal(HttpStatusCode.Unauthorized, (await _rig.Send("GET", "/api/status", cookie: _cookie, from: NewV4)).Status);
        var (status, cookie) = await _rig.SignIn(_new, from: NewV4);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(HttpStatusCode.OK, (await _rig.Send("GET", "/api/status", cookie: cookie, from: NewV4)).Status);
        // The way is shut again.
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("GET", "/api/state", from: "100.101.102.111")).Status);
    }

    [Theory]
    [InlineData("no face")] [InlineData("other key")] [InlineData("broken")] [InlineData("other origin")] [InlineData("other place")] [InlineData("other words")] [InlineData("kind")] [InlineData("the new phone signs itself")]
    public async Task A_forged_yes_changes_nothing_and_uses_up_the_plan(string how)
    {
        var before = Record;
        await Offer(await Begin());
        var plan = await Plan();
        SoftPhone.Cheat cheat = how switch
        {
            "no face" => new() { NoFace = true }, "other key" => new() { OtherKey = _new.Key }, "broken" => new() { BrokenSignature = true }, "other origin" => new() { Origin = HomeOrigin },
            "other place" => new() { RpId = Home }, "other words" => new() { Challenge = new byte[32] }, "kind" => new() { Type = "webauthn.create" }, _ => new() { OtherKey = _new.Key, OtherId = _new.Id, OtherHandle = _new.Handle },
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await Confirm(plan, cheat)).Status);
        Assert.Equal(before, Record);
        Assert.Equal(HttpStatusCode.Conflict, (await Confirm(plan)).Status);
        Assert.Equal(before, Record);
        Assert.Equal(HttpStatusCode.NoContent, (await Confirm(await Plan())).Status);
    }

    [Fact]
    public async Task Another_phone_that_slips_in_after_the_words_were_shown_is_not_what_was_signed()
    {
        var secret = await Begin();
        await Offer(secret);
        var plan = await Plan();
        using var third = new SoftPhone();
        await Offer(secret, third, "100.101.102.111");
        Assert.Equal(HttpStatusCode.Conflict, (await Confirm(plan)).Status);
        Assert.Contains(Convert.ToBase64String(_old.Id), Record, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_code_works_five_times_wrong_at_most_ten_minutes_and_only_when_asked_for()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await Claim("anything")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _rig.Send("POST", "/api/move/begin")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _rig.Send("POST", "/api/move/plan")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _rig.Send("POST", "/api/move/confirm")).Status);
        var secret = await Begin();
        foreach (var wrong in new[] { "", "A", new string('A', 22), new string('%', 22), secret + "A" }) Assert.NotEqual(HttpStatusCode.OK, (await Claim(wrong)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Claim(secret)).Status);
        secret = await Begin();
        _rig.Time.Advance(TimeSpan.FromMinutes(10.1));
        Assert.Equal(HttpStatusCode.NotFound, (await Claim(secret)).Status);
        // A new code makes the old one worthless.
        _cookie = (await _rig.SignIn(_old)).Cookie!;
        var first = await Begin(); var second = await Begin();
        Assert.Equal(HttpStatusCode.Forbidden, (await Claim(first)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Claim(second)).Status);
    }

    [Fact]
    public async Task While_the_way_is_open_a_guest_gets_the_empty_page_and_nothing_of_the_PC()
    {
        await Begin();
        Assert.Equal("new-phone", (await _rig.Send("GET", "/api/state", from: NewV4)).Body!["step"]!.GetValue<string>());
        foreach (var path in new[] { "/api/status", "/api/log?known=0", "/api/chats", "/api/pcs", "/api/move", "/api/live", "/api/live/line", "/api/alerts", "/api/brain", "/api/think", "/api/recipes", "/api/ask-first", "/api/turn/follow?after=0", "/api/take/" + new string('a', 64) + "/x", "/api/pictures/x", "/api/move/wait/x", "/api//status", "/API/STATUS", "/api/state/../status" })
            Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("GET", path, cookie: _cookie, from: NewV4)).Status);
        foreach (var path in new[] { "/api/move/begin", "/api/move/plan", "/api/move/confirm", "/api/move/stop", "/api/sign-in/begin", "/api/sign-in/finish", "/api/setup/begin", "/api/setup/finish", "/api/chats", "/api/close", "/api/pcs", "/api/sign-out", "/api/files/list", "/api/live/plan", "/", "/index.html" })
            Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("POST", path, cookie: _cookie, from: NewV4)).Status);
        // Another person in the private network gets nothing at all, nor does the public internet.
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("GET", "/api/state", from: NewV4, change: m => { m.Headers.Remove("Tailscale-User-Login"); m.Headers.Add("Tailscale-User-Login", "other@example.com"); })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("GET", "/api/state", from: NewV4, change: m => m.Headers.Add("Tailscale-Funnel-Request", "?1"))).Status);
        await _rig.Send("POST", "/api/move/stop", cookie: _cookie);
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("GET", "/api/state", from: NewV4)).Status);
    }

    [Fact]
    public async Task When_the_program_starts_anew_or_the_phone_is_removed_in_the_middle_nothing_was_changed()
    {
        var before = Record;
        await Offer(await Begin());
        await _rig.DownAsync(); await _rig.UpAsync();
        Assert.Equal(before, Record);
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("GET", "/api/state", from: NewV4)).Status);
        _cookie = (await _rig.SignIn(_old)).Cookie!;
        await Offer(await Begin());
        var plan = await Plan();
        AtThePc.ForgetPhone(_rig.Paths);
        Assert.Equal(HttpStatusCode.NotFound, (await Confirm(plan)).Status);
        Assert.False(File.Exists(_rig.Paths.Phone));
        // And without a phone nobody waits in the open door.
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("GET", "/api/state", from: NewV4)).Status);
    }

    [Fact]
    public async Task The_administrator_helper_checks_the_yes_itself()
    {
        await File.WriteAllTextAsync(_rig.Paths.Config, $$"""{"host":"{{Rig.Host}}","ownerLogin":"{{Rig.Owner}}","port":47817}""");
        AtThePc.AllowAdmin(_rig.Paths);
        var pin = File.ReadAllText(_rig.Paths.AdminPin); var before = Record;
        // The helper is not there: nothing is moved, or administrator commands would still wait for the old phone.
        await Offer(await Begin());
        Assert.Equal(HttpStatusCode.Conflict, (await _rig.Send("POST", "/api/move/plan", cookie: _cookie)).Status);
        using var admin = new AdminService(_rig.Paths, _rig.Time, NullLogger<AdminService>.Instance, new Nothing());
        await admin.StartAsync(default);
        try
        {
            Task<JsonNode?> Ask(string verb, JsonObject body) => Pipe.AskAsync(_rig.Paths.Pipe("admin"), verb, body, TimeSpan.FromSeconds(10), "absent", default);
            // A hacked gateway asks directly, with a key of its own.
            using var thief = new SoftPhone();
            var record = JsonNode.Parse(before)!.AsObject(); record["credentialId"] = Convert.ToBase64String(thief.Id);
            var plan = (await Ask("phone-plan", new JsonObject { ["phone"] = record.DeepClone() }))!;
            foreach (var proof in new[] { thief.Sign(plan["sign"]!, Rig.Origin), null })
                await Assert.ThrowsAsync<PipeException>(() => Ask("phone-move", new JsonObject { ["plan"] = plan["plan"]!.GetValue<string>(), ["proof"] = proof is null ? null : JsonNode.Parse(proof) }));
            Assert.Equal(pin, File.ReadAllText(_rig.Paths.AdminPin));
            // A signature for this cannot be used as one for a command, and the other way round.
            plan = (await Ask("phone-plan", new JsonObject { ["phone"] = record.DeepClone() }))!;
            await Assert.ThrowsAsync<PipeException>(() => Ask("carry-out", new JsonObject { ["plan"] = plan["plan"]!.GetValue<string>(), ["proof"] = JsonNode.Parse(_old.Sign(plan["sign"]!, Rig.Origin)) }));
            var live = (await Ask("plan", new JsonObject { ["tool"] = "service", ["args"] = new JsonObject { ["name"] = "Spooler", ["do"] = "restart" } }))!;
            await Assert.ThrowsAsync<PipeException>(() => Ask("phone-move", new JsonObject { ["plan"] = live["plan"]!.GetValue<string>(), ["proof"] = JsonNode.Parse(_old.Sign(live["sign"]!, Rig.Origin)) }));
            foreach (var junk in new JsonNode?[] { null, new JsonObject(), "x", new JsonArray(), new JsonObject { ["credentialId"] = "AA==" } })
                await Assert.ThrowsAsync<PipeException>(() => Ask("phone-plan", new JsonObject { ["phone"] = junk?.DeepClone() }));
            Assert.Equal(pin, File.ReadAllText(_rig.Paths.AdminPin));
            // The right way.
            Assert.Equal(HttpStatusCode.NoContent, (await Confirm(await Plan())).Status);
            Assert.Contains(Convert.ToBase64String(_new.Id), File.ReadAllText(_rig.Paths.AdminPin), StringComparison.Ordinal);
            // Commands now want the new phone's face, and the old one's is refused.
            var next = (await Ask("plan", new JsonObject { ["tool"] = "service", ["args"] = new JsonObject { ["name"] = "Spooler", ["do"] = "restart" } }))!;
            Assert.Equal(SoftPhone.To64(_new.Id), next["sign"]!["credential"]!.GetValue<string>());
        }
        finally { await admin.StopAsync(default); }
    }
    private sealed class Nothing : IAdminRunner
    {
        public Task<Ran> PowerShellAsync(string script, string[] arguments, TimeSpan limit) => Task.FromResult(new Ran(0, "", ""));
        public string? Service(string name) => "running";
    }

    // ---------------------------------------------------------------- several PCs

    private static Action<HttpRequestMessage> From(string origin, string? site = "same-site") => m => { m.Headers.Remove("Origin"); m.Headers.TryAddWithoutValidation("Origin", origin); if (site is not null) m.Headers.Add("Sec-Fetch-Site", site); };

    [Fact]
    public async Task This_PC_can_be_added_from_the_app_of_another_one_and_then_only_that_app_is_heard()
    {
        AtThePc.ForgetPhone(_rig.Paths);
        // Without an open code the other PC's app hears nothing.
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("GET", "/api/state", change: From(HomeOrigin))).Status);
        var begin = await _rig.Send("POST", "/api/setup/begin", $$"""{"code":"{{_rig.NewCode()}}"}""", change: From(HomeOrigin));
        Assert.Equal(HttpStatusCode.OK, begin.Status);
        Assert.Equal(HomeOrigin, begin.Raw.Headers.GetValues("Access-Control-Allow-Origin").Single());
        // The key belongs to the PC that the app comes from. A key for this PC's own name is not taken any more in this setup.
        Assert.Equal(Home, begin.Body!["rp"]!["id"]!.GetValue<string>());
        var finish = await _rig.Send("POST", "/api/setup/finish", _new.Make(begin.Body!, HomeOrigin), change: From(HomeOrigin));
        Assert.Equal(HttpStatusCode.OK, finish.Status);
        var cookie = finish.Cookie!;
        Assert.Equal(HttpStatusCode.OK, (await _rig.Send("GET", "/api/status", cookie: cookie, change: From(HomeOrigin))).Status);
        Assert.Equal(HttpStatusCode.OK, (await _rig.Send("POST", "/api/chats", cookie: cookie, change: From(HomeOrigin))).Status);
        foreach (var other in new[] { "https://third.tail1234.ts.net", "https://evil.example.com", "https://home.tail1234.ts.net.evil.com", "http://home.tail1234.ts.net", "https://home.tail1234.ts.net:8443", "https://HOME.tail1234.ts.net", "https://x.home.tail1234.ts.net", "https://user@home.tail1234.ts.net", "https://home.tail1234.ts.net/", "null", "https://.tail1234.ts.net", "https://tail1234.ts.net" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("POST", "/api/chats", cookie: cookie, change: From(other))).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("OPTIONS", "/api/chats", change: From(other))).Status);
            Assert.False((await _rig.Send("GET", "/api/state", cookie: cookie, change: From(other, null))).Raw.Headers.Contains("Access-Control-Allow-Origin"));
        }
        // Signing in again: with the right place, and not with this PC's own.
        await _rig.Send("POST", "/api/sign-out", cookie: cookie, change: From(HomeOrigin));
        var ask = await _rig.Send("POST", "/api/sign-in/begin", change: From(HomeOrigin));
        Assert.Equal(Home, ask.Body!["rpId"]!.GetValue<string>());
        Assert.NotEqual(HttpStatusCode.OK, (await _rig.Send("POST", "/api/sign-in/finish", _new.Sign(ask.Body!, Rig.Origin), change: From(HomeOrigin))).Status);
        ask = await _rig.Send("POST", "/api/sign-in/begin", change: From(HomeOrigin));
        Assert.NotEqual(HttpStatusCode.OK, (await _rig.Send("POST", "/api/sign-in/finish", _new.Sign(ask.Body!, HomeOrigin, new() { RpId = Rig.Host }), change: From(HomeOrigin))).Status);
        ask = await _rig.Send("POST", "/api/sign-in/begin", change: From(HomeOrigin));
        Assert.Equal(HttpStatusCode.OK, (await _rig.Send("POST", "/api/sign-in/finish", _new.Sign(ask.Body!, HomeOrigin), change: From(HomeOrigin))).Status);
        // The question before the question names only what the app needs.
        var pre = await _rig.Send("OPTIONS", "/api/files/put/x/0", change: From(HomeOrigin));
        Assert.Equal(HttpStatusCode.NoContent, pre.Status);
        Assert.Equal(["GET, POST"], pre.Raw.Headers.GetValues("Access-Control-Allow-Methods"));
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("OPTIONS", "/index.html", change: From(HomeOrigin))).Status);
        // Another device gets nothing, whatever page it names.
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("OPTIONS", "/api/chats", from: NewV4, change: From(HomeOrigin))).Status);
    }

    [Fact]
    public async Task A_PC_with_its_own_app_does_not_listen_to_the_app_of_another_PC()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("POST", "/api/chats", cookie: _cookie, change: From(HomeOrigin))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("GET", "/api/status", cookie: _cookie, change: From(HomeOrigin))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("OPTIONS", "/api/chats", change: From(HomeOrigin))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await _rig.Send("GET", "/api/live/line", cookie: _cookie, change: m => { From(HomeOrigin)(m); m.Headers.Add("Upgrade", "websocket"); m.Headers.Connection.Add("Upgrade"); })).Status);
    }

    [Fact]
    public async Task The_list_takes_only_PCs_of_the_same_private_network()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _rig.Send("GET", "/api/pcs")).Status);
        async Task<HttpStatusCode> Put(string list) => (await _rig.Send("POST", "/api/pcs", $$"""{"list":{{list}}}""", _cookie)).Status;
        Assert.Equal(HttpStatusCode.NoContent, await Put("""[{"host":"laptop.tail1234.ts.net","name":"My laptop"},{"host":"shop-pc.tail1234.ts.net","name":""}]"""));
        foreach (var bad in new[] { """[{"host":"evil.com","name":"x"}]""", """[{"host":"laptop.tail9999.ts.net"}]""", """[{"host":"pc.tail1234.ts.net"}]""", """[{"host":"a/b.tail1234.ts.net"}]""", """[{"host":"laptop.tail1234.ts.net:99"}]""", """[{"host":5}]""", """["laptop.tail1234.ts.net"]""", "5", "null", "{}", "[" + string.Join(',', Enumerable.Range(0, 11).Select(i => $$"""{"host":"pc{{i}}.tail1234.ts.net"}""")) + "]", """[{"host":"laptop.tail1234.ts.net"},{"host":"laptop.tail1234.ts.net"}]""" })
            Assert.Equal(HttpStatusCode.BadRequest, await Put(bad));
        var said = (await _rig.Send("GET", "/api/pcs", cookie: _cookie)).Body!;
        Assert.Equal(["My laptop", "shop-pc"], said["list"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()));
        Assert.Equal("tail1234.ts.net", said["network"]!.GetValue<string>());
        // A damaged file is an empty list and no fault.
        foreach (var junk in new[] { "", "{", "5", "null", "{}" })
        {
            await File.WriteAllTextAsync(_rig.Paths.Siblings, junk);
            Assert.Empty((await _rig.Send("GET", "/api/pcs", cookie: _cookie)).Body!["list"]!.AsArray());
        }
    }

    [Fact]
    public async Task Windows_PCs_of_the_private_network_are_found_and_nothing_else()
    {
        TailnetNote note = new(_rig.Time.GetUtcNow(), [
            new("1", "laptop", "windows", ["100.1.1.1"]) { Dns = "laptop.tail1234.ts.net", Online = true }, new("2", "phone", "iOS", ["100.1.1.2"]) { Dns = "phone.tail1234.ts.net", Online = true },
            new("3", "buddys-pc", "windows", ["100.1.1.3"]) { Dns = "buddys-pc.other.ts.net", Online = true }, new("4", "pc", "windows", ["100.1.1.4"]) { Dns = Rig.Host, Online = true }, new("5", "no name", "windows", ["100.1.1.5"])]);
        await File.WriteAllBytesAsync(_rig.Paths.TailnetInbox, JsonSerializer.SerializeToUtf8Bytes(note, CoreJson.Default.TailnetNote));
        var found = (await _rig.Send("GET", "/api/pcs", cookie: _cookie)).Body!["found"]!.AsArray();
        Assert.Equal("laptop.tail1234.ts.net", Assert.Single(found)!["host"]!.GetValue<string>());
        await File.WriteAllTextAsync(_rig.Paths.TailnetInbox, "{\"devices\":null}");
        Assert.Equal(HttpStatusCode.OK, (await _rig.Send("GET", "/api/pcs", cookie: _cookie)).Status);
    }
}

using System.Net;

namespace PcRemote.Gateway.Tests;

public sealed class SetupAndSessionTests
{
    [Fact]
    public async Task Five_wrong_codes_end_the_code_even_for_the_right_answer()
    {
        await using var rig = await Rig.StartAsync();
        var code = rig.NewCode();
        for (var i = 0; i < SetupCode.Tries; i++)
            Assert.Equal(HttpStatusCode.Forbidden, (await rig.Send("POST", "/api/setup/begin", """{"code":"AAAA-AAAA-AAAA"}""")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Send("POST", "/api/setup/begin", $$"""{"code":"{{code}}"}""")).Status);
    }

    [Fact]
    public async Task The_right_code_on_the_fifth_try_still_works_to_the_end()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var code = rig.NewCode();
        for (var i = 0; i < SetupCode.Tries - 1; i++) await rig.Send("POST", "/api/setup/begin", """{"code":"AAAA-AAAA-AAAA"}""");
        var begin = await rig.Send("POST", "/api/setup/begin", $$"""{"code":"{{code.ToLowerInvariant().Replace('-', ' ')}}"}""");
        Assert.Equal(HttpStatusCode.OK, begin.Status);
        Assert.Equal(HttpStatusCode.OK, (await rig.Send("POST", "/api/setup/finish", phone.Make(begin.Body!, Rig.Origin))).Status);
    }

    [Fact]
    public async Task The_code_dies_once_the_phone_is_added()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        await rig.AddPhone(phone);
        Assert.False(File.Exists(rig.Paths.SetupCode));
        AtThePc.ForgetPhone(rig.Paths);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Send("GET", "/")).Status);
    }

    [Fact]
    public async Task Another_device_cannot_finish_what_the_phone_began()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var begin = await rig.Send("POST", "/api/setup/begin", $$"""{"code":"{{rig.NewCode()}}"}""");
        var finish = await rig.Send("POST", "/api/setup/finish", phone.Make(begin.Body!, Rig.Origin), from: "100.64.0.66");
        Assert.NotEqual(HttpStatusCode.OK, finish.Status);
        Assert.Null(rig.Get<PhoneStore>().Current);
    }

    [Fact]
    public async Task The_code_is_never_kept_in_readable_form()
    {
        await using var rig = await Rig.StartAsync();
        var code = rig.NewCode();
        var all = string.Join("\n", Directory.EnumerateFiles(rig.Root, "*", SearchOption.AllDirectories).Select(f => { using var r = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); return r.ReadToEnd(); }));
        Assert.DoesNotContain(code, all, StringComparison.Ordinal);
        Assert.DoesNotContain(code.Replace("-", "", StringComparison.Ordinal), all, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_quiet_session_ends_after_15_minutes_and_a_busy_one_after_12_hours()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        rig.Time.Advance(Sessions.Idle);
        Assert.Equal(HttpStatusCode.OK, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
        rig.Time.Advance(Sessions.Idle + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);

        cookie = (await rig.SignIn(phone)).Cookie;
        for (var i = 0; i < 72; i++)
        {
            rig.Time.Advance(TimeSpan.FromMinutes(10));
            Assert.Equal(HttpStatusCode.OK, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
        }
        rig.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
    }

    [Fact]
    public async Task A_new_sign_in_ends_the_old_one_and_signing_out_ends_it_all()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var first = await rig.AddPhone(phone);
        var second = (await rig.SignIn(phone)).Cookie;
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Send("GET", "/api/status", cookie: first)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Send("POST", "/api/sign-out", cookie: second)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Send("GET", "/api/status", cookie: second)).Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("zz")]
    public async Task A_made_up_cookie_is_worth_nothing(string? cookie)
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        await rig.AddPhone(phone);
        foreach (var path in new[] { "/api/status", "/api/log" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Send("GET", path, cookie: cookie)).Status);
    }

    [Fact]
    public async Task The_cookie_has_every_protection()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var begin = await rig.Send("POST", "/api/setup/begin", $$"""{"code":"{{rig.NewCode()}}"}""");
        var finish = await rig.Send("POST", "/api/setup/finish", phone.Make(begin.Body!, Rig.Origin));
        var cookie = finish.Raw.Headers.GetValues("Set-Cookie").Single().ToLowerInvariant();
        foreach (var part in new[] { "__host-pcr=", "secure", "httponly", "samesite=strict", "path=/" }) Assert.Contains(part, cookie, StringComparison.Ordinal);
        Assert.DoesNotContain("domain", cookie, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_restart_signs_out_but_keeps_the_phone()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        await rig.DownAsync();
        await rig.UpAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
        Assert.Equal(HttpStatusCode.OK, (await rig.SignIn(phone)).Status);
    }
}

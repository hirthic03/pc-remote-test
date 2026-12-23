using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;

namespace PcRemote.Gateway.Tests;

public sealed class DoorTests
{
    private static void Set(HttpRequestMessage m, string name, params string[] values)
    {
        m.Headers.Remove(name);
        if (values.Length > 0) m.Headers.TryAddWithoutValidation(name, values);
    }

    public static TheoryData<string> Strangers => new()
    {
        "another device", "same person's other device", "another person", "no name", "public internet", "no address", "home network address", "internet address",
        "two addresses", "wrong host", "bare address", "host with port", "plain http", "asked by another site", "lookalike host",
    };

    private static void Pretend(HttpRequestMessage m, string who)
    {
        switch (who)
        {
            case "another device": Set(m, "X-Forwarded-For", "100.64.0.1"); break;
            case "same person's other device": Set(m, "X-Forwarded-For", "fd7a:115c:a1e0::77"); break;
            case "another person": Set(m, "Tailscale-User-Login", "someone@example.com"); break;
            case "no name": Set(m, "Tailscale-User-Login"); break;
            case "public internet": m.Headers.Add("Tailscale-Funnel-Request", "?1"); break;
            case "no address": Set(m, "X-Forwarded-For"); break;
            case "home network address": Set(m, "X-Forwarded-For", "192.168.1.20"); break;
            case "internet address": Set(m, "X-Forwarded-For", "8.8.8.8"); break;
            case "two addresses": Set(m, "X-Forwarded-For", $"{Rig.PhoneV4}, 8.8.8.8"); break;
            case "wrong host": m.Headers.Host = "evil.example.com"; break;
            case "bare address": m.Headers.Host = "127.0.0.1"; break;
            case "host with port": m.Headers.Host = Rig.Host + ":8080"; break;
            case "lookalike host": m.Headers.Host = Rig.Host + ".evil.com"; break;
            case "plain http": Set(m, "X-Forwarded-Proto", "http"); break;
            case "asked by another site": m.Headers.Add("Sec-Fetch-Site", "cross-site"); break;
            default: throw new ArgumentOutOfRangeException(nameof(who), who, null);
        }
    }

    [Theory, MemberData(nameof(Strangers))]
    public async Task A_stranger_gets_a_bare_404_everywhere_even_with_a_stolen_cookie(string who)
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        foreach (var path in new[] { "/", "/api/state", "/api/status", "/api/log", "/icon-180.png", "/sw.js" })
        {
            var r = await rig.Send("GET", path, cookie: cookie, change: m => Pretend(m, who));
            Assert.Equal(HttpStatusCode.NotFound, r.Status);
            Assert.Empty(await r.Raw.Content.ReadAsByteArrayAsync());
        }
        foreach (var path in new[] { "/api/sign-in/begin", "/api/close", "/api/setup/begin" })
            Assert.Equal(HttpStatusCode.NotFound, (await rig.Send("POST", path, cookie: cookie, change: m => Pretend(m, who))).Status);
        // The control: the right phone is still let in, so the test above can fail for a real reason only.
        Assert.Equal(HttpStatusCode.OK, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
    }

    [Fact]
    public async Task Without_a_phone_and_without_a_code_nobody_gets_in()
    {
        await using var rig = await Rig.StartAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Send("GET", "/")).Status);
        rig.NewCode();
        Assert.Equal(HttpStatusCode.OK, (await rig.Send("GET", "/api/state")).Status);
        rig.Time.Advance(SetupCode.Life);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Send("GET", "/api/state")).Status);
    }

    [Theory]
    [InlineData("https://evil.example.com")]
    [InlineData("null")]
    [InlineData("http://pc.tail1234.ts.net")]
    [InlineData(null)]
    public async Task Another_website_cannot_send_anything(string? origin)
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        var r = await rig.Send("POST", "/api/close", cookie: cookie, change: m => { if (origin is null) Set(m, "Origin"); else Set(m, "Origin", origin); });
        Assert.Equal(HttpStatusCode.NotFound, r.Status);
        Assert.False(rig.Get<ClosedSign>().IsUp);
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData("application/json; charset=utf-8")]
    public async Task Only_plain_json_is_taken(string type)
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        await rig.AddPhone(phone);
        var r = await rig.Send("POST", "/api/sign-in/begin", change: m => m.Content!.Headers.ContentType = MediaTypeHeaderValue.Parse(type));
        Assert.Equal(HttpStatusCode.NotFound, r.Status);
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("OPTIONS")]
    [InlineData("HEAD")]
    [InlineData("PATCH")]
    public async Task Unusual_requests_are_refused(string method)
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Send(method, "/api/status", cookie: cookie)).Status);
    }

    [Fact]
    public async Task It_listens_on_this_PC_only()
    {
        await using var rig = await Rig.StartAsync();
        var outside = Dns.GetHostAddresses(Dns.GetHostName()).Where(a => !IPAddress.IsLoopback(a)).ToList();
        Assert.NotEmpty(outside);
        foreach (var address in outside)
        {
            using var s = new TcpClient(address.AddressFamily);
            // Refused at once or never answered: both mean closed.
            await Assert.ThrowsAnyAsync<Exception>(() => s.ConnectAsync(address, rig.Port).WaitAsync(TimeSpan.FromSeconds(3)));
        }
    }

    [Theory]
    [InlineData("/../../config.json")]
    [InlineData("/..%2f..%2fprivate%2fphone.json")]
    [InlineData("/assets/../../appsettings.json")]
    [InlineData("/PcRemote.Gateway.dll")]
    [InlineData("//etc/passwd")]
    [InlineData("/C:/Windows/win.ini")]
    [InlineData("/index.html%00.png")]
    public async Task No_path_reaches_another_file(string path)
    {
        await using var rig = await Rig.StartAsync();
        rig.NewCode();
        using var s = new TcpClient();
        await s.ConnectAsync(IPAddress.Loopback, rig.Port);
        var stream = s.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: {Rig.Host}\r\nX-Forwarded-For: {Rig.PhoneV4}\r\nX-Forwarded-Proto: https\r\nTailscale-User-Login: {Rig.Owner}\r\nConnection: close\r\n\r\n"));
        var reply = await new StreamReader(stream).ReadToEndAsync();
        Assert.Matches("^HTTP/1.1 (400|404) ", reply);
    }

    [Fact]
    public async Task Every_answer_carries_the_safety_headers_and_no_server_name()
    {
        await using var rig = await Rig.StartAsync();
        rig.NewCode();
        foreach (var r in new[] { await rig.Send("GET", "/api/state"), await rig.Send("GET", "/", from: "100.64.0.9", change: m => m.Headers.Host = "x") })
        {
            var csp = string.Join("", r.Raw.Headers.GetValues("Content-Security-Policy"));
            Assert.Contains("default-src 'none'", csp, StringComparison.Ordinal);
            Assert.DoesNotContain("unsafe", csp, StringComparison.Ordinal);
            Assert.Equal("no-store", r.Raw.Headers.CacheControl!.ToString());
            Assert.True(r.Raw.Headers.Contains("Strict-Transport-Security"));
            Assert.False(r.Raw.Headers.Contains("Server"));
        }
    }

    [Fact]
    public async Task Every_file_of_the_phone_app_is_served_with_its_type()
    {
        await using var rig = await Rig.StartAsync();
        rig.NewCode();
        var folder = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
        Assert.True(files.Length >= 8);
        foreach (var file in files)
        {
            var r = await rig.Send("GET", "/" + Path.GetRelativePath(folder, file).Replace('\\', '/'));
            Assert.Equal(HttpStatusCode.OK, r.Status);
            Assert.NotNull(r.Raw.Content.Headers.ContentType);
            Assert.Equal(File.ReadAllBytes(file), await r.Raw.Content.ReadAsByteArrayAsync());
        }
        foreach (var other in new[] { "/api/none", "/nothing", "/nothing.js", "/assets/" })
            Assert.Equal(HttpStatusCode.NotFound, (await rig.Send("GET", other)).Status);
    }

    [Fact]
    public async Task A_flood_of_strangers_does_not_fill_the_log()
    {
        await using var rig = await Rig.StartAsync();
        var before = rig.Get<ChainedLog>().Head.N;
        for (var i = 0; i < 200; i++)
        {
            await rig.Send("GET", "/", from: "8.8.8.8");
            await rig.Send("GET", "/", change: m => m.Headers.Host = "x" + i);
        }
        Assert.Equal(2, rig.Get<ChainedLog>().Head.N - before);
        rig.Time.Advance(TimeSpan.FromHours(1));
        await rig.Send("GET", "/", from: "8.8.8.8");
        Assert.Equal(3, rig.Get<ChainedLog>().Head.N - before);
    }

    [Fact]
    public async Task A_link_to_the_front_page_opens_but_other_sites_get_nothing_else()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        void Link(HttpRequestMessage m, string mode, string dest)
        {
            m.Headers.Add("Sec-Fetch-Site", "cross-site");
            m.Headers.Add("Sec-Fetch-Mode", mode);
            m.Headers.Add("Sec-Fetch-Dest", dest);
        }
        var page = await rig.Send("GET", "/", change: m => Link(m, "navigate", "document"));
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("<div id=\"root\">", await page.Raw.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Send("GET", "/", change: m => Link(m, "navigate", "iframe"))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Send("GET", "/", change: m => Link(m, "no-cors", "image"))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Send("GET", "/api/status", cookie: cookie, change: m => Link(m, "navigate", "document"))).Status);
    }

    [Fact]
    public async Task A_damaged_or_unreadable_record_keeps_everyone_out()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        var good = File.ReadAllBytes(rig.Paths.Phone);
        foreach (var bad in new[] { "", "null", "{", "{}", "[]" })
        {
            File.WriteAllText(rig.Paths.Phone, bad);
            Assert.Equal(HttpStatusCode.NotFound, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await rig.Send("GET", "/api/state")).Status);
        }
        File.WriteAllBytes(rig.Paths.Phone, good);
        Assert.Equal(HttpStatusCode.OK, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
    }

    [Fact]
    public async Task Closing_works_even_when_the_disk_refuses_to_remember_it()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        var sign = new ClosedSign(rig.Paths with { Data = Path.Combine(rig.Root, "not-there") }, rig.Time);
        Assert.False(sign.IsUp);
        Assert.False(sign.PutUp());
        Assert.True(sign.IsUp);
        Assert.Equal(HttpStatusCode.OK, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
    }

    [Fact]
    public async Task Closing_the_door_shuts_everyone_out_until_someone_at_the_PC_opens_it()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Send("POST", "/api/close", cookie: cookie)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.SignIn(phone)).Status);
        await rig.DownAsync();
        await rig.UpAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await rig.SignIn(phone)).Status);
        Assert.Equal(0, AtThePc.OpenDoor(rig.Paths));
        // The old session stays dead. A new Face ID is needed.
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Send("GET", "/api/status", cookie: cookie)).Status);
        Assert.Equal(HttpStatusCode.OK, (await rig.SignIn(phone)).Status);
    }

    [Fact]
    public async Task Closing_needs_a_signed_in_phone()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        await rig.AddPhone(phone);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Send("POST", "/api/close")).Status);
        Assert.False(rig.Get<ClosedSign>().IsUp);
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PcRemote.Core;

namespace PcRemote.Gateway.Tests;

internal sealed class FakeMachine : IMachine
{
    public int Reads;
    public Task<double?> CpuAsync(CancellationToken cancel) => Task.FromResult<double?>(12.5);
    public (long Total, long Free)? Memory() => (64L << 30, 40L << 30);
    public Task<(GpuStatus? Gpu, string? Problem)> GpuAsync(CancellationToken cancel)
    {
        Interlocked.Increment(ref Reads);
        return Task.FromResult<(GpuStatus?, string?)>((new GpuStatus("NVIDIA GeForce RTX 5060 Ti", 61, 97, 6900, 8151, 120), null));
    }
}

/// <summary>A real gateway on a real local port, in a throwaway folder, with a clock the test controls.</summary>
internal sealed class Rig : IAsyncDisposable
{
    /// <summary>Clears a folder of a test. Something that is just ending may still write into it for a moment.</summary>
    /// <summary>Windows lets nobody write a file that a program is reading at that very moment. A moment later it does.</summary>
    public static void Write(string path, string text) { for (var i = 0; ; i++) try { File.WriteAllText(path, text); return; } catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && i < 80) { Thread.Sleep(25); } }
    public static void Sweep(string folder) { for (var i = 0; ; i++) try { Directory.Delete(folder, true); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 40) { Thread.Sleep(100); } }

    public const string Host = "pc.tail1234.ts.net";
    public const string Origin = "https://" + Host;
    public const string PhoneV4 = "100.101.102.103";
    public const string PhoneV6 = "fd7a:115c:a1e0::9";
    public const string Owner = "owner@example.com";

    public readonly string Root = Path.Combine(Path.GetTempPath(), "pcr-" + Guid.NewGuid().ToString("N"));
    public readonly FakeTimeProvider Time = new(new DateTimeOffset(2026, 12, 22, 4, 0, 0, TimeSpan.Zero));
    public readonly FakeMachine Machine = new();
    public readonly AppPaths Paths;
    public readonly int Port;
    private WebApplication? _app;
    public readonly HttpClient Http;

    private Rig()
    {
        Paths = AppPaths.Under(Root);
        Directory.CreateDirectory(Paths.Data);
        Directory.CreateDirectory(Paths.Inbox);
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Port = ((IPEndPoint)probe.LocalEndpoint).Port;
        Http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false }) { BaseAddress = new Uri($"http://127.0.0.1:{Port}") };
    }

    public static async Task<Rig> StartAsync()
    {
        var rig = new Rig();
        await rig.UpAsync();
        return rig;
    }

    public T Get<T>() where T : notnull => _app!.Services.GetRequiredService<T>();

    public async Task UpAsync()
    {
        _app = GatewayHost.Build(new GatewayConfig { Host = Host, OwnerLogin = Owner, Port = Port }, Paths, Time, Machine);
        await _app.StartAsync();
    }

    public async Task DownAsync()
    {
        if (_app is null) return;
        await _app.StopAsync();
        await _app.DisposeAsync();
        _app = null;
    }

    public async Task<(HttpStatusCode Status, JsonNode? Body, string? Cookie, HttpResponseMessage Raw)> Send(string method, string path, string? body = null,
        string? cookie = null, string from = PhoneV4, Action<HttpRequestMessage>? change = null)
    {
        var m = new HttpRequestMessage(new HttpMethod(method), path);
        m.Headers.Host = Host;
        m.Headers.Add("X-Forwarded-For", from);
        m.Headers.Add("X-Forwarded-Proto", "https");
        m.Headers.Add("Tailscale-User-Login", Owner);
        if (cookie is not null) m.Headers.Add("Cookie", $"{Sessions.Cookie}={cookie}");
        if (method != "GET")
        {
            m.Headers.Add("Origin", Origin);
            m.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body ?? "{}"));
            m.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        change?.Invoke(m);
        var r = await Http.SendAsync(m);
        var text = await r.Content.ReadAsStringAsync();
        JsonNode? json = null;
        try { json = text.Length > 0 ? JsonNode.Parse(text) : null; } catch (System.Text.Json.JsonException) { }
        string? set = null;
        if (r.Headers.TryGetValues("Set-Cookie", out var cookies))
            set = cookies.Select(c => c.Split(';')[0].Split('=', 2)).FirstOrDefault(p => p[0] == Sessions.Cookie)?[1];
        return (r.StatusCode, json, set, r);
    }

    public string NewCode() => new SetupCode(Paths, Time).Create();

    public async Task<string> AddPhone(SoftPhone phone, string from = PhoneV4)
    {
        var begin = await Send("POST", "/api/setup/begin", $$"""{"code":"{{NewCode()}}"}""", from: from);
        Assert.Equal(HttpStatusCode.OK, begin.Status);
        var finish = await Send("POST", "/api/setup/finish", phone.Make(begin.Body!, Origin), from: from);
        Assert.Equal(HttpStatusCode.OK, finish.Status);
        return finish.Cookie!;
    }

    public async Task<(HttpStatusCode Status, string? Cookie)> SignIn(SoftPhone phone, SoftPhone.Cheat? cheat = null, string from = PhoneV4)
    {
        var begin = await Send("POST", "/api/sign-in/begin", from: from);
        if (begin.Status != HttpStatusCode.OK) return (begin.Status, null);
        var finish = await Send("POST", "/api/sign-in/finish", phone.Sign(begin.Body!, Origin, cheat), from: from);
        return (finish.Status, finish.Cookie);
    }

    public async ValueTask DisposeAsync()
    {
        await DownAsync();
        Http.Dispose();
        Directory.Delete(Root, recursive: true);
    }
}

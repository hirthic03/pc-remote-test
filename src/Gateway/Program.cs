using System.Net;
using PcRemote.Core;
using PcRemote.Gateway;

var paths = AppPaths.Windows();

return args.FirstOrDefault() switch
{
    null or "run" => await RunAsync(),
    "brain" => await ServiceHost.RunAsync("PcRemoteBrain", s => s.AddSingleton<BrainService>().AddHostedService(p => p.GetRequiredService<BrainService>()), paths),
    // The speech engine, started by the model service when he speaks.
    "ears" when args.Length == 5 => await Ears.RunAsync(args[1], int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), args[3], args[4]),
    "hands" => await HandsAsync(),
    "admin" => await AdminAsync(),
    "allow-admin" => AtThePc.AllowAdmin(paths),
    "deny-admin" => AtThePc.DenyAdmin(paths),
    // The live screen, started by the administrator helper in the session that is on the monitor.
    "live" when args.Length == 4 && OperatingSystem.IsWindows() => await LiveLauncher.RunAsync(paths, args[1], int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), long.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture)),
    "recycle" when args.Length == 2 && OperatingSystem.IsWindows() => Recycle(args[1]),
    "ask-hands" when args.Length == 3 => await AskHandsAsync(args[1], args[2]),
    "read-document" when args.Length == 2 => HandsService.ReadDocument(paths, args[1]),
    "new-code" => AtThePc.NewCode(paths),
    "forget-phone" => AtThePc.ForgetPhone(paths),
    "open-door" => AtThePc.OpenDoor(paths),
    "new-log" => AtThePc.NewLog(paths),
    "check" => AtThePc.Check(paths),
    // Used by the installer.
    "leave" => HandsService.Leave(),
    "prepare-model" when args.Length == 4 => OllamaStore.Prepare(args[1], args[2], args[3]),
    "try-brain" when args.Length == 2 => await TryBrain.RunAsync(paths, args[1]),
    "try-ears" when args.Length == 3 => await TryBrain.EarsAsync(paths, args[1], args[2]),
    _ => AtThePc.Help(),
};

// Runs in the owner's session, started and watched by PcRemote.Eyes. It ends when that program ends.
async Task<int> HandsAsync()
{
    if (args.Length > 1 && int.TryParse(args[1], out var parent))
    {
        try { var p = System.Diagnostics.Process.GetProcessById(parent); _ = p.WaitForExitAsync().ContinueWith(_ => Environment.Exit(0), TaskScheduler.Default); }
        catch (ArgumentException) { return 0; }
    }
    return await ServiceHost.RunAsync("PcRemoteHands", s => s.AddHostedService(p =>
        new HandsService(paths, p.GetRequiredService<TimeProvider>(), p.GetRequiredService<ILogger<HandsService>>(), OperatingSystem.IsWindows() ? new PcEyes() : null) { Reader = Environment.ProcessPath, Opener = OperatingSystem.IsWindows() ? new Opener() : null, Box = OperatingSystem.IsWindowsVersionAtLeast(10) ? new ClosedBox() : null, Screen = OperatingSystem.IsWindows() ? new Screen(p.GetRequiredService<TimeProvider>()) : null, Deep = DeepKeeper.Beside(paths, p.GetRequiredService<TimeProvider>(), p.GetRequiredService<ILogger<DeepKeeper>>()) }), paths);
}

// Puts one thing into the recycle bin of whoever runs it.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
static int Recycle(string path)
{
    try { new Opener().Recycle(path); return File.Exists(path) || Directory.Exists(path) ? 1 : 0; }
    catch (Exception e) when (e is IOException or RefusedException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return 1; }
}

// The only part with administrator rights.
async Task<int> AdminAsync()
{
    if (!OperatingSystem.IsWindows()) return 2;
    var runner = new AdminRunner(paths);
    return await ServiceHost.RunAsync("PcRemoteAdmin", s => s.AddHostedService(p =>
        new AdminService(paths, p.GetRequiredService<TimeProvider>(), p.GetRequiredService<ILogger<AdminService>>(), runner)
        {
            Live = OperatingSystem.IsWindows() ? new LiveLauncher(paths, p.GetRequiredService<ILogger<LiveLauncher>>()) : null,
            Alert = async text =>
            {
                using var alerts = new Alerts(paths, new PhoneStore(paths), GatewayConfig.Load(paths.Config), TimeProvider.System, p.GetRequiredService<ILogger<Alerts>>());
                await alerts.SendAsync(text, CancellationToken.None);
            },
        }), paths);
}

// For the installer and for tests at the PC: asks the helper directly, without the AI.
async Task<int> AskHandsAsync(string tool, string arguments)
{
    try
    {
        using var telemetry = new Telemetry(new Machine(), paths, TimeProvider.System);
        var call = ToolBook.Check(tool, System.Text.Json.Nodes.JsonNode.Parse(arguments) as System.Text.Json.Nodes.JsonObject);
        Console.WriteLine((await new Toolbox(GatewayHost.Known(paths, GatewayConfig.Load(paths.Config)), telemetry).RunAsync(call, 1, 4000, CancellationToken.None)).Text);
        return 0;
    }
    catch (Exception e) when (e is PipeException or RefusedException) { Console.WriteLine(e.Message); return 3; }
    catch (System.Text.Json.JsonException) { Console.WriteLine("The second part must be JSON, for example {\"folder\":\"documents\"}."); return 2; }
}

async Task<int> RunAsync()
{
    var app = GatewayHost.Build(GatewayConfig.Load(paths.Config), paths, TimeProvider.System, new Machine());
    await app.RunAsync();
    return 0;
}

internal static class GatewayHost
{
    public const string ServiceName = "PcRemoteGateway";

    /// <summary>The helper runs as the owner, and only the settings say who that is.</summary>
    internal static AppPaths Known(AppPaths paths, GatewayConfig config) =>
        config.OwnerSid is { } sid ? paths with { PipeOwners = new Dictionary<string, string>(paths.PipeOwners) { ["hands"] = sid } } : paths;

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static void NameTheEventSource(Microsoft.Extensions.Logging.EventLog.EventLogSettings settings) => settings.SourceName = ServiceName;

    public static WebApplication Build(GatewayConfig config, AppPaths paths, TimeProvider time, IMachine machine, Action<WebApplicationBuilder>? change = null)
    {
        config.Check();
        paths = Known(paths, config);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, Args = [] });
        // First the console, then the service part: as a service it adds the Windows event log, where a failed start can be read.
        builder.Logging.ClearProviders().AddSimpleConsole().SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddWindowsService(o => o.ServiceName = ServiceName);
        if (OperatingSystem.IsWindows()) builder.Services.Configure<Microsoft.Extensions.Logging.EventLog.EventLogSettings>(NameTheEventSource);
        builder.WebHost.ConfigureKestrel(k =>
        {
            // This PC only. Nothing on the home network or the internet can connect here.
            k.Listen(IPAddress.Loopback, config.Port);
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 64 * 1024;
            k.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
            k.Limits.MaxConcurrentConnections = 100;
            k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
        });
        builder.Services
            .AddSingleton(config).AddSingleton(paths).AddSingleton(time).AddSingleton(machine)
            .AddSingleton(new ChainedLog(paths.Log, time))
            .AddSingleton<PhoneStore>().AddSingleton<SetupCode>().AddSingleton<Sessions>().AddSingleton<Passkeys>()
            .AddSingleton<ClosedSign>().AddSingleton<SetupTicket>().AddSingleton<MoveTicket>().AddSingleton<TailnetBook>().AddSingleton<Telemetry>()
            .AddSingleton<Door>()
            .AddSingleton<IPostman>(p => new Postman(p.GetRequiredService<ILogger<Postman>>())).AddSingleton<PostBox>().AddSingleton<Reminders>().AddSingleton<OwnHands>().AddHostedService<ReminderClock>()
            .AddSingleton<ChatStore>().AddSingleton<ILanes, Lanes>().AddSingleton<Talker>().AddSingleton<IToolbox, Toolbox>().AddSingleton<ModelNews>().AddHostedService(p => p.GetRequiredService<ModelNews>()).AddSingleton<AtomicChat>().AddSingleton<IThinker, DeepSeek>().AddSingleton<Thoughts>().AddHostedService(p => p.GetRequiredService<Thoughts>()).AddSingleton<Approvals>().AddSingleton<Trust>().AddSingleton<Undoer>().AddSingleton<Doer>().AddSingleton<Recipes>().AddSingleton<Pictures>().AddSingleton<Notices>().AddSingleton<Alerts>().AddHostedService<AlertWatch>().AddSingleton<IWorker, Agent>().AddSingleton<Turns>().AddSingleton<LiveLink>();
        change?.Invoke(builder);
        var app = builder.Build();
        app.UseMiddleware<Door>();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(10), KeepAliveTimeout = TimeSpan.FromSeconds(20) });
        app.UseRouting();
        Api.Map(app);
        Pages.Map(app);
        app.Services.GetRequiredService<ChainedLog>().Write("start", $"gateway {Api.Version} started");
        return app;
    }
}

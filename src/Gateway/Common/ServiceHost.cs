using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>The shared frame of the parts that run without a web address.</summary>
internal static class ServiceHost
{
    public static async Task<int> RunAsync(string name, Action<IServiceCollection> add, AppPaths paths)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddWindowsService(o => o.ServiceName = name);
        // The helper is no service, but its faults belong in the same Windows log.
        if (OperatingSystem.IsWindows() && !Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService()) builder.Logging.AddEventLog();
        if (OperatingSystem.IsWindows()) builder.Services.Configure<Microsoft.Extensions.Logging.EventLog.EventLogSettings>(GatewayHost.NameTheEventSource);
        builder.Services.AddSingleton(paths).AddSingleton(TimeProvider.System).AddSingleton<IMachine, Machine>();
        add(builder.Services);
        await builder.Build().RunAsync();
        return 0;
    }
}

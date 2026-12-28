using System.Reflection;
using NetworkDiagnostics.Core.Logging;
using NetworkDiagnostics.Core.Services;
using NetworkDiagnostics.Core.Settings;

namespace NetworkDiagnostics;

/// <summary>
/// The app's composition root: the one place that picks concrete implementations.
/// The form depends only on the interfaces, so any service can be swapped or faked.
/// </summary>
internal sealed class AppServices
{
    public required DiagnosticLog Log { get; init; }
    public required IAdapterProvider Adapters { get; init; }
    public required IPublicIpProvider PublicIp { get; init; }
    public required IExternalPortTester PortTester { get; init; }
    public required IPortOwnerLookup PortOwners { get; init; }
    public required IFirewallInspector Firewall { get; init; }
    public required IUpnpClient Upnp { get; init; }
    public required IPingService Ping { get; init; }
    public required ISystemInfoProvider SystemInfo { get; init; }
    public required SettingsStore Settings { get; init; }

    public static AppServices CreateDefault()
    {
        // One shared HttpClient. Each call applies its own timeout through a cancellation token.
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"NetworkDiagnostics/{AppInfo.Version}");

        return new AppServices
        {
            Log = new DiagnosticLog(),
            Adapters = new AdapterService(),
            PublicIp = new PublicIpService(http),
            PortTester = new FuncomPortTester(http),
            PortOwners = new PortOwnerLookup(),
            Firewall = new WindowsFirewallInspector(),
            Upnp = new UpnpClient(http),
            Ping = new PingService(),
            SystemInfo = new SystemInfoService(),
            Settings = new SettingsStore(),
        };
    }
}

internal static class AppInfo
{
    public static string Version { get; } =
        (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0")
        .Split('+')[0];

    /// <summary>The running executable; firewall rules scoped to this program also cover the test listener.</summary>
    public static string? ExecutablePath { get; } = Environment.ProcessPath;
}

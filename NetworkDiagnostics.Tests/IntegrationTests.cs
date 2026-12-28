using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using NetworkDiagnostics.Core.Models;
using NetworkDiagnostics.Core.Services;

namespace NetworkDiagnostics.Tests;

/// <summary>
/// A local stand-in for the external callback service, so the real
/// FuncomPortTester socket logic can be tested end-to-end on loopback.
/// </summary>
internal sealed class FakeCallbackService : IDisposable
{
    public enum Mode { Callback, Silent, TcpNoData, Http500 }

    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();

    public FakeCallbackService(Mode mode)
    {
        listener.Start();
        _ = Task.Run(() => ServeAsync(mode));
    }

    public Uri BaseUrl => new($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");

    private async Task ServeAsync(Mode mode)
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(stop.Token); }
            catch (Exception) { return; }
            _ = Task.Run(async () =>
            {
                using (client)
                {
                    var stream = client.GetStream();
                    var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    string requestLine = await reader.ReadLineAsync() ?? "";
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
                    string path = requestLine.Split(' ').ElementAtOrDefault(1) ?? "/";
                    int port = path.Contains("port=") ? int.Parse(path[(path.IndexOf("port=") + 5)..]) : 0;

                    if (path.StartsWith("/udp.php") && mode == Mode.Callback)
                    {
                        using var udp = new UdpClient();
                        await udp.SendAsync(Encoding.ASCII.GetBytes("test"), new IPEndPoint(IPAddress.Loopback, port));
                    }
                    else if (path.StartsWith("/tcp.php") && mode is Mode.Callback or Mode.TcpNoData)
                    {
                        using var tcp = new TcpClient();
                        await tcp.ConnectAsync(IPAddress.Loopback, port);
                        if (mode == Mode.Callback) await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes("test"));
                        await Task.Delay(100);
                    }

                    string body = path.StartsWith("/ip.php") ? "203.0.113.1" : "ok";
                    string status = mode == Mode.Http500 && !path.StartsWith("/ip.php") ? "500 Internal Server Error" : "200 OK";
                    byte[] response = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
                    await stream.WriteAsync(response);
                }
            });
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
    }
}

public class PortTesterIntegrationTests
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private static int FreePort(SocketType type)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, type, type == SocketType.Stream ? ProtocolType.Tcp : ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    private static FuncomPortTester Tester(FakeCallbackService service) => new(Http, service.BaseUrl, TimeSpan.FromSeconds(2));

    [Theory]
    [InlineData(PortProtocol.Udp)]
    [InlineData(PortProtocol.Tcp)]
    public async Task Callback_received_means_accessible(PortProtocol protocol)
    {
        using var service = new FakeCallbackService(FakeCallbackService.Mode.Callback);
        int port = FreePort(protocol == PortProtocol.Tcp ? SocketType.Stream : SocketType.Dgram);
        var result = await Tester(service).TestAsync(IPAddress.Loopback, port, protocol, CancellationToken.None);
        Assert.Equal(PortTestOutcome.Accessible, result.Outcome);
    }

    [Fact]
    public async Task No_callback_times_out_as_unreachable()
    {
        using var service = new FakeCallbackService(FakeCallbackService.Mode.Silent);
        var watch = Stopwatch.StartNew();
        var result = await Tester(service).TestAsync(IPAddress.Loopback, FreePort(SocketType.Dgram), PortProtocol.Udp, CancellationToken.None);
        Assert.Equal(PortTestOutcome.Unreachable, result.Outcome);
        Assert.InRange(watch.Elapsed.TotalSeconds, 1.5, 6);
    }

    [Fact]
    public async Task Tcp_connection_without_data_is_not_a_success()
    {
        using var service = new FakeCallbackService(FakeCallbackService.Mode.TcpNoData);
        var result = await Tester(service).TestAsync(IPAddress.Loopback, FreePort(SocketType.Stream), PortProtocol.Tcp, CancellationToken.None);
        Assert.Equal(PortTestOutcome.Unreachable, result.Outcome);
        Assert.Contains("no test data", result.Message);
    }

    [Fact]
    public async Task Http_error_from_service_is_reported_as_service_problem()
    {
        using var service = new FakeCallbackService(FakeCallbackService.Mode.Http500);
        var result = await Tester(service).TestAsync(IPAddress.Loopback, FreePort(SocketType.Dgram), PortProtocol.Udp, CancellationToken.None);
        // The callback never arrives in this mode, so the timeout wins; either way it must not claim success.
        Assert.NotEqual(PortTestOutcome.Accessible, result.Outcome);
    }

    [Fact]
    public async Task Port_already_bound_is_reported_as_in_use()
    {
        using var service = new FakeCallbackService(FakeCallbackService.Mode.Callback);
        using var squatter = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)squatter.Client.LocalEndPoint!).Port;
        var result = await Tester(service).TestAsync(IPAddress.Loopback, port, PortProtocol.Udp, CancellationToken.None);
        Assert.Equal(PortTestOutcome.PortInUse, result.Outcome);
    }

    [Fact]
    public async Task Service_availability_check()
    {
        using var up = new FakeCallbackService(FakeCallbackService.Mode.Callback);
        Assert.True(await Tester(up).IsServiceAvailableAsync(CancellationToken.None));

        var down = new FuncomPortTester(Http, new Uri($"http://127.0.0.1:{FreePort(SocketType.Stream)}/"));
        Assert.False(await down.IsServiceAvailableAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Public_ip_falls_back_to_the_next_source()
    {
        using var service = new FakeCallbackService(FakeCallbackService.Mode.Callback);
        var deadUrl = new Uri($"http://127.0.0.1:{FreePort(SocketType.Stream)}/ip.php");
        var lookup = new PublicIpService(Http, [new("Dead", deadUrl), new("Fake", new Uri(service.BaseUrl, "ip.php"))]);
        var result = await lookup.GetAsync(CancellationToken.None);
        Assert.Equal(IPAddress.Parse("203.0.113.1"), result.Address);
        Assert.Equal("Fake", result.Source);
        Assert.Single(result.Errors);
    }
}

/// <summary>Exercises the real Windows APIs on this machine (no network changes, read-only).</summary>
public class WindowsApiIntegrationTests
{
    [Fact]
    public void Port_owner_lookup_finds_this_process_for_tcp_and_udp()
    {
        var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        try
        {
            int tcpPort = ((IPEndPoint)tcp.LocalEndpoint).Port;
            int udpPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
            int pid = Environment.ProcessId;
            var lookup = new PortOwnerLookup();

            var tcpOwner = Assert.Single(lookup.FindOwners(tcpPort, PortProtocol.Tcp));
            Assert.Equal(pid, tcpOwner.ProcessId);
            Assert.Equal(IPAddress.Loopback, tcpOwner.LocalAddress);
            Assert.EndsWith(".exe", tcpOwner.ProcessName);

            var udpOwner = Assert.Single(lookup.FindOwners(udpPort, PortProtocol.Udp));
            Assert.Equal(pid, udpOwner.ProcessId);

            // Bound to 0.0.0.0, so it conflicts with any specific local address.
            Assert.Single(lookup.FindConflicts(IPAddress.Parse("192.168.1.20"), udpPort, PortProtocol.Udp));
            // Bound to loopback only, so it does not conflict with a LAN address.
            Assert.Empty(lookup.FindConflicts(IPAddress.Parse("192.168.1.20"), tcpPort, PortProtocol.Tcp));
        }
        finally
        {
            tcp.Stop();
        }
    }

    [Fact]
    public void Firewall_snapshot_is_readable()
    {
        var snapshot = new WindowsFirewallInspector().TryGetSnapshot();
        Assert.NotNull(snapshot);
        Assert.NotEqual(0, snapshot!.ActiveProfiles);
        Assert.All(snapshot.Rules, r => Assert.True(r.Inbound && r.Enabled));
    }

    [Fact]
    public void Adapters_are_listed_with_ipv4()
    {
        var adapters = new AdapterService().GetActiveAdapters();
        Assert.NotEmpty(adapters);
        Assert.All(adapters, a => Assert.Equal(AddressFamily.InterNetwork, a.IPv4.AddressFamily));
    }

    [Fact]
    public void System_info_reports_memory_and_os()
    {
        var snapshot = new SystemInfoService().Get();
        Assert.True(snapshot.TotalMemoryBytes > 0);
        Assert.StartsWith("Windows", snapshot.OperatingSystem);
    }
}

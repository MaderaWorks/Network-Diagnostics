using System.Collections.Concurrent;
using System.Net;
using NetworkDiagnostics.Core.Logging;
using NetworkDiagnostics.Core.Models;
using NetworkDiagnostics.Core.Reporting;
using NetworkDiagnostics.Core.Services;
using NetworkDiagnostics.Core.Settings;

namespace NetworkDiagnostics.Tests;

internal sealed class FakeTester(bool serviceUp = true, Func<int, PortProtocol, PortTestOutcome>? outcome = null) : IExternalPortTester
{
    public ConcurrentBag<(int Port, PortProtocol Protocol)> Tested { get; } = new();

    public Task<bool> IsServiceAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(serviceUp);

    public Task<ProtocolTestResult> TestAsync(IPAddress localAddress, int port, PortProtocol protocol, CancellationToken cancellationToken)
    {
        Tested.Add((port, protocol));
        var result = outcome?.Invoke(port, protocol) ?? PortTestOutcome.Accessible;
        return Task.FromResult(new ProtocolTestResult(protocol, result, result.ToString()));
    }
}

internal sealed class FakeOwners(params PortOwner[] owners) : IPortOwnerLookup
{
    public IReadOnlyList<PortOwner> FindOwners(int port, PortProtocol protocol) =>
        owners.Where(o => o.Port == port && protocol.HasFlag(o.Protocol)).ToArray();
}

public class CoordinatorTests
{
    private static readonly IPAddress Local = IPAddress.Parse("192.168.1.20");
    private static readonly Func<TimeSpan, CancellationToken, Task> NoDelay = (_, _) => Task.CompletedTask;

    private static (int, PortDefinition)[] Rows(params PortDefinition[] rows) => rows.Select((r, i) => (i, r)).ToArray();

    [Fact]
    public async Task All_rows_tested_and_reported_in_order()
    {
        var tester = new FakeTester();
        var reported = new ConcurrentBag<PortRowResult>();
        var coordinator = new PortCheckCoordinator(tester, new FakeOwners(), new DiagnosticLog(), delay: NoDelay);

        var results = await coordinator.RunAsync(Local, Rows(GamePresets.Default.Ports.ToArray()), new SyncProgress(reported.Add), CancellationToken.None);

        Assert.Equal([0, 1, 2, 3], results.Select(r => r.Index));
        Assert.All(results, r => Assert.Equal(RowStatus.Accessible, r.Status));
        Assert.Equal(5, tester.Tested.Count); // 7777 is UDP and TCP
        Assert.Equal(4, reported.Count);
    }

    [Fact]
    public async Task Invalid_port_is_reported_without_testing()
    {
        var tester = new FakeTester();
        var coordinator = new PortCheckCoordinator(tester, new FakeOwners(), new DiagnosticLog(), delay: NoDelay);
        var results = await coordinator.RunAsync(Local, Rows(new PortDefinition("Bad", 0, PortProtocol.Udp)), null, CancellationToken.None);
        Assert.Equal(RowStatus.Invalid, results.Single().Status);
        Assert.Empty(tester.Tested);
    }

    [Fact]
    public async Task Service_outage_marks_rows_as_warnings_not_failures()
    {
        var log = new DiagnosticLog();
        var tester = new FakeTester(serviceUp: false);
        var coordinator = new PortCheckCoordinator(tester, new FakeOwners(), log, delay: NoDelay);
        var results = await coordinator.RunAsync(Local, Rows(GamePresets.Default.Ports.ToArray()), null, CancellationToken.None);
        Assert.All(results, r => Assert.Equal(RowStatus.Warning, r.Status));
        Assert.Empty(tester.Tested);
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("not responding"));
    }

    [Fact]
    public async Task Port_held_by_another_program_is_skipped_and_named()
    {
        var owners = new FakeOwners(new PortOwner(PortProtocol.Udp, IPAddress.Any, 7777, 4120, "ConanSandboxServer.exe"));
        var tester = new FakeTester();
        var coordinator = new PortCheckCoordinator(tester, owners, new DiagnosticLog(), delay: NoDelay);
        var results = await coordinator.RunAsync(Local, Rows(new PortDefinition("Game", 7777, PortProtocol.Both)), null, CancellationToken.None);

        var row = results.Single();
        Assert.Equal([(7777, PortProtocol.Tcp)], tester.Tested.ToArray()); // only TCP was free to test
        var udp = row.Results.Single(r => r.Protocol == PortProtocol.Udp);
        Assert.Equal(PortTestOutcome.PortInUse, udp.Outcome);
        Assert.Contains("ConanSandboxServer.exe (PID 4120)", udp.Message);
    }

    [Fact]
    public async Task Owner_on_a_different_local_address_does_not_conflict()
    {
        var owners = new FakeOwners(new PortOwner(PortProtocol.Udp, IPAddress.Parse("10.8.0.2"), 7778, 1, "vpn.exe"));
        var tester = new FakeTester();
        var coordinator = new PortCheckCoordinator(tester, owners, new DiagnosticLog(), delay: NoDelay);
        var results = await coordinator.RunAsync(Local, Rows(new PortDefinition("Raw", 7778, PortProtocol.Udp)), null, CancellationToken.None);
        Assert.Equal(RowStatus.Accessible, results.Single().Status);
    }

    [Fact]
    public async Task Rows_are_staggered()
    {
        var delays = new ConcurrentBag<TimeSpan>();
        var coordinator = new PortCheckCoordinator(new FakeTester(), new FakeOwners(), new DiagnosticLog(),
            new PortCheckOptions(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(9)),
            (d, _) => { delays.Add(d); return Task.CompletedTask; });
        await coordinator.RunAsync(Local, Rows(GamePresets.Default.Ports.ToArray()), null, CancellationToken.None);
        Assert.Equal([2, 4, 6], delays.Select(d => d.TotalSeconds).Order());
    }

    [Fact]
    public async Task Failures_are_logged_as_errors()
    {
        var log = new DiagnosticLog();
        var tester = new FakeTester(outcome: (_, p) => p == PortProtocol.Tcp ? PortTestOutcome.Unreachable : PortTestOutcome.Accessible);
        var coordinator = new PortCheckCoordinator(tester, new FakeOwners(), log, delay: NoDelay);
        var results = await coordinator.RunAsync(Local, Rows(new PortDefinition("Game", 7777, PortProtocol.Both)), null, CancellationToken.None);
        Assert.Equal(RowStatus.Partial, results.Single().Status);
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Error && e.Message.StartsWith("Game (7777/TCP)"));
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Success && e.Message.StartsWith("Game (7777/UDP)"));
    }

    /// <summary>Progress&lt;T&gt; posts asynchronously; this reports inline so tests can assert immediately.</summary>
    private sealed class SyncProgress(Action<PortRowResult> action) : IProgress<PortRowResult>
    {
        public void Report(PortRowResult value) => action(value);
    }
}

public class ReportBuilderTests
{
    private static DiagnosticState State(bool cgnat = false) => new()
    {
        AppVersion = "3.5.0",
        GeneratedAt = new DateTime(2026, 12, 20, 14, 30, 0),
        Adapter = new AdapterInfo("id", "Ethernet", "Intel I225-V", ConnectionKind.Ethernet, IPAddress.Parse("192.168.1.20"), 24,
            [IPAddress.Parse("192.168.1.1")], [IPAddress.Parse("1.1.1.1")], true, "00-1A-2B-3C-4D-5E", [IPAddress.Parse("2001:db8::5")], 1_000_000_000),
        PublicIp = new PublicIpResult(IPAddress.Parse("203.0.113.10"), "Funcom", []),
        Nat = cgnat
            ? new NatAssessment(NatKind.CarrierGradeNat, "Carrier-grade NAT (CGNAT)", "...")
            : new NatAssessment(NatKind.SingleNat, "Normal router NAT", "..."),
        Ports = GamePresets.Default.Ports,
        PortResults = new Dictionary<int, PortRowResult>
        {
            [0] = new(0, GamePresets.Default.Ports[0], [new(PortProtocol.Udp, PortTestOutcome.Accessible, ""), new(PortProtocol.Tcp, PortTestOutcome.Accessible, "")]),
            [3] = new(3, GamePresets.Default.Ports[3], [new(PortProtocol.Tcp, PortTestOutcome.Unreachable, "")]),
        },
        Firewall = new Dictionary<int, FirewallCheck> { [3] = new(FirewallVerdict.NoMatchingRule, []) },
        UpnpGateway = new UpnpGateway("Home Router", new Uri("http://192.168.1.1/ctl"), "urn:x", null),
        UpnpMappings = [new UpnpMapping(7778, PortProtocol.Udp, IPAddress.Parse("192.168.1.50"), 7778, true, "old", 0)],
        Log = [new LogEntry(DateTime.Now, LogLevel.Error, "Public IP 203.0.113.10 failed something")],
    };

    [Fact]
    public void Report_includes_key_sections_and_results()
    {
        string report = ReportBuilder.Build(State(), hideSensitive: false);
        Assert.Contains("Network Diagnostics 3.5.0 report - 2026-12-20 14:30", report);
        Assert.Contains("== Ports ==", report);
        Assert.Contains("Reachable", report);
        Assert.Contains("Not reachable", report);
        Assert.Contains("203.0.113.10", report);
        Assert.Contains("00-1A-2B-3C-4D-5E", report);
        Assert.Contains("1 of 2 tested port row(s) reachable", report);
        Assert.Contains("no Windows Firewall allow rule", report);
        Assert.Contains("Router forwards 7778/UDP to 192.168.1.50, not to this PC", report);
        Assert.Contains("DHCP", report);
    }

    [Fact]
    public void Hidden_report_masks_public_ip_mac_and_ipv6_everywhere()
    {
        string report = ReportBuilder.Build(State(), hideSensitive: true);
        Assert.DoesNotContain("203.0.113.10", report);
        Assert.DoesNotContain("00-1A-2B-3C-4D-5E", report);
        Assert.DoesNotContain("2001:db8::5", report);
        Assert.Contains("203.0.x.x", report);
    }

    [Fact]
    public void Hidden_report_masks_router_wan_address_in_log_messages()
    {
        var state = State() with
        {
            RouterWanAddress = IPAddress.Parse("198.51.100.7"),
            Log = [new LogEntry(DateTime.Now, LogLevel.Error, "Your router's WAN address (198.51.100.7) differs from the public IP (203.0.113.10).")],
        };
        string report = ReportBuilder.Build(state, hideSensitive: true);
        Assert.DoesNotContain("198.51.100.7", report);
        Assert.DoesNotContain("203.0.113.10", report);
        Assert.Contains("198.51.x.x", report);
    }

    [Fact]
    public void Hidden_report_masks_a_directly_held_public_ip_and_ipv6_dns()
    {
        var state = State();
        state = state with
        {
            Adapter = state.Adapter! with
            {
                IPv4 = IPAddress.Parse("203.0.113.10"),
                Gateways = [IPAddress.Parse("203.0.113.1")],
                DnsServers = [IPAddress.Parse("1.1.1.1"), IPAddress.Parse("2001:db8::1")],
            },
        };
        string report = ReportBuilder.Build(state, hideSensitive: true);
        Assert.DoesNotContain("203.0.113.", report);
        Assert.DoesNotContain("2001:db8", report);
        Assert.Contains("1.1.1.1", report);
    }

    [Fact]
    public void Cgnat_is_the_first_summary_line() =>
        Assert.StartsWith("Carrier-grade NAT", ReportBuilder.Summarize(State(cgnat: true))[0]);
}

public class SettingsStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "nd-tests-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(directory, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var settings = new SettingsStore(FilePath).Load();
        Assert.Equal(GamePresets.Default.Ports, settings.ToPortDefinitions());
    }

    [Fact]
    public void Round_trip()
    {
        var store = new SettingsStore(FilePath);
        var settings = AppSettings.CreateDefault().WithPorts([new PortDefinition("Valheim", 2456, PortProtocol.Udp)]);
        settings.AdapterId = "{abc}";
        settings.HideSensitiveInReport = true;
        store.Save(settings);

        var loaded = store.Load();
        Assert.Equal("{abc}", loaded.AdapterId);
        Assert.True(loaded.HideSensitiveInReport);
        Assert.Equal([new PortDefinition("Valheim", 2456, PortProtocol.Udp)], loaded.ToPortDefinitions());
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void Corrupt_file_falls_back_to_defaults()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(FilePath, "{ not json");
        Assert.Equal(GamePresets.Default.Ports, new SettingsStore(FilePath).Load().ToPortDefinitions());
    }

    [Fact]
    public void Bad_protocol_in_file_becomes_udp()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(FilePath, """{"Ports":[{"Name":"X","Port":1234,"Protocol":"carrier pigeon"}]}""");
        Assert.Equal(PortProtocol.Udp, new SettingsStore(FilePath).Load().ToPortDefinitions().Single().Protocol);
    }
}

using System.Net;
using NetworkDiagnostics.Core.Models;
using NetworkDiagnostics.Core.Services;

namespace NetworkDiagnostics.Tests;

public class PortModelTests
{
    [Theory]
    [InlineData("UDP", PortProtocol.Udp)]
    [InlineData("tcp", PortProtocol.Tcp)]
    [InlineData("UDP/TCP", PortProtocol.Both)]
    [InlineData("TCP + UDP", PortProtocol.Both)]
    public void Protocol_parses(string text, PortProtocol expected)
    {
        Assert.True(PortProtocolExtensions.TryParse(text, out var protocol));
        Assert.Equal(expected, protocol);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ICMP")]
    [InlineData(null)]
    public void Protocol_rejects_unknown(string? text) => Assert.False(PortProtocolExtensions.TryParse(text, out _));

    [Fact]
    public void Both_splits_udp_first() =>
        Assert.Equal([PortProtocol.Udp, PortProtocol.Tcp], PortProtocol.Both.Individual().ToArray());

    [Theory]
    [InlineData("7777", true)]
    [InlineData(" 1 ", true)]
    [InlineData("65535", true)]
    [InlineData("0", false)]
    [InlineData("65536", false)]
    [InlineData("abc", false)]
    public void Port_parsing(string text, bool valid) => Assert.Equal(valid, PortDefinition.TryParsePort(text, out _));

    private static PortRowResult Row(params PortTestOutcome[] outcomes) =>
        new(0, new PortDefinition("Game", 7777, PortProtocol.Both),
            outcomes.Select((o, i) => new ProtocolTestResult(i == 0 ? PortProtocol.Udp : PortProtocol.Tcp, o, "")).ToArray());

    [Fact]
    public void Row_status_accessible() => Assert.Equal(RowStatus.Accessible, Row(PortTestOutcome.Accessible, PortTestOutcome.Accessible).Status);

    [Fact]
    public void Row_status_partial_names_the_failed_protocol()
    {
        var row = Row(PortTestOutcome.Accessible, PortTestOutcome.Unreachable);
        Assert.Equal(RowStatus.Partial, row.Status);
        Assert.Equal("Partial (TCP failed)", row.Summary);
    }

    [Fact]
    public void Service_outage_is_a_warning_not_a_failure()
    {
        var row = Row(PortTestOutcome.ServiceUnavailable, PortTestOutcome.ServiceUnavailable);
        Assert.Equal(RowStatus.Warning, row.Status);
        Assert.Equal("Test service down", row.Summary);
    }

    [Fact]
    public void Port_in_use_is_a_warning() => Assert.Equal(RowStatus.Warning, Row(PortTestOutcome.PortInUse, PortTestOutcome.PortInUse).Status);

    [Fact]
    public void Real_failure_beats_inconclusive() =>
        Assert.Equal(RowStatus.Unreachable, Row(PortTestOutcome.Unreachable, PortTestOutcome.PortInUse).Status);
}

public class IpMathTests
{
    [Theory]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.1", true)]
    [InlineData("8.8.8.8", false)]
    public void Private_ranges(string ip, bool expected) => Assert.Equal(expected, IpMath.IsPrivate(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.127.255.254", true)]
    [InlineData("100.128.0.1", false)]
    [InlineData("100.63.255.255", false)]
    public void Cgnat_range(string ip, bool expected) => Assert.Equal(expected, IpMath.IsCarrierGradeNat(IPAddress.Parse(ip)));

    [Theory]
    [InlineData(24, "255.255.255.0")]
    [InlineData(16, "255.255.0.0")]
    [InlineData(0, "0.0.0.0")]
    [InlineData(32, "255.255.255.255")]
    [InlineData(20, "255.255.240.0")]
    public void Prefix_to_mask(int prefix, string mask) => Assert.Equal(mask, IpMath.PrefixToMask(prefix).ToString());

    [Fact]
    public void Redact_keeps_only_the_first_two_octets() => Assert.Equal("203.0.x.x", IpMath.Redact(IPAddress.Parse("203.0.113.42")));
}

public class NatAnalyzerTests
{
    private static readonly IPAddress Local = IPAddress.Parse("192.168.1.20");
    private static readonly IPAddress Public = IPAddress.Parse("203.0.113.10");

    [Fact]
    public void Unknown_without_public_ip() => Assert.Equal(NatKind.Unknown, NatAnalyzer.Assess(Local, null, null).Kind);

    [Fact]
    public void Direct_when_local_is_public() => Assert.Equal(NatKind.DirectPublic, NatAnalyzer.Assess(Public, Public, null).Kind);

    [Fact]
    public void Single_nat_when_router_wan_matches_public() => Assert.Equal(NatKind.SingleNat, NatAnalyzer.Assess(Local, Public, Public).Kind);

    [Fact]
    public void Double_nat_when_router_wan_is_private()
    {
        var result = NatAnalyzer.Assess(Local, Public, IPAddress.Parse("192.168.0.2"));
        Assert.Equal(NatKind.DoubleNat, result.Kind);
        Assert.True(result.BlocksPortForwarding);
    }

    [Fact]
    public void Cgnat_when_router_wan_in_shared_range() =>
        Assert.Equal(NatKind.CarrierGradeNat, NatAnalyzer.Assess(Local, Public, IPAddress.Parse("100.72.1.5")).Kind);

    [Fact]
    public void Cgnat_when_router_wan_is_a_different_public_ip() =>
        Assert.Equal(NatKind.CarrierGradeNat, NatAnalyzer.Assess(Local, Public, IPAddress.Parse("198.51.100.7")).Kind);

    [Fact]
    public void Unknown_without_upnp_explains_how_to_check_manually()
    {
        var result = NatAnalyzer.Assess(Local, Public, null);
        Assert.Equal(NatKind.Unknown, result.Kind);
        Assert.Contains(Public.ToString(), result.Detail);
        Assert.False(result.BlocksPortForwarding);
    }
}

public class PingStatsTests
{
    [Fact]
    public void Summarize_computes_jitter_and_loss()
    {
        var stats = PingService.Summarize("1.1.1.1", "Internet", 5, [10, 20, 10, 30]);
        Assert.Equal(4, stats.Received);
        Assert.Equal(20, stats.LossPercent);
        Assert.Equal(10, stats.MinMs);
        Assert.Equal(30, stats.MaxMs);
        Assert.Equal(17.5, stats.AvgMs);
        Assert.Equal((10 + 10 + 20) / 3d, stats.JitterMs);
    }

    [Fact]
    public void Summarize_no_replies()
    {
        var stats = PingService.Summarize("192.168.1.1", "Router", 4, []);
        Assert.Equal(100, stats.LossPercent);
        Assert.Null(stats.AvgMs);
        Assert.Contains("no replies", stats.Describe());
    }
}

public class SystemInfoTests
{
    [Fact]
    public void Windows_11_is_named_correctly_despite_registry() =>
        Assert.Equal("Windows 11 Pro 24H2 (build 26100)", SystemInfoService.FormatName("Windows 10 Pro", "24H2", 26100));

    [Fact]
    public void Windows_10_unchanged() =>
        Assert.Equal("Windows 10 Home 22H2 (build 19045)", SystemInfoService.FormatName("Windows 10 Home", "22H2", 19045));

    [Fact]
    public void Mac_formatting() => Assert.Equal("00-1A-2B-3C-4D-5E", AdapterService.FormatMac([0x00, 0x1A, 0x2B, 0x3C, 0x4D, 0x5E]));
}

public class GamePresetTests
{
    [Fact]
    public void Presets_are_valid_and_uniquely_named()
    {
        Assert.Equal(GamePresets.All.Count, GamePresets.All.Select(p => p.Name).Distinct().Count());
        foreach (var preset in GamePresets.All)
        {
            Assert.NotEmpty(preset.Ports);
            Assert.All(preset.Ports, p => Assert.True(p.IsValid, $"{preset.Name}: {p.Describe()}"));
        }
    }

    [Fact]
    public void Default_preset_matches_the_v3_4_ports()
    {
        Assert.Equal(
        [
            new PortDefinition("Game Client Port", 7777, PortProtocol.Both),
            new PortDefinition("Raw UDP Port", 7778, PortProtocol.Udp),
            new PortDefinition("Source Query Port", 27015, PortProtocol.Udp),
            new PortDefinition("RCON Port", 25575, PortProtocol.Tcp),
        ], GamePresets.Default.Ports);
    }

    [Fact]
    public void Match_detects_edited_rows_as_custom()
    {
        var ports = GamePresets.Find("Valheim")!.Ports.ToList();
        Assert.Equal("Valheim", GamePresets.Match(ports)?.Name);
        ports[0] = ports[0] with { Port = 2460 };
        Assert.Null(GamePresets.Match(ports));
    }
}

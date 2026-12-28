using System.Net;

namespace NetworkDiagnostics.Core.Models;

public enum ConnectionKind
{
    Ethernet,
    WiFi,
    Other,
}

/// <summary>A snapshot of one active network adapter with an IPv4 address.</summary>
public sealed record AdapterInfo(
    string Id,
    string Name,
    string Description,
    ConnectionKind Kind,
    IPAddress IPv4,
    int PrefixLength,
    IReadOnlyList<IPAddress> Gateways,
    IReadOnlyList<IPAddress> DnsServers,
    bool? IsDhcp,
    string MacAddress,
    IReadOnlyList<IPAddress> GlobalIPv6,
    long LinkSpeedBitsPerSecond)
{
    public string DisplayName => $"{Name} ({IPv4})";

    public IPAddress? PrimaryGateway => Gateways.FirstOrDefault();

    public string KindDisplay => Kind switch
    {
        ConnectionKind.Ethernet => "Ethernet",
        ConnectionKind.WiFi => "Wi-Fi",
        _ => "Other",
    };

    public string SubnetDisplay => $"{IpMath.PrefixToMask(PrefixLength)} (/{PrefixLength})";

    public string LinkSpeedDisplay => LinkSpeedBitsPerSecond switch
    {
        <= 0 => "Unknown",
        >= 1_000_000_000 => $"{LinkSpeedBitsPerSecond / 1_000_000_000d:0.#} Gbps",
        _ => $"{LinkSpeedBitsPerSecond / 1_000_000d:0} Mbps",
    };
}

public sealed record PublicIpResult(IPAddress? Address, string? Source, IReadOnlyList<string> Errors)
{
    public bool Success => Address is not null;
}

public enum NatKind
{
    Unknown,
    DirectPublic,
    SingleNat,
    DoubleNat,
    CarrierGradeNat,
}

public sealed record NatAssessment(NatKind Kind, string Summary, string Detail)
{
    /// <summary>True when ordinary router port forwarding cannot make the server reachable on its own.</summary>
    public bool BlocksPortForwarding => Kind is NatKind.CarrierGradeNat or NatKind.DoubleNat;
}

public sealed record PingStats(string Target, string Label, int Sent, int Received, double? MinMs, double? AvgMs, double? MaxMs, double? JitterMs)
{
    public double LossPercent => Sent == 0 ? 0 : (Sent - Received) * 100d / Sent;

    public string Describe() => Received == 0
        ? $"{Label} ({Target}): no replies ({Sent} sent)"
        : $"{Label} ({Target}): avg {AvgMs:0} ms, min {MinMs:0} / max {MaxMs:0}, jitter {JitterMs:0.#} ms, loss {LossPercent:0}%";
}

public sealed record SystemSnapshot(string OperatingSystem, ulong TotalMemoryBytes, ulong AvailableMemoryBytes)
{
    public ulong UsedMemoryBytes => TotalMemoryBytes - AvailableMemoryBytes;
    public double MemoryUsagePercent => TotalMemoryBytes == 0 ? 0 : UsedMemoryBytes * 100d / TotalMemoryBytes;

    public static string FormatGigabytes(ulong bytes) => $"{bytes / 1024d / 1024d / 1024d:0.0} GB";
}

/// <summary>A process that currently has a port open on this computer.</summary>
public sealed record PortOwner(PortProtocol Protocol, IPAddress LocalAddress, int Port, int ProcessId, string ProcessName)
{
    public string Describe() => $"{ProcessName} (PID {ProcessId})";
}

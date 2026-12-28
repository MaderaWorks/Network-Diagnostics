namespace NetworkDiagnostics.Core.Models;

[Flags]
public enum PortProtocol
{
    None = 0,
    Udp = 1,
    Tcp = 2,
    Both = Udp | Tcp,
}

public static class PortProtocolExtensions
{
    public static string ToDisplay(this PortProtocol protocol) => protocol switch
    {
        PortProtocol.Udp => "UDP",
        PortProtocol.Tcp => "TCP",
        PortProtocol.Both => "UDP/TCP",
        _ => "None",
    };

    /// <summary>Splits a protocol selection into its individual protocols (UDP first, matching the historical test order).</summary>
    public static IEnumerable<PortProtocol> Individual(this PortProtocol protocol)
    {
        if (protocol.HasFlag(PortProtocol.Udp)) yield return PortProtocol.Udp;
        if (protocol.HasFlag(PortProtocol.Tcp)) yield return PortProtocol.Tcp;
    }

    public static bool TryParse(string? text, out PortProtocol protocol)
    {
        protocol = PortProtocol.None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (string part in text.Split(new[] { '/', '+', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Equals("UDP", StringComparison.OrdinalIgnoreCase)) protocol |= PortProtocol.Udp;
            else if (part.Equals("TCP", StringComparison.OrdinalIgnoreCase)) protocol |= PortProtocol.Tcp;
            else if (part.Equals("BOTH", StringComparison.OrdinalIgnoreCase)) protocol |= PortProtocol.Both;
            else { protocol = PortProtocol.None; return false; }
        }
        return protocol != PortProtocol.None;
    }
}

/// <summary>One row of the port table: a named port that should be reachable from the internet.</summary>
public sealed record PortDefinition(string Name, int Port, PortProtocol Protocol)
{
    public const int MinPort = 1;
    public const int MaxPort = 65535;

    public bool IsValid => Port is >= MinPort and <= MaxPort && Protocol != PortProtocol.None;

    public string Describe() => $"{Name} ({Port}/{Protocol.ToDisplay()})";

    public static bool TryParsePort(string? text, out int port) =>
        int.TryParse(text?.Trim(), out port) && port is >= MinPort and <= MaxPort;
}

public enum PortTestOutcome
{
    Accessible,
    Unreachable,
    PortInUse,
    ServiceUnavailable,
    InvalidPort,
    LocalAddressError,
    Error,
}

public sealed record ProtocolTestResult(PortProtocol Protocol, PortTestOutcome Outcome, string Message)
{
    public bool Success => Outcome == PortTestOutcome.Accessible;
}

/// <summary>The overall state of a port row, used to choose colors and the status badge.</summary>
public enum RowStatus
{
    NotTested,
    Testing,
    Accessible,
    Partial,
    Unreachable,
    Warning,
    Invalid,
}

public sealed record PortRowResult(int Index, PortDefinition Definition, IReadOnlyList<ProtocolTestResult> Results)
{
    public RowStatus Status
    {
        get
        {
            if (Results.Count == 0) return RowStatus.NotTested;
            if (Results.Any(r => r.Outcome == PortTestOutcome.InvalidPort)) return RowStatus.Invalid;
            if (Results.All(r => r.Success)) return RowStatus.Accessible;
            // "Can't tell" outcomes are warnings, not failures: they say nothing about the router.
            if (Results.Where(r => !r.Success).All(r => IsInconclusive(r.Outcome))) return RowStatus.Warning;
            return Results.Any(r => r.Success) ? RowStatus.Partial : RowStatus.Unreachable;
        }
    }

    public string Summary => Status switch
    {
        RowStatus.Accessible => "Reachable",
        RowStatus.Invalid => "Invalid port",
        RowStatus.Partial => $"Partial ({string.Join(", ", Results.Where(r => !r.Success).Select(r => r.Protocol.ToDisplay()))} failed)",
        RowStatus.Unreachable => "Not reachable",
        RowStatus.Warning => Results.First(r => !r.Success).Outcome switch
        {
            PortTestOutcome.PortInUse => "Port in use locally",
            PortTestOutcome.ServiceUnavailable => "Test service down",
            PortTestOutcome.LocalAddressError => "Local IP problem",
            _ => "Could not test",
        },
        _ => "Not tested",
    };

    private static bool IsInconclusive(PortTestOutcome outcome) =>
        outcome is PortTestOutcome.PortInUse or PortTestOutcome.ServiceUnavailable or PortTestOutcome.LocalAddressError;
}

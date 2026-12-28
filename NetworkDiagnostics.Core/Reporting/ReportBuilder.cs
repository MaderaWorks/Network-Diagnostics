using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using NetworkDiagnostics.Core.Logging;
using NetworkDiagnostics.Core.Models;
using NetworkDiagnostics.Core.Services;

namespace NetworkDiagnostics.Core.Reporting;

/// <summary>Everything the app currently knows, gathered for a plain-text report.</summary>
public sealed record DiagnosticState
{
    public string AppVersion { get; init; } = "";
    public DateTime GeneratedAt { get; init; } = DateTime.Now;
    public AdapterInfo? Adapter { get; init; }
    public PublicIpResult? PublicIp { get; init; }
    public NatAssessment? Nat { get; init; }
    public UpnpGateway? UpnpGateway { get; init; }
    public IPAddress? RouterWanAddress { get; init; }
    public IReadOnlyList<UpnpMapping> UpnpMappings { get; init; } = [];
    public IReadOnlyList<PortDefinition> Ports { get; init; } = [];
    public IReadOnlyDictionary<int, PortRowResult> PortResults { get; init; } = new Dictionary<int, PortRowResult>();
    public IReadOnlyDictionary<int, FirewallCheck> Firewall { get; init; } = new Dictionary<int, FirewallCheck>();
    public IReadOnlyDictionary<int, string> PortOwners { get; init; } = new Dictionary<int, string>();
    public IReadOnlyList<PingStats> Pings { get; init; } = [];
    public SystemSnapshot? System { get; init; }
    public IReadOnlyList<LogEntry> Log { get; init; } = [];
}

/// <summary>Builds a plain-text report suitable for pasting into a support chat or forum.</summary>
public static class ReportBuilder
{
    public static string Build(DiagnosticState state, bool hideSensitive)
    {
        var sb = new StringBuilder();
        // Private addresses (LAN, router WAN behind another NAT) identify nobody, so only public ones are masked.
        string Ip(IPAddress? address) => address is null ? "(unknown)"
            : hideSensitive && IpMath.IsPubliclyRoutable(address) ? IpMath.Redact(address) : address.ToString();

        sb.AppendLine($"Network Diagnostics {state.AppVersion} report - {state.GeneratedAt:yyyy-MM-dd HH:mm}");
        if (hideSensitive) sb.AppendLine("(Public IP, IPv6 and MAC addresses are hidden.)");
        sb.AppendLine();

        Section(sb, "Summary");
        foreach (string line in Summarize(state)) sb.AppendLine($"- {line}");
        sb.AppendLine();

        Section(sb, "Ports");
        if (state.Ports.Count == 0) sb.AppendLine("(none)");
        for (int i = 0; i < state.Ports.Count; i++)
        {
            var port = state.Ports[i];
            string status = state.PortResults.TryGetValue(i, out var result) ? result.Summary : "Not tested";
            string firewall = state.Firewall.TryGetValue(i, out var fw) ? fw.Describe() : "Unknown";
            sb.Append($"{port.Name,-26} {port.Port,5}/{port.Protocol.ToDisplay(),-7}  {status,-22} firewall: {firewall}");
            if (state.PortOwners.TryGetValue(i, out var owner) && !string.IsNullOrEmpty(owner)) sb.Append($"  in use by: {owner}");
            sb.AppendLine();
        }
        sb.AppendLine();

        Section(sb, "Network");
        var a = state.Adapter;
        if (a is null)
        {
            sb.AppendLine("No active adapter.");
        }
        else
        {
            Line(sb, "Adapter", $"{a.Name} - {a.Description} ({a.KindDisplay}, {a.LinkSpeedDisplay})");
            Line(sb, "Local IP", $"{a.IPv4} / {a.SubnetDisplay}");
            Line(sb, "Address assignment", a.IsDhcp switch { true => "DHCP (automatic)", false => "Static", _ => "Unknown" });
            Line(sb, "Gateway", a.PrimaryGateway?.ToString() ?? "(none)");
            Line(sb, "DNS", a.DnsServers.Count == 0 ? "(none)" : string.Join(", ", a.DnsServers.Select(d => hideSensitive && IsGlobalIPv6(d) ? "(IPv6 hidden)" : d.ToString())));
            Line(sb, "MAC", hideSensitive ? "(hidden)" : a.MacAddress);
            Line(sb, "IPv6 (global)", a.GlobalIPv6.Count == 0 ? "None" : hideSensitive ? "Present (hidden)" : string.Join(", ", a.GlobalIPv6));
        }
        Line(sb, "Public IP", state.PublicIp?.Address is { } pub ? $"{Ip(pub)} (via {state.PublicIp.Source})" : "Not retrieved");
        Line(sb, "NAT", state.Nat is null ? "Not assessed" : state.Nat.Summary);
        Line(sb, "UPnP", state.UpnpGateway is null ? "Not available" : $"{state.UpnpGateway.FriendlyName}, router WAN IP {Ip(state.RouterWanAddress)}, {state.UpnpMappings.Count} mapping(s)");
        sb.AppendLine();

        if (state.Pings.Count > 0)
        {
            Section(sb, "Connection quality");
            foreach (var ping in state.Pings)
                sb.AppendLine(ping.Describe());
            sb.AppendLine();
        }

        if (state.System is { } sys)
        {
            Section(sb, "System");
            Line(sb, "OS", sys.OperatingSystem);
            Line(sb, "Memory", $"{SystemSnapshot.FormatGigabytes(sys.UsedMemoryBytes)} of {SystemSnapshot.FormatGigabytes(sys.TotalMemoryBytes)} used ({sys.MemoryUsagePercent:0}%)");
            sb.AppendLine();
        }

        var problems = state.Log.Where(e => e.Level is LogLevel.Warning or LogLevel.Error).TakeLast(15).ToArray();
        if (problems.Length > 0)
        {
            Section(sb, "Recent warnings and errors");
            foreach (var entry in problems)
                sb.AppendLine(entry.ToString());
        }

        string report = sb.ToString().TrimEnd() + Environment.NewLine;
        return hideSensitive ? MaskAddresses(report, state) : report;
    }

    /// <summary>
    /// Final pass over the finished text, so an address that identifies the user can't slip through
    /// in a summary line or log message. Covers the public IP, the router's WAN IP and, when the PC
    /// is connected directly, its own address and gateway.
    /// </summary>
    private static string MaskAddresses(string report, DiagnosticState state)
    {
        IEnumerable<IPAddress?> known = [state.PublicIp?.Address, state.RouterWanAddress, state.Adapter?.IPv4, .. state.Adapter?.Gateways ?? []];
        foreach (var address in known.OfType<IPAddress>().Where(IpMath.IsPubliclyRoutable).Distinct())
            report = Regex.Replace(report, $@"(?<![\d.]){Regex.Escape(address.ToString())}(?!\.?\d)", IpMath.Redact(address));
        foreach (var address in state.Adapter?.GlobalIPv6 ?? [])
            report = report.Replace(address.ToString(), "(IPv6 hidden)", StringComparison.OrdinalIgnoreCase);
        return report;
    }

    private static bool IsGlobalIPv6(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetworkV6 && !address.IsIPv6LinkLocal && !address.IsIPv6UniqueLocal && !address.IsIPv6SiteLocal;

    /// <summary>Short, plain-language conclusions, most important first.</summary>
    public static IReadOnlyList<string> Summarize(DiagnosticState state)
    {
        var lines = new List<string>();
        if (state.Nat?.BlocksPortForwarding == true)
            lines.Add($"{state.Nat.Summary}: router port forwarding alone won't make the server reachable.");

        var results = state.PortResults.Values.ToArray();
        if (results.Length > 0)
        {
            int ok = results.Count(r => r.Status == RowStatus.Accessible);
            int failed = results.Count(r => r.Status is RowStatus.Unreachable or RowStatus.Partial);
            lines.Add($"{ok} of {results.Length} tested port row(s) reachable from the internet" + (failed > 0 ? $", {failed} not reachable." : "."));
        }
        else
        {
            lines.Add("Ports have not been tested yet.");
        }

        int blocked = state.Firewall.Values.Count(f => f.Verdict == FirewallVerdict.Blocked);
        int noRule = state.Firewall.Values.Count(f => FirewallEvaluator.NeedsRule(f.Verdict));
        if (blocked > 0) lines.Add($"Windows Firewall has block rules for {blocked} port row(s).");
        if (noRule > 0) lines.Add($"{noRule} port row(s) have no Windows Firewall allow rule.");

        foreach (var mapping in state.UpnpMappings)
            if (state.Adapter is { } adapter && mapping.InternalClient is { } client && !client.Equals(adapter.IPv4) &&
                state.Ports.Any(p => p.Port == mapping.ExternalPort && p.Protocol.HasFlag(mapping.Protocol)))
                lines.Add($"Router forwards {mapping.ExternalPort}/{mapping.Protocol.ToDisplay()} to {client}, not to this PC ({adapter.IPv4}).");

        if (state.Adapter?.IsDhcp == true)
            lines.Add("This PC gets its IP from DHCP; if it changes, port forwards pointing at the old IP stop working (use a DHCP reservation).");

        return lines;
    }

    private static void Section(StringBuilder sb, string title) => sb.AppendLine($"== {title} ==");
    private static void Line(StringBuilder sb, string label, string value) => sb.AppendLine($"{label + ":",-20} {value}");
}

using System.Diagnostics;
using System.Text;
using NetworkDiagnostics.Core.Models;

namespace NetworkDiagnostics.Core.Services;

public enum FirewallVerdict
{
    Unknown,
    FirewallOff,
    Allowed,
    /// <summary>A rule allows the port, but only for a specific other program (e.g. the game server), not the test listener.</summary>
    AllowedForOtherProgram,
    NoMatchingRule,
    Blocked,
}

public sealed record FirewallRule(
    string Name,
    bool Enabled,
    bool Inbound,
    bool Allow,
    int Protocol,
    string LocalPorts,
    string? ApplicationName,
    int Profiles);

/// <summary>Everything needed to evaluate inbound rules offline: which profiles are active, whether they're on, and the rules.</summary>
public sealed record FirewallSnapshot(int ActiveProfiles, bool EnabledOnActiveProfile, IReadOnlyList<FirewallRule> Rules);

public sealed record FirewallCheck(FirewallVerdict Verdict, IReadOnlyList<string> RuleNames)
{
    public string Describe() => Verdict switch
    {
        FirewallVerdict.FirewallOff => "Firewall off",
        FirewallVerdict.Allowed => "Allowed",
        FirewallVerdict.AllowedForOtherProgram => "Program rule only",
        FirewallVerdict.NoMatchingRule => "No allow rule",
        FirewallVerdict.Blocked => "Blocked",
        _ => "Unknown",
    };
}

public interface IFirewallInspector
{
    /// <summary>Reads the current Windows Firewall policy; returns null if it can't be read.</summary>
    FirewallSnapshot? TryGetSnapshot();
}

/// <summary>Reads Windows Defender Firewall settings through the HNetCfg.FwPolicy2 COM object (no admin rights needed to read).</summary>
public sealed class WindowsFirewallInspector : IFirewallInspector
{
    public FirewallSnapshot? TryGetSnapshot()
    {
        try
        {
            Type? type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type is null) return null;
            dynamic policy = Activator.CreateInstance(type)!;
            int active = policy.CurrentProfileTypes;

            bool enabled = false;
            foreach (int profile in new[] { FirewallEvaluator.ProfileDomain, FirewallEvaluator.ProfilePrivate, FirewallEvaluator.ProfilePublic })
                if ((active & profile) != 0 && (bool)policy.FirewallEnabled[profile])
                    enabled = true;

            var rules = new List<FirewallRule>();
            foreach (dynamic rule in policy.Rules)
            {
                // Outbound and disabled rules never matter for inbound reachability; skip reading their other properties.
                if ((int)rule.Direction != 1 || !(bool)rule.Enabled) continue;
                rules.Add(new FirewallRule(
                    Name: (string?)rule.Name ?? "",
                    Enabled: true,
                    Inbound: true,
                    Allow: (int)rule.Action == 1,
                    Protocol: (int)rule.Protocol,
                    LocalPorts: (string?)rule.LocalPorts ?? "*",
                    ApplicationName: (string?)rule.ApplicationName,
                    Profiles: (int)rule.Profiles));
            }
            return new FirewallSnapshot(active, enabled, rules);
        }
        catch (Exception)
        {
            // Third-party firewalls can replace or lock down this API. Report "unknown" rather than guessing.
            return null;
        }
    }
}

/// <summary>Pure evaluation of inbound firewall rules for a port, mirroring Windows Firewall precedence (block beats allow).</summary>
public static class FirewallEvaluator
{
    public const int ProfileDomain = 1;
    public const int ProfilePrivate = 2;
    public const int ProfilePublic = 4;
    public const int ProtocolTcp = 6;
    public const int ProtocolUdp = 17;
    public const int ProtocolAny = 256;

    public static FirewallCheck Evaluate(FirewallSnapshot? snapshot, int port, PortProtocol protocol, string? testerExecutablePath)
    {
        if (snapshot is null) return new FirewallCheck(FirewallVerdict.Unknown, []);
        if (!snapshot.EnabledOnActiveProfile) return new FirewallCheck(FirewallVerdict.FirewallOff, []);

        var relevant = snapshot.Rules
            .Where(r => r.Enabled && r.Inbound && (r.Profiles & snapshot.ActiveProfiles) != 0)
            .Where(r => ProtocolMatches(r.Protocol, protocol) && LocalPortsMatch(r.LocalPorts, port))
            .ToArray();

        bool AppliesToTester(FirewallRule r) =>
            string.IsNullOrWhiteSpace(r.ApplicationName) || SamePath(r.ApplicationName, testerExecutablePath);

        var blocks = relevant.Where(r => !r.Allow && AppliesToTester(r)).Select(r => r.Name).Distinct().ToArray();
        if (blocks.Length > 0) return new FirewallCheck(FirewallVerdict.Blocked, blocks);

        var allows = relevant.Where(r => r.Allow && AppliesToTester(r)).Select(r => r.Name).Distinct().ToArray();
        if (allows.Length > 0) return new FirewallCheck(FirewallVerdict.Allowed, allows);

        // Program-specific allow rules with an explicit port list are the useful hint here;
        // "any port" rules for unrelated programs (browsers, chat apps) would just be noise.
        var programOnly = relevant.Where(r => r.Allow && !AppliesToTester(r) && r.LocalPorts.Trim() != "*")
            .Select(r => r.Name).Distinct().ToArray();
        if (programOnly.Length > 0) return new FirewallCheck(FirewallVerdict.AllowedForOtherProgram, programOnly);

        return new FirewallCheck(FirewallVerdict.NoMatchingRule, []);
    }

    /// <summary>Combines per-protocol checks for a UDP/TCP row into the least favorable result.</summary>
    public static FirewallCheck EvaluateRow(FirewallSnapshot? snapshot, PortDefinition definition, string? testerExecutablePath)
    {
        var checks = definition.Protocol.Individual()
            .Select(p => Evaluate(snapshot, definition.Port, p, testerExecutablePath))
            .ToArray();
        if (checks.Length == 0) return new FirewallCheck(FirewallVerdict.Unknown, []);
        var worst = checks.OrderByDescending(c => Severity(c.Verdict)).First();
        return new FirewallCheck(worst.Verdict, checks.SelectMany(c => c.RuleNames).Distinct().ToArray());
    }

    internal static bool SamePath(string? rulePath, string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(rulePath) || string.IsNullOrWhiteSpace(executablePath)) return false;
        try
        {
            return string.Equals(
                Path.GetFullPath(Environment.ExpandEnvironmentVariables(rulePath)),
                Path.GetFullPath(executablePath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static bool NeedsRule(FirewallVerdict verdict) =>
        verdict is FirewallVerdict.NoMatchingRule or FirewallVerdict.AllowedForOtherProgram;

    private static int Severity(FirewallVerdict verdict) => verdict switch
    {
        FirewallVerdict.FirewallOff => 0,
        FirewallVerdict.Allowed => 1,
        FirewallVerdict.Unknown => 2,
        FirewallVerdict.AllowedForOtherProgram => 3,
        FirewallVerdict.NoMatchingRule => 4,
        FirewallVerdict.Blocked => 5,
        _ => 2,
    };

    public static bool ProtocolMatches(int ruleProtocol, PortProtocol protocol) =>
        ruleProtocol == ProtocolAny ||
        (ruleProtocol == ProtocolTcp && protocol == PortProtocol.Tcp) ||
        (ruleProtocol == ProtocolUdp && protocol == PortProtocol.Udp);

    /// <summary>Matches a firewall LocalPorts string such as "*", "7777", "7777-7779,27015".</summary>
    public static bool LocalPortsMatch(string? localPorts, int port)
    {
        if (string.IsNullOrWhiteSpace(localPorts)) return true;
        foreach (string raw in localPorts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw == "*") return true;
            int dash = raw.IndexOf('-');
            if (dash > 0)
            {
                if (int.TryParse(raw[..dash], out int low) && int.TryParse(raw[(dash + 1)..], out int high) && port >= low && port <= high)
                    return true;
            }
            else if (int.TryParse(raw, out int single) && single == port)
            {
                return true;
            }
            // Keywords such as "RPC" or "Teredo" never match an ordinary game port.
        }
        return false;
    }
}

/// <summary>
/// Adds inbound allow rules by running netsh elevated, so the app itself never
/// needs to run as administrator. Builds one command for all rules (one UAC prompt).
/// </summary>
public static class FirewallRuleCommandBuilder
{
    public const string RulePrefix = "Network Diagnostics";

    public static string RuleName(PortDefinition definition, PortProtocol protocol) =>
        $"{RulePrefix} - {Sanitize(definition.Name)} {definition.Port} {protocol.ToDisplay()}";

    /// <summary>Arguments for cmd.exe /c that add one rule per row and protocol.</summary>
    public static string BuildCmdArguments(IEnumerable<PortDefinition> definitions)
    {
        var commands = new List<string>();
        foreach (var definition in definitions.Where(d => d.IsValid))
            foreach (var protocol in definition.Protocol.Individual())
                commands.Add($"netsh advfirewall firewall add rule name=\"{RuleName(definition, protocol)}\" dir=in action=allow " +
                             $"protocol={protocol.ToDisplay()} localport={definition.Port} profile=any");
        if (commands.Count == 0) throw new ArgumentException("No valid ports were given.", nameof(definitions));
        return "/c " + string.Join(" & ", commands);
    }

    /// <summary>
    /// Runs the commands elevated and waits. Returns false if the user cancelled UAC.
    /// Callers should re-read the firewall afterwards rather than trust the exit code.
    /// </summary>
    public static async Task<bool> RunElevatedAsync(IEnumerable<PortDefinition> definitions, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo("cmd.exe", BuildCmdArguments(definitions))
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        try
        {
            using var process = Process.Start(info);
            if (process is null) return false;
            await process.WaitForExitAsync(cancellationToken);
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return false; // ERROR_CANCELLED: the user declined the UAC prompt.
        }
    }

    /// <summary>Rule names come from user-editable row names and end up on a cmd.exe command line: keep only safe characters.</summary>
    internal static string Sanitize(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (char c in name)
            if (char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '(' or ')')
                builder.Append(c);
        string result = builder.ToString().Trim();
        return result.Length == 0 ? "Port" : result.Length > 60 ? result[..60] : result;
    }
}

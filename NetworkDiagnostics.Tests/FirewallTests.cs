using NetworkDiagnostics.Core.Models;
using NetworkDiagnostics.Core.Services;

namespace NetworkDiagnostics.Tests;

public class FirewallTests
{
    private const string Tester = @"C:\Tools\NetworkDiagnostics.exe";
    private const int Private = FirewallEvaluator.ProfilePrivate;
    private const int All = 0x7FFFFFFF;

    private static FirewallRule Rule(string name, bool allow = true, int protocol = 17, string ports = "7777", string? app = null, int profiles = All) =>
        new(name, true, true, allow, protocol, ports, app, profiles);

    private static FirewallSnapshot Snapshot(params FirewallRule[] rules) => new(Private, true, rules);

    [Theory]
    [InlineData("*", 7777, true)]
    [InlineData("", 7777, true)]
    [InlineData("7777", 7777, true)]
    [InlineData("7777", 7778, false)]
    [InlineData("7000-8000", 7777, true)]
    [InlineData("27015,7777-7778", 7778, true)]
    [InlineData("27015, 25575", 7777, false)]
    [InlineData("RPC", 135, false)]
    public void Local_ports_matching(string ports, int port, bool expected) =>
        Assert.Equal(expected, FirewallEvaluator.LocalPortsMatch(ports, port));

    [Fact]
    public void Unknown_when_snapshot_missing() =>
        Assert.Equal(FirewallVerdict.Unknown, FirewallEvaluator.Evaluate(null, 7777, PortProtocol.Udp, Tester).Verdict);

    [Fact]
    public void Off_when_disabled_on_active_profile() =>
        Assert.Equal(FirewallVerdict.FirewallOff, FirewallEvaluator.Evaluate(new FirewallSnapshot(Private, false, []), 7777, PortProtocol.Udp, Tester).Verdict);

    [Fact]
    public void No_rule() =>
        Assert.Equal(FirewallVerdict.NoMatchingRule, FirewallEvaluator.Evaluate(Snapshot(), 7777, PortProtocol.Udp, Tester).Verdict);

    [Fact]
    public void Port_rule_allows()
    {
        var check = FirewallEvaluator.Evaluate(Snapshot(Rule("Conan UDP")), 7777, PortProtocol.Udp, Tester);
        Assert.Equal(FirewallVerdict.Allowed, check.Verdict);
        Assert.Equal(["Conan UDP"], check.RuleNames);
    }

    [Fact]
    public void Wrong_protocol_does_not_match() =>
        Assert.Equal(FirewallVerdict.NoMatchingRule, FirewallEvaluator.Evaluate(Snapshot(Rule("UDP only")), 7777, PortProtocol.Tcp, Tester).Verdict);

    [Fact]
    public void Any_protocol_matches() =>
        Assert.Equal(FirewallVerdict.Allowed, FirewallEvaluator.Evaluate(Snapshot(Rule("Any", protocol: 256)), 7777, PortProtocol.Tcp, Tester).Verdict);

    [Fact]
    public void Inactive_profile_is_ignored() =>
        Assert.Equal(FirewallVerdict.NoMatchingRule,
            FirewallEvaluator.Evaluate(Snapshot(Rule("Domain only", profiles: FirewallEvaluator.ProfileDomain)), 7777, PortProtocol.Udp, Tester).Verdict);

    [Fact]
    public void Block_beats_allow()
    {
        var check = FirewallEvaluator.Evaluate(Snapshot(Rule("Allow"), Rule("Block", allow: false)), 7777, PortProtocol.Udp, Tester);
        Assert.Equal(FirewallVerdict.Blocked, check.Verdict);
        Assert.Equal(["Block"], check.RuleNames);
    }

    [Fact]
    public void Block_rule_for_this_exe_on_any_port_is_detected() =>
        // Windows creates these when someone clicks "Cancel" on the firewall prompt.
        Assert.Equal(FirewallVerdict.Blocked,
            FirewallEvaluator.Evaluate(Snapshot(Rule("networkdiagnostics.exe", allow: false, protocol: 256, ports: "*", app: Tester)), 7777, PortProtocol.Udp, Tester).Verdict);

    [Fact]
    public void Program_rule_for_another_exe_is_reported_separately() =>
        Assert.Equal(FirewallVerdict.AllowedForOtherProgram,
            FirewallEvaluator.Evaluate(Snapshot(Rule("Conan server", app: @"D:\Conan\ConanSandboxServer.exe")), 7777, PortProtocol.Udp, Tester).Verdict);

    [Fact]
    public void Any_port_rules_for_unrelated_programs_are_ignored() =>
        Assert.Equal(FirewallVerdict.NoMatchingRule,
            FirewallEvaluator.Evaluate(Snapshot(Rule("Browser", protocol: 256, ports: "*", app: @"C:\browser.exe")), 7777, PortProtocol.Udp, Tester).Verdict);

    [Fact]
    public void Rule_for_this_exe_allows_with_environment_variables_expanded()
    {
        string exe = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot")!, "nd.exe");
        Assert.Equal(FirewallVerdict.Allowed,
            FirewallEvaluator.Evaluate(Snapshot(Rule("Mine", app: @"%SystemRoot%\nd.exe")), 7777, PortProtocol.Udp, exe).Verdict);
    }

    [Fact]
    public void Row_uses_the_least_favorable_protocol()
    {
        var row = new PortDefinition("Game", 7777, PortProtocol.Both);
        Assert.Equal(FirewallVerdict.NoMatchingRule, FirewallEvaluator.EvaluateRow(Snapshot(Rule("UDP only")), row, Tester).Verdict);
    }

    [Fact]
    public void Netsh_command_adds_one_rule_per_protocol()
    {
        string args = FirewallRuleCommandBuilder.BuildCmdArguments([new PortDefinition("Game Client Port", 7777, PortProtocol.Both)]);
        Assert.StartsWith("/c netsh advfirewall firewall add rule name=\"Network Diagnostics - Game Client Port 7777 UDP\"", args);
        Assert.Contains("protocol=TCP localport=7777", args);
        Assert.Contains(" & netsh", args);
    }

    [Fact]
    public void Netsh_command_skips_invalid_rows_and_requires_at_least_one() =>
        Assert.Throws<ArgumentException>(() => FirewallRuleCommandBuilder.BuildCmdArguments([new PortDefinition("Bad", 0, PortProtocol.Udp)]));

    [Theory]
    [InlineData("Game\" & del C:\\ & \"", "Game  del C")]
    [InlineData("RCON | calc", "RCON  calc")]
    [InlineData("%PATH%^", "PATH")]
    [InlineData("\"\"", "Port")]
    public void Rule_names_cannot_inject_commands(string name, string expected) =>
        Assert.Equal(expected, FirewallRuleCommandBuilder.Sanitize(name));
}

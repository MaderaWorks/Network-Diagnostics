using System.Diagnostics;
using System.Net;
using NetworkDiagnostics.Core.Models;
using NetworkDiagnostics.Core.Reporting;
using NetworkDiagnostics.Core.Services;
using NetworkDiagnostics.Core.Settings;
using NetworkDiagnostics.Ui;
using NetworkDiagnostics.Ui.Controls;

namespace NetworkDiagnostics;

/// <summary>
/// Composes the cards and coordinates the services. All network and OS work lives
/// in NetworkDiagnostics.Core; the cards are views. This class only connects them
/// and holds the current state used for the report.
/// </summary>
public sealed class MainForm : Form
{
    private readonly AppServices services;
    private readonly AppSettings settings;

    private readonly PortsCard portsCard = new();
    private readonly NetworkCard networkCard = new();
    private readonly QualityCard qualityCard = new();
    private readonly SystemCard systemCard = new();
    private readonly LogCard logCard;
    private readonly StatusBadge badge = new() { Anchor = AnchorStyles.Right };
    private readonly Button refreshButton = Theme.SecondaryButton("↻  Refresh");
    private readonly Button copyReportButton = Theme.SecondaryButton("Copy Report");
    private readonly CheckBox hideSensitive = new() { Text = "Hide IPs in report", AutoSize = true, Anchor = AnchorStyles.Right, ForeColor = Theme.Muted, Margin = new Padding(0, 0, 10, 0) };
    private readonly SplitContainer split = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 8, BackColor = Theme.Background };

    // Current state (UI thread only).
    private IReadOnlyList<AdapterInfo> adapters = [];
    private FirewallSnapshot? firewall;
    private bool firewallLoaded;
    private PublicIpResult? publicIp;
    private UpnpGateway? upnpGateway;
    private IPAddress? routerWan;
    private IReadOnlyList<UpnpMapping> upnpMappings = [];
    private NatAssessment? nat;
    private PingStats? gatewayPing, internetPing;
    private SystemSnapshot? system;
    private Dictionary<int, PortRowResult> results = new();
    private readonly Dictionary<int, FirewallCheck> firewallChecks = new();
    private readonly Dictionary<int, string> owners = new();
    private bool refreshing, testing, pinging;

    internal MainForm(AppServices services)
    {
        this.services = services;
        settings = services.Settings.Load();
        logCard = new LogCard(services.Log);

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"Network Diagnostics {AppInfo.Version}";
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath) ?? Icon; } catch { /* keep default icon */ }
        Font = Theme.Base;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        MinimumSize = new Size(1060, 760);
        Size = new Size(Math.Max(settings.WindowWidth ?? 1220, 1060), Math.Max(settings.WindowHeight ?? 900, 760));
        StartPosition = FormStartPosition.CenterScreen;
        if (settings.WindowMaximized) WindowState = FormWindowState.Maximized;

        BuildLayout();
        WireEvents();
        portsCard.LoadPorts(settings.ToPortDefinitions());
        hideSensitive.Checked = settings.HideSensitiveInReport;
        ResumeLayout(true);

        services.Log.Info($"Network Diagnostics {AppInfo.Version} started.");
        Shown += async (_, _) =>
        {
            SetInitialSplitter();
            await RunSafelyAsync(RefreshAllAsync);
        };
    }

    // ---------------- Layout ----------------

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(12, 10, 12, 10), BackColor = Theme.Background };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, AutoSize = true, Padding = new Padding(6, 0, 6, 6) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var titles = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        titles.Controls.Add(new Label { Text = "Network Diagnostics", AutoSize = true, Font = Theme.Title, ForeColor = Theme.Text, Margin = new Padding(0) });
        titles.Controls.Add(new Label { Text = "Check whether your game server is reachable from the internet, and find out why if it isn't.", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(2, 0, 0, 0) });
        header.Controls.Add(titles, 0, 0);
        header.Controls.Add(badge, 1, 0);
        header.Controls.Add(hideSensitive, 2, 0);
        copyReportButton.Anchor = refreshButton.Anchor = AnchorStyles.Right;
        refreshButton.Margin = new Padding(0);
        refreshButton.MinimumSize = copyReportButton.MinimumSize = new Size(110, 32);
        header.Controls.Add(copyReportButton, 3, 0);
        header.Controls.Add(refreshButton, 4, 0);
        root.Controls.Add(header, 0, 0);

        var tips = new ToolTip();
        tips.SetToolTip(copyReportButton, "Copies a plain-text summary of everything on this screen, ready to paste into a support chat.");
        tips.SetToolTip(hideSensitive, "Masks your public IP, IPv6 and MAC addresses in the copied report. Use it when posting publicly.");
        tips.SetToolTip(refreshButton, "Re-reads adapters, public IP, firewall rules, router UPnP and system information.");

        root.Controls.Add(split, 0, 1);

        var top = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = Theme.Background, Margin = new Padding(0) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        top.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        // Auto-size: SystemCard reports the height it needs, which grows with display scaling.
        top.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        split.Panel1.Controls.Add(top);

        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0), BackColor = Theme.Background };
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 158));
        right.Controls.Add(networkCard, 0, 0);
        right.Controls.Add(qualityCard, 0, 1);

        top.Controls.Add(portsCard, 0, 0);
        top.Controls.Add(right, 1, 0);
        top.Controls.Add(systemCard, 0, 1);
        top.SetColumnSpan(systemCard, 2);

        split.Panel2.Controls.Add(logCard);
    }

    private void SetInitialSplitter()
    {
        // Configure after the first layout pass; SplitContainer rejects sizes larger than its client area.
        int available = split.ClientSize.Height - split.SplitterWidth;
        if (available <= 0) return;
        int logHeight = Math.Clamp(available / 4, 140, 260);
        split.Panel1MinSize = 0;
        split.Panel2MinSize = 0;
        split.SplitterDistance = Math.Max(0, available - logHeight);
        split.Panel1MinSize = Math.Min(480, Math.Max(0, available - 100));
        split.Panel2MinSize = Math.Min(100, Math.Max(0, available - split.Panel1MinSize));
    }

    private void WireEvents()
    {
        refreshButton.Click += async (_, _) => await RunSafelyAsync(RefreshAllAsync);
        copyReportButton.Click += (_, _) => CopyReport();
        hideSensitive.CheckedChanged += (_, _) => { settings.HideSensitiveInReport = hideSensitive.Checked; SaveSettings(); };

        portsCard.TestAllClicked += async (_, _) => await RunSafelyAsync(() => RunTestsAsync(null));
        portsCard.TestRowClicked += async (_, index) => await RunSafelyAsync(() => RunTestsAsync([index]));
        portsCard.AddFirewallRulesClicked += async (_, _) => await RunSafelyAsync(AddFirewallRulesAsync);
        portsCard.UpnpAddClicked += async (_, _) => await RunSafelyAsync(AddUpnpMappingsAsync);
        portsCard.UpnpRemoveClicked += async (_, _) => await RunSafelyAsync(RemoveUpnpMappingsAsync);
        portsCard.UpnpListClicked += async (_, _) => await RunSafelyAsync(ListUpnpMappingsAsync);
        portsCard.PortsChanged += (_, _) => OnPortsChanged();
        portsCard.AdapterChanged += async (_, _) =>
        {
            settings.AdapterId = portsCard.SelectedAdapter?.Id;
            SaveSettings();
            results.Clear();
            await RunSafelyAsync(RefreshAllAsync);
        };

        networkCard.OpenRouterClicked += (_, _) => OpenRouterPage();
        networkCard.CopyCompleted += (_, text) => services.Log.Info($"Copied {text} to the clipboard.");
        qualityCard.PingClicked += async (_, _) => await RunSafelyAsync(RunPingAsync);
        qualityCard.SpeedTestClicked += (_, _) => OpenUrl("https://www.speedtest.net/", "Ookla Speedtest");

        FormClosing += (_, _) =>
        {
            settings.WindowMaximized = WindowState == FormWindowState.Maximized;
            if (WindowState == FormWindowState.Normal)
            {
                settings.WindowWidth = Width;
                settings.WindowHeight = Height;
            }
            SaveSettings();
        };
    }

    // ---------------- Refresh ----------------

    private async Task RefreshAllAsync()
    {
        if (refreshing || testing) return;
        refreshing = true;
        UpdateBusyState();
        try
        {
            adapters = services.Adapters.GetActiveAdapters();
            portsCard.SetAdapters(adapters, settings.AdapterId);
            var adapter = portsCard.SelectedAdapter;
            networkCard.ShowAdapter(adapter);
            systemCard.ShowAdapter(adapter);
            system = services.SystemInfo.Get();
            systemCard.ShowSystem(system);
            if (adapter is null)
                services.Log.Error("No active network adapter with an IPv4 address was found. Check that you're connected, then click Refresh.");
            else
                services.Log.Info($"Using adapter {adapter.Name} ({adapter.IPv4}, {adapter.KindDisplay}).");
            UpdatePortInsights();

            var publicTask = RefreshPublicIpAsync();
            var firewallTask = RefreshFirewallAsync();
            var upnpTask = adapter is null ? Task.CompletedTask : RefreshUpnpAsync(adapter);
            var pingTask = adapter is null ? Task.CompletedTask : RunPingAsync();
            await Task.WhenAll(publicTask, firewallTask, upnpTask);

            nat = adapter is null ? null : NatAnalyzer.Assess(adapter.IPv4, publicIp?.Address, routerWan);
            networkCard.ShowNat(nat);
            if (nat?.BlocksPortForwarding == true) services.Log.Error($"{nat.Summary}: {nat.Detail}");
            else if (nat is not null) services.Log.Info($"NAT: {nat.Summary}.");
            if (adapter?.IsDhcp == true)
                services.Log.Info("This PC's IP comes from DHCP. Reserve it in your router so port forwards keep pointing at this PC.");

            await pingTask;
        }
        finally
        {
            refreshing = false;
            UpdateBusyState();
        }
    }

    private async Task RefreshPublicIpAsync()
    {
        networkCard.ShowPublicIp("Looking up…");
        publicIp = await services.PublicIp.GetAsync(CancellationToken.None);
        if (publicIp.Address is { } address)
        {
            networkCard.ShowPublicIp(address.ToString(), $"Reported by {publicIp.Source}");
            if (publicIp.Errors.Count > 0)
                services.Log.Warning($"Public IP came from the fallback source {publicIp.Source} ({string.Join("; ", publicIp.Errors)}).");
        }
        else
        {
            networkCard.ShowPublicIp("Unable to retrieve");
            services.Log.Error($"Public IP lookup failed: {string.Join("; ", publicIp.Errors)}. Check your internet connection.");
        }
    }

    private async Task RefreshFirewallAsync()
    {
        firewall = await Task.Run(services.Firewall.TryGetSnapshot);
        firewallLoaded = true;
        if (firewall is null) services.Log.Warning("Windows Firewall rules couldn't be read. A third-party firewall may be managing this PC.");
        else if (!firewall.EnabledOnActiveProfile) services.Log.Info("Windows Firewall is off for the active network profile.");
        UpdatePortInsights();
    }

    private async Task RefreshUpnpAsync(AdapterInfo adapter)
    {
        networkCard.ShowUpnpChecking();
        upnpGateway = null;
        routerWan = null;
        upnpMappings = [];
        try
        {
            upnpGateway = await services.Upnp.DiscoverAsync(adapter.IPv4, CancellationToken.None);
            if (upnpGateway is not null)
            {
                try { routerWan = await services.Upnp.GetExternalIpAsync(upnpGateway, CancellationToken.None); }
                catch (Exception ex) when (ex is UpnpException or HttpRequestException or OperationCanceledException)
                {
                    services.Log.Warning($"Router answered UPnP but didn't report its WAN address: {ex.Message}");
                }
                try { upnpMappings = await services.Upnp.GetMappingsAsync(upnpGateway, CancellationToken.None); }
                catch (Exception ex) when (ex is UpnpException or HttpRequestException or OperationCanceledException) { }
            }
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or HttpRequestException)
        {
            services.Log.Warning($"UPnP discovery failed: {ex.Message}");
        }

        networkCard.ShowUpnp(upnpGateway, routerWan, upnpMappings.Count);
        portsCard.SetUpnpAvailable(upnpGateway is not null);
        if (upnpGateway is null)
        {
            services.Log.Info("Router didn't answer UPnP. Forward ports manually in your router's settings.");
            return;
        }
        services.Log.Info($"Router UPnP: {upnpGateway.FriendlyName}, WAN IP {routerWan?.ToString() ?? "unknown"}, {upnpMappings.Count} existing forward(s).");
        WarnAboutMisdirectedForwards(adapter);
    }

    /// <summary>A forward to another PC is a classic cause of "it worked yesterday" (DHCP gave this PC a new address).</summary>
    private void WarnAboutMisdirectedForwards(AdapterInfo adapter)
    {
        var ports = portsCard.GetPorts();
        foreach (var mapping in upnpMappings)
        {
            if (mapping.InternalClient is null || mapping.InternalClient.Equals(adapter.IPv4)) continue;
            var row = ports.FirstOrDefault(p => p.Port == mapping.ExternalPort && p.Protocol.HasFlag(mapping.Protocol));
            if (row is not null)
                services.Log.Error($"Your router forwards {mapping.ExternalPort}/{mapping.Protocol.ToDisplay()} to {mapping.InternalClient}, " +
                                   $"but this PC is {adapter.IPv4}. {row.Name} traffic is going to the wrong computer.");
        }
    }

    /// <summary>Recomputes the "In use by" and "Firewall" columns. Cheap: no network access.</summary>
    private void UpdatePortInsights()
    {
        var adapter = portsCard.SelectedAdapter;
        var ports = portsCard.GetPorts();
        owners.Clear();
        firewallChecks.Clear();
        for (int i = 0; i < ports.Count; i++)
        {
            var port = ports[i];
            string? owner = null;
            if (port.IsValid && adapter is not null)
            {
                var conflicts = services.PortOwners.FindConflicts(adapter.IPv4, port.Port, port.Protocol);
                if (conflicts.Count > 0) owner = string.Join(", ", conflicts.Select(c => c.ProcessName).Distinct());
            }
            if (owner is not null) owners[i] = owner;
            portsCard.SetOwner(i, owner);

            if (!firewallLoaded) continue;
            var check = port.IsValid ? FirewallEvaluator.EvaluateRow(firewall, port, AppInfo.ExecutablePath) : new FirewallCheck(FirewallVerdict.Unknown, []);
            firewallChecks[i] = check;
            portsCard.SetFirewall(i, check);
        }
    }

    private void OnPortsChanged()
    {
        // Rows can be removed or re-ordered: keep results only for rows whose port and protocol still match.
        var ports = portsCard.GetPorts();
        var kept = new Dictionary<int, PortRowResult>();
        for (int i = 0; i < ports.Count; i++)
        {
            var match = results.Values.FirstOrDefault(r => r.Definition.Port == ports[i].Port && r.Definition.Protocol == ports[i].Protocol);
            if (match is not null) kept[i] = match with { Index = i, Definition = ports[i] };
        }
        results = kept;
        settings.PresetName = portsCard.SelectedPresetName;
        settings.WithPorts(ports);
        SaveSettings();
        UpdatePortInsights();
        UpdateBusyState();
    }

    // ---------------- Port tests ----------------

    private async Task RunTestsAsync(IReadOnlyList<int>? indexes)
    {
        if (testing || refreshing) return;
        var adapter = portsCard.SelectedAdapter;
        if (adapter is null)
        {
            services.Log.Error("Select an active network adapter before testing.");
            return;
        }

        var ports = portsCard.GetPorts();
        var rows = (indexes ?? Enumerable.Range(0, ports.Count)).Where(i => i < ports.Count).Select(i => (i, ports[i])).ToArray();
        if (rows.Length == 0) return;

        testing = true;
        UpdateBusyState();
        foreach (var (index, _) in rows)
        {
            results.Remove(index);
            portsCard.SetStatus(index, RowStatus.Testing, "Testing…");
        }

        var progress = new Progress<PortRowResult>(result =>
        {
            results[result.Index] = result;
            portsCard.SetStatus(result.Index, result.Status, result.Summary);
            portsCard.SetStatusTooltip(result.Index, string.Join(Environment.NewLine, result.Results.Select(r => $"{r.Protocol.ToDisplay()}: {r.Message}")));
            UpdateBusyState();
        });

        try
        {
            var coordinator = new PortCheckCoordinator(services.PortTester, services.PortOwners, services.Log);
            var finished = await coordinator.RunAsync(adapter.IPv4, rows, progress, CancellationToken.None);
            ExplainFailures(finished, adapter);
        }
        finally
        {
            testing = false;
            UpdatePortInsights();
            UpdateBusyState();
        }
    }

    /// <summary>Turns "not reachable" into the most likely cause, using what else we know.</summary>
    private void ExplainFailures(IReadOnlyList<PortRowResult> finished, AdapterInfo adapter)
    {
        var failed = finished.Where(r => r.Status is RowStatus.Unreachable or RowStatus.Partial).ToArray();
        if (failed.Length == 0)
        {
            if (finished.Count > 0 && finished.All(r => r.Status == RowStatus.Accessible))
                services.Log.Success("All tested ports are reachable from the internet. Players should be able to connect.");
            return;
        }

        if (nat?.BlocksPortForwarding == true)
        {
            services.Log.Error($"Most likely cause: {nat.Summary}. {nat.Detail}");
            return;
        }

        foreach (var row in failed)
        {
            firewallChecks.TryGetValue(row.Index, out var fw);
            string cause = fw?.Verdict switch
            {
                FirewallVerdict.Blocked => $"Windows Firewall rule(s) block it ({string.Join(", ", fw.RuleNames.Take(3))}). Disable them in Windows Defender Firewall > Advanced settings.",
                FirewallVerdict.NoMatchingRule => "Windows Firewall has no allow rule for it. Click \"Add Firewall Rules…\", then test again.",
                FirewallVerdict.AllowedForOtherProgram => "Windows Firewall only allows it for another program, so the test listener is blocked. Add a port rule to test.",
                _ => $"Check that your router forwards {row.Definition.Port}/{row.Definition.Protocol.ToDisplay()} to {adapter.IPv4}.",
            };
            services.Log.Warning($"Next step for {row.Definition.Name}: {cause}");
        }
    }

    // ---------------- Firewall and UPnP actions ----------------

    private async Task AddFirewallRulesAsync()
    {
        if (firewall is null)
        {
            services.Log.Warning("Windows Firewall rules couldn't be read, so rules can't be added from here.");
            return;
        }
        var ports = portsCard.GetPorts();
        var needed = Enumerable.Range(0, ports.Count)
            .Where(i => ports[i].IsValid && firewallChecks.TryGetValue(i, out var c) && FirewallEvaluator.NeedsRule(c.Verdict))
            .Select(i => ports[i]).ToArray();

        foreach (var (i, check) in firewallChecks.Where(kv => kv.Value.Verdict == FirewallVerdict.Blocked))
            services.Log.Warning($"{ports[i].Name}: blocked by {string.Join(", ", check.RuleNames)}. Block rules win over allow rules. Disable them in wf.msc.");

        if (needed.Length == 0)
        {
            services.Log.Info(firewall.EnabledOnActiveProfile ? "Every valid port already has a Windows Firewall allow rule." : "Windows Firewall is off; no rules are needed.");
            return;
        }

        string list = string.Join(Environment.NewLine, needed.SelectMany(d => d.Protocol.Individual().Select(p => "  • " + FirewallRuleCommandBuilder.RuleName(d, p))));
        var answer = MessageBox.Show(this,
            $"Add these inbound allow rules to Windows Firewall?{Environment.NewLine}{Environment.NewLine}{list}{Environment.NewLine}{Environment.NewLine}" +
            "Windows will ask for administrator approval.", "Add Firewall Rules", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (answer != DialogResult.OK) return;

        bool ran = await FirewallRuleCommandBuilder.RunElevatedAsync(needed, CancellationToken.None);
        if (!ran)
        {
            services.Log.Warning("Firewall rules were not added (administrator approval was declined).");
            return;
        }
        await RefreshFirewallAsync();
        int stillMissing = firewallChecks.Values.Count(c => FirewallEvaluator.NeedsRule(c.Verdict));
        if (stillMissing == 0) services.Log.Success($"Added {needed.Length} firewall rule set(s). Named \"{FirewallRuleCommandBuilder.RulePrefix} - …\" in Windows Firewall.");
        else services.Log.Warning($"{stillMissing} port row(s) still have no allow rule. Group policy may prevent local firewall rules.");
    }

    private async Task AddUpnpMappingsAsync()
    {
        var adapter = portsCard.SelectedAdapter;
        if (upnpGateway is null || adapter is null) return;
        var ports = portsCard.GetPorts().Where(p => p.IsValid).ToArray();
        if (ports.Length == 0) return;

        var answer = MessageBox.Show(this,
            $"Ask {upnpGateway.FriendlyName} to forward {ports.Length} port row(s) to this PC ({adapter.IPv4})?{Environment.NewLine}{Environment.NewLine}" +
            "Forwards stay until removed (Router UPnP ▾ > Remove) or the router restarts.",
            "Forward Ports with UPnP", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (answer != DialogResult.OK) return;

        int added = 0;
        foreach (var port in ports)
            foreach (var protocol in port.Protocol.Individual())
            {
                try
                {
                    await services.Upnp.AddMappingAsync(upnpGateway, port.Port, protocol, adapter.IPv4, $"{UpnpClient.MappingDescriptionPrefix} - {port.Name}", CancellationToken.None);
                    added++;
                }
                catch (Exception ex) when (ex is UpnpException or HttpRequestException or OperationCanceledException)
                {
                    services.Log.Error($"Router refused {port.Port}/{protocol.ToDisplay()}: {ex.Message}" +
                                       (ex is UpnpException { ErrorCode: 718 } ? " (another device already uses this port)." : ""));
                }
            }
        if (added > 0) services.Log.Success($"Router accepted {added} port forward(s). Test the ports to confirm.");
        await RefreshUpnpAsync(adapter);
    }

    private async Task RemoveUpnpMappingsAsync()
    {
        var adapter = portsCard.SelectedAdapter;
        if (upnpGateway is null || adapter is null) return;
        var ours = upnpMappings.Where(m => m.Description.StartsWith(UpnpClient.MappingDescriptionPrefix, StringComparison.Ordinal)
                                           && Equals(m.InternalClient, adapter.IPv4)).ToArray();
        if (ours.Length == 0)
        {
            services.Log.Info("No router forwards created by Network Diagnostics were found for this PC.");
            return;
        }
        int removed = 0;
        foreach (var mapping in ours)
        {
            try
            {
                await services.Upnp.DeleteMappingAsync(upnpGateway, mapping.ExternalPort, mapping.Protocol, CancellationToken.None);
                removed++;
            }
            catch (Exception ex) when (ex is UpnpException or HttpRequestException or OperationCanceledException)
            {
                services.Log.Error($"Couldn't remove {mapping.ExternalPort}/{mapping.Protocol.ToDisplay()}: {ex.Message}");
            }
        }
        services.Log.Success($"Removed {removed} router forward(s).");
        await RefreshUpnpAsync(adapter);
    }

    private async Task ListUpnpMappingsAsync()
    {
        var adapter = portsCard.SelectedAdapter;
        if (upnpGateway is null || adapter is null) return;
        await RefreshUpnpAsync(adapter);
        if (upnpMappings.Count == 0)
        {
            services.Log.Info("The router reports no UPnP port forwards. Manual forwards made in the router's settings aren't listed by UPnP.");
            return;
        }
        foreach (var m in upnpMappings)
            services.Log.Info($"Router forward: {m.ExternalPort}/{m.Protocol.ToDisplay()} → {m.InternalClient}:{m.InternalPort}" +
                              $"{(m.Enabled ? "" : " (disabled)")} \"{m.Description}\"" + (Equals(m.InternalClient, adapter.IPv4) ? "  ← this PC" : ""));
    }

    // ---------------- Ping, report and helpers ----------------

    private async Task RunPingAsync()
    {
        if (pinging) return;
        var adapter = portsCard.SelectedAdapter;
        if (adapter is null) return;
        pinging = true;
        qualityCard.Busy = true;
        try
        {
            async Task<PingStats?> PingGatewayAsync() => adapter.PrimaryGateway is { } gw
                ? await services.Ping.PingAsync(gw, "Router", 10, CancellationToken.None)
                : null;
            var gatewayTask = PingGatewayAsync();
            var internetTask = services.Ping.PingAsync(IPAddress.Parse("1.1.1.1"), "Internet", 10, CancellationToken.None);
            await Task.WhenAll((Task)gatewayTask, internetTask);
            gatewayPing = await gatewayTask;
            internetPing = await internetTask;
            foreach (var stats in new[] { gatewayPing, internetPing }.OfType<PingStats>())
                services.Log.Add(stats.Received == 0 || stats.LossPercent >= 5 ? Core.Logging.LogLevel.Warning : Core.Logging.LogLevel.Info, "Ping " + stats.Describe());
        }
        finally
        {
            pinging = false;
            qualityCard.Busy = false;
            qualityCard.ShowGateway(gatewayPing);
            qualityCard.ShowInternet(internetPing);
        }
    }

    private void CopyReport()
    {
        var ports = portsCard.GetPorts();
        var state = new DiagnosticState
        {
            AppVersion = AppInfo.Version,
            GeneratedAt = DateTime.Now,
            Adapter = portsCard.SelectedAdapter,
            PublicIp = publicIp,
            Nat = nat,
            UpnpGateway = upnpGateway,
            RouterWanAddress = routerWan,
            UpnpMappings = upnpMappings,
            Ports = ports,
            PortResults = results,
            Firewall = firewallChecks,
            PortOwners = owners,
            Pings = new[] { gatewayPing, internetPing }.OfType<PingStats>().ToArray(),
            System = system,
            Log = services.Log.Entries,
        };
        try
        {
            Clipboard.SetText(ReportBuilder.Build(state, hideSensitive.Checked));
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            services.Log.Warning("The clipboard is busy. Try again.");
            return;
        }
        services.Log.Info("Report copied to the clipboard" + (hideSensitive.Checked ? " (IPs and MAC hidden)." : "."));
        copyReportButton.Text = "Copied ✓";
        var timer = new System.Windows.Forms.Timer { Interval = 1500 };
        timer.Tick += (_, _) => { copyReportButton.Text = "Copy Report"; timer.Dispose(); };
        timer.Start();
    }

    private void UpdateBusyState()
    {
        portsCard.Busy = testing;
        refreshButton.Enabled = !refreshing && !testing;
        refreshButton.Text = refreshing ? "Refreshing…" : "↻  Refresh";

        if (testing) { badge.SetState("Testing ports…", Theme.Accent); return; }
        if (refreshing) { badge.SetState("Refreshing…", Theme.Accent); return; }

        if (results.Count > 0)
        {
            int bad = results.Values.Count(r => r.Status is RowStatus.Unreachable or RowStatus.Partial or RowStatus.Invalid);
            if (bad > 0) badge.SetState($"{bad} of {results.Count} not reachable", Theme.Danger);
            else if (results.Values.All(r => r.Status == RowStatus.Accessible)) badge.SetState("All tested ports reachable", Theme.Success);
            else badge.SetState("Some ports couldn't be tested", Theme.Warning);
            return;
        }
        if (nat?.BlocksPortForwarding == true) { badge.SetState(nat.Summary + " detected", Theme.Danger); return; }
        badge.SetState(portsCard.SelectedAdapter is null ? "No network" : "Ready to test", portsCard.SelectedAdapter is null ? Theme.Warning : Theme.Neutral);
    }

    private void OpenRouterPage()
    {
        if (portsCard.SelectedAdapter?.PrimaryGateway is { } gateway)
            OpenUrl($"http://{gateway}/", "the router's settings page");
    }

    private void OpenUrl(string url, string description)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            services.Log.Info($"Opened {description} in your browser.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            services.Log.Error($"Could not open {description}: {ex.Message}");
        }
    }

    private void SaveSettings()
    {
        try { services.Settings.Save(settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            services.Log.Warning($"Settings couldn't be saved: {ex.Message}");
        }
    }

    /// <summary>Keeps an unexpected failure in one action from taking down the app; it's logged instead.</summary>
    private async Task RunSafelyAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            services.Log.Error($"Unexpected error: {ex.Message}");
            Debug.WriteLine(ex);
        }
    }
}

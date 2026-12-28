using System.Net;
using NetworkDiagnostics.Core.Models;
using NetworkDiagnostics.Core.Services;
using NetworkDiagnostics.Ui.Controls;

namespace NetworkDiagnostics.Ui;

/// <summary>Addresses, gateway, NAT and UPnP details for the selected adapter.</summary>
internal sealed class NetworkCard : CardPanel
{
    private readonly Label publicIp = Theme.ValueLabel("Not retrieved");
    private readonly Label localIp = Theme.ValueLabel();
    private readonly Label gateway = Theme.ValueLabel();
    private readonly Label assignment = Theme.ValueLabel();
    private readonly Label dns = Theme.ValueLabel();
    private readonly Label mac = Theme.ValueLabel();
    private readonly Label ipv6 = Theme.ValueLabel();
    private readonly Label upnp = Theme.ValueLabel("Not checked");
    private readonly StatusBadge natBadge = new() { Margin = new Padding(0, 4, 0, 4), Anchor = AnchorStyles.Left };
    private readonly Label natDetail = new()
    {
        AutoSize = false, Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(0, 0, 0, 0),
    };
    private readonly ToolTip toolTip = new() { AutoPopDelay = 20000 };
    private readonly LinkLabel openRouter;

    public NetworkCard() : base("Network")
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, BackColor = Theme.Card };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Body.Controls.Add(grid);

        openRouter = Theme.Link("Open router", (_, _) => OpenRouterClicked?.Invoke(this, EventArgs.Empty));
        AddRow(grid, "Public IP", publicIp, Theme.Link("Copy", (_, _) => CopyText(publicIp.Text)));
        AddRow(grid, "Local IP", localIp, Theme.Link("Copy", (_, _) => CopyText(localIp.Tag as string ?? localIp.Text)));
        AddRow(grid, "Gateway", gateway, openRouter);
        AddRow(grid, "IP assignment", assignment, null);
        AddRow(grid, "DNS servers", dns, null);
        AddRow(grid, "MAC address", mac, null);
        AddRow(grid, "IPv6", ipv6, null);
        AddRow(grid, "Router UPnP", upnp, null);

        int natRow = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        grid.Controls.Add(Theme.MutedLabel("NAT type"), 0, natRow);
        grid.Controls.Add(natBadge, 1, natRow);
        grid.SetColumnSpan(natBadge, 2);

        int detailRow = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.Controls.Add(natDetail, 0, detailRow);
        grid.SetColumnSpan(natDetail, 3);

        natBadge.SetState("Not assessed", Theme.Neutral);
    }

    public event EventHandler? OpenRouterClicked;

    public void ShowAdapter(AdapterInfo? adapter)
    {
        if (adapter is null)
        {
            foreach (var label in new[] { localIp, gateway, assignment, dns, mac, ipv6 }) label.Text = "—";
            openRouter.Visible = false;
            return;
        }

        localIp.Text = $"{adapter.IPv4}  /{adapter.PrefixLength}";
        localIp.Tag = adapter.IPv4.ToString();
        toolTip.SetToolTip(localIp, $"Subnet mask {IpMath.PrefixToMask(adapter.PrefixLength)} · {adapter.Description} · link {adapter.LinkSpeedDisplay}");
        gateway.Text = adapter.PrimaryGateway?.ToString() ?? "None (this adapter has no internet route)";
        openRouter.Visible = adapter.PrimaryGateway is not null;
        dns.Text = adapter.DnsServers.Count == 0 ? "None" : string.Join(", ", adapter.DnsServers.Take(3));
        mac.Text = adapter.MacAddress;
        ipv6.Text = adapter.GlobalIPv6.Count == 0 ? "No global IPv6 address" : $"{adapter.GlobalIPv6[0]}" + (adapter.GlobalIPv6.Count > 1 ? $" (+{adapter.GlobalIPv6.Count - 1})" : "");

        switch (adapter.IsDhcp)
        {
            case true:
                assignment.Text = "DHCP (reserve it in your router)";
                assignment.ForeColor = Theme.Warning;
                toolTip.SetToolTip(assignment, "Port forwards point at a fixed local IP. If DHCP gives this PC a new address, forwarding silently stops working. " +
                                               "Create a DHCP reservation for this PC's MAC address in your router.");
                break;
            case false:
                assignment.Text = "Static";
                assignment.ForeColor = Theme.Success;
                toolTip.SetToolTip(assignment, "This PC uses a fixed IP address, so port forwards stay valid.");
                break;
            default:
                assignment.Text = "Unknown";
                assignment.ForeColor = Theme.Text;
                break;
        }
    }

    public void ShowPublicIp(string text, string? tooltip = null)
    {
        publicIp.Text = text;
        toolTip.SetToolTip(publicIp, tooltip ?? "");
    }

    public void ShowUpnp(UpnpGateway? gatewayInfo, IPAddress? wanAddress, int mappingCount, string? error = null)
    {
        if (gatewayInfo is null)
        {
            upnp.Text = error ?? "Not available";
            upnp.ForeColor = Theme.Muted;
            toolTip.SetToolTip(upnp, "The router did not answer UPnP discovery. That's fine: forward ports manually in the router's settings.");
            return;
        }
        upnp.Text = $"{gatewayInfo.FriendlyName} · WAN {wanAddress?.ToString() ?? "unknown"} · {mappingCount} forward(s)";
        upnp.ForeColor = Theme.Text;
        toolTip.SetToolTip(upnp, $"Control URL: {gatewayInfo.ControlUrl}");
    }

    public void ShowUpnpChecking()
    {
        upnp.Text = "Checking…";
        upnp.ForeColor = Theme.Muted;
    }

    public void ShowNat(NatAssessment? nat)
    {
        if (nat is null)
        {
            natBadge.SetState("Not assessed", Theme.Neutral);
            natDetail.Text = "";
            return;
        }
        Color color = nat.Kind switch
        {
            NatKind.DirectPublic or NatKind.SingleNat => Theme.Success,
            NatKind.DoubleNat or NatKind.CarrierGradeNat => Theme.Danger,
            _ => Theme.Neutral,
        };
        natBadge.SetState(nat.Summary, color);
        natDetail.Text = nat.Detail;
        toolTip.SetToolTip(natDetail, nat.Detail);
        toolTip.SetToolTip(natBadge, nat.Detail);
    }

    private static void AddRow(TableLayoutPanel grid, string label, Label value, Control? action)
    {
        int row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        grid.Controls.Add(Theme.MutedLabel(label), 0, row);
        grid.Controls.Add(value, 1, row);
        if (action is not null) grid.Controls.Add(action, 2, row);
    }

    private void CopyText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text == "—") return;
        try
        {
            Clipboard.SetText(text.Trim());
            CopyCompleted?.Invoke(this, text.Trim());
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // The clipboard can be briefly locked by another app; ignore.
        }
    }

    public event EventHandler<string>? CopyCompleted;
}

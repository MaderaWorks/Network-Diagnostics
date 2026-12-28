using NetworkDiagnostics.Core.Models;
using NetworkDiagnostics.Ui.Controls;

namespace NetworkDiagnostics.Ui;

/// <summary>Latency, jitter and packet loss to the router and the internet, plus a link to a full speed test.</summary>
internal sealed class QualityCard : CardPanel
{
    private readonly Label gatewayValue = Theme.ValueLabel("Not measured");
    private readonly Label internetValue = Theme.ValueLabel("Not measured");
    private readonly Button pingButton = Theme.SecondaryButton("Run Ping Test");
    private readonly Button speedButton = Theme.SecondaryButton("Speedtest.net ↗");

    public QualityCard() : base("Connection Quality")
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.Card };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.Controls.Add(Theme.MutedLabel("To router"), 0, 0);
        grid.Controls.Add(gatewayValue, 1, 0);
        grid.Controls.Add(Theme.MutedLabel("To internet"), 0, 1);
        grid.Controls.Add(internetValue, 1, 1);

        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Left | AnchorStyles.Bottom, Margin = new Padding(0, 6, 0, 0) };
        buttons.Controls.Add(pingButton);
        buttons.Controls.Add(speedButton);
        grid.Controls.Add(buttons, 0, 2);
        grid.SetColumnSpan(buttons, 2);
        Body.Controls.Add(grid);

        var tips = new ToolTip();
        tips.SetToolTip(pingButton, "Sends 10 pings each to your router and to 1.1.1.1 (Cloudflare) to measure latency, jitter and packet loss.");
        tips.SetToolTip(speedButton, "Opens Ookla Speedtest (speedtest.net) in your default browser to measure bandwidth.");
        pingButton.Click += (_, _) => PingClicked?.Invoke(this, EventArgs.Empty);
        speedButton.Click += (_, _) => SpeedTestClicked?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? PingClicked;
    public event EventHandler? SpeedTestClicked;

    public bool Busy
    {
        set
        {
            pingButton.Enabled = !value;
            pingButton.Text = value ? "Pinging…" : "Run Ping Test";
            if (value)
            {
                gatewayValue.Text = internetValue.Text = "Measuring…";
                gatewayValue.ForeColor = internetValue.ForeColor = Theme.Muted;
            }
        }
    }

    public void ShowGateway(PingStats? stats) => Show(gatewayValue, stats, goodMs: 10, okMs: 40);

    public void ShowInternet(PingStats? stats) => Show(internetValue, stats, goodMs: 50, okMs: 120);

    private static void Show(Label label, PingStats? stats, double goodMs, double okMs)
    {
        if (stats is null)
        {
            label.Text = "Not available";
            label.ForeColor = Theme.Muted;
            return;
        }
        if (stats.Received == 0)
        {
            label.Text = "No replies (blocked or offline)";
            label.ForeColor = Theme.Danger;
            return;
        }
        label.Text = $"{stats.AvgMs:0} ms avg · jitter {stats.JitterMs:0.#} ms · loss {stats.LossPercent:0}%";
        label.ForeColor = stats.LossPercent >= 5 || stats.AvgMs > okMs ? Theme.Danger
            : stats.LossPercent > 0 || stats.AvgMs > goodMs ? Theme.Warning
            : Theme.Success;
    }
}

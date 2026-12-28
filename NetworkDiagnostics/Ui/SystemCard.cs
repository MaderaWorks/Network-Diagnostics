using NetworkDiagnostics.Core.Models;
using NetworkDiagnostics.Ui.Controls;

namespace NetworkDiagnostics.Ui;

/// <summary>A compact row of system stats.</summary>
internal sealed class SystemCard : CardPanel
{
    private readonly Label os = Stat();
    private readonly Label connection = Stat();
    private readonly Label link = Stat();
    private readonly Label memory = Stat();
    private readonly ToolTip toolTip = new();
    private Label? firstCaption;

    public SystemCard() : base("System")
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, BackColor = Theme.Card };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        string[] captions = ["Operating system", "Connection type", "Link speed", "Memory in use"];
        Label[] values = [os, connection, link, memory];
        for (int i = 0; i < captions.Length; i++)
        {
            var caption = Theme.MutedLabel(captions[i]);
            caption.Font = Theme.Small;
            caption.Margin = new Padding(0);
            firstCaption ??= caption;
            grid.Controls.Add(caption, i, 0);
            grid.Controls.Add(values[i], i, 1);
        }
        Body.Controls.Add(grid);
    }

    /// <summary>
    /// The card needs room for its title strip, the caption row and the value row. The host lays this card out
    /// in an auto-sized row, so the height follows DPI scaling instead of a fixed pixel count that clipped the values.
    /// </summary>
    public override Size GetPreferredSize(Size proposedSize)
    {
        int captionHeight = firstCaption?.PreferredHeight ?? Font.Height;
        int valueHeight = os.PreferredHeight + 4;
        int height = Padding.Vertical + HeaderHeight + Body.Padding.Vertical + captionHeight + valueHeight;
        return new Size(proposedSize.Width, height);
    }

    public void ShowSystem(SystemSnapshot snapshot)
    {
        os.Text = snapshot.OperatingSystem;
        memory.Text = snapshot.TotalMemoryBytes == 0
            ? "Unavailable"
            : $"{SystemSnapshot.FormatGigabytes(snapshot.UsedMemoryBytes)} of {SystemSnapshot.FormatGigabytes(snapshot.TotalMemoryBytes)} ({snapshot.MemoryUsagePercent:0}%)";
    }

    public void ShowAdapter(AdapterInfo? adapter)
    {
        connection.Text = adapter?.KindDisplay ?? "Not connected";
        connection.ForeColor = adapter?.Kind == ConnectionKind.WiFi ? Theme.Warning : Theme.Text;
        toolTip.SetToolTip(connection, adapter?.Kind == ConnectionKind.WiFi
            ? "Wi-Fi works, but a wired Ethernet connection gives a game server lower latency and fewer dropouts."
            : "");
        link.Text = adapter?.LinkSpeedDisplay ?? "—";
    }

    private static Label Stat() => new()
    {
        Text = "—",
        AutoSize = false,
        AutoEllipsis = true,
        Dock = DockStyle.Fill,
        Font = Theme.StatValue,
        ForeColor = Theme.Text,
        Margin = new Padding(0, 0, 8, 0),
        TextAlign = ContentAlignment.TopLeft,
    };
}

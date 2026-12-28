using System.Drawing.Drawing2D;

namespace NetworkDiagnostics.Ui.Controls;

/// <summary>A white rounded card with a title, an optional actions area on the right of the title, and a body.</summary>
internal class CardPanel : Panel
{
    private readonly Label titleLabel;
    private readonly TableLayoutPanel header;

    public CardPanel(string title)
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Theme.Background;
        Padding = new Padding(4);
        Margin = new Padding(6);
        Dock = DockStyle.Fill;

        header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 36,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Card,
            Padding = new Padding(10, 4, 6, 0),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        titleLabel = new Label
        {
            Text = title,
            AutoSize = true,
            Font = Theme.CardTitle,
            ForeColor = Theme.Text,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0),
        };
        Actions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0),
            BackColor = Theme.Card,
        };
        header.Controls.Add(titleLabel, 0, 0);
        header.Controls.Add(Actions, 1, 0);

        Body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card, Padding = new Padding(10, 2, 10, 8) };

        // Docking order: the last-added control docks first, so the header claims the top edge.
        Controls.Add(Body);
        Controls.Add(header);
    }

    public Panel Body { get; }

    public FlowLayoutPanel Actions { get; }

    /// <summary>Height of the title strip, after DPI scaling.</summary>
    protected int HeaderHeight => header.Height;

    public string Title
    {
        get => titleLabel.Text;
        set => titleLabel.Text = value;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.RoundedRect(bounds, 8);
        using var fill = new SolidBrush(Theme.Card);
        using var pen = new Pen(Theme.Border);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
    }
}

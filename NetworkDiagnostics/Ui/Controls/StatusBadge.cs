using System.Drawing.Drawing2D;

namespace NetworkDiagnostics.Ui.Controls;

/// <summary>A rounded "pill" with a colored dot and text, used for the overall status and the NAT result.</summary>
internal sealed class StatusBadge : Control
{
    private Color color = Theme.Neutral;

    public StatusBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
        Font = Theme.Bold;
        Text = "Ready";
        Margin = new Padding(0, 0, 10, 0);
        UpdateSize();
    }

    public void SetState(string text, Color stateColor)
    {
        Text = text;
        color = stateColor;
        AccessibleName = $"Status: {text}";
        UpdateSize();
        Invalidate();
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        UpdateSize();
    }

    private void UpdateSize()
    {
        Size textSize = TextRenderer.MeasureText(Text, Font);
        Size = new Size(textSize.Width + 36, Math.Max(28, textSize.Height + 10));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Background);
        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Theme.RoundedRect(bounds, Height / 2 - 1))
        using (var fill = new SolidBrush(Theme.Tint(color)))
        using (var pen = new Pen(Color.FromArgb(70, color)))
        {
            e.Graphics.FillPath(fill, path);
            e.Graphics.DrawPath(pen, path);
        }
        int dot = 8;
        using (var brush = new SolidBrush(color))
            e.Graphics.FillEllipse(brush, 12, (Height - dot) / 2, dot, dot);
        var textBounds = new Rectangle(26, 0, Width - 30, Height);
        TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, Color.FromArgb(
            Math.Max(0, color.R - 30), Math.Max(0, color.G - 30), Math.Max(0, color.B - 30)),
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
    }
}

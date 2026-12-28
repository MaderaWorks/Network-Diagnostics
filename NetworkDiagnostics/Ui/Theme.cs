using System.Drawing.Drawing2D;
using NetworkDiagnostics.Core.Models;

namespace NetworkDiagnostics.Ui;

/// <summary>Shared colors, fonts and control factories so every card looks the same.</summary>
internal static class Theme
{
    public static readonly Color Background = Color.FromArgb(243, 245, 248);
    public static readonly Color Card = Color.White;
    public static readonly Color Border = Color.FromArgb(221, 226, 232);
    public static readonly Color Divider = Color.FromArgb(236, 239, 242);
    public static readonly Color Text = Color.FromArgb(28, 36, 46);
    public static readonly Color Muted = Color.FromArgb(100, 111, 124);
    public static readonly Color Accent = Color.FromArgb(37, 99, 235);
    public static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
    public static readonly Color AccentTint = Color.FromArgb(232, 240, 254);
    public static readonly Color Success = Color.FromArgb(22, 128, 61);
    public static readonly Color Danger = Color.FromArgb(196, 40, 40);
    public static readonly Color Warning = Color.FromArgb(178, 106, 0);
    public static readonly Color Neutral = Color.FromArgb(140, 147, 156);

    public static readonly Font Base = new("Segoe UI", 9F);
    public static readonly Font Small = new("Segoe UI", 8.25F);
    public static readonly Font Bold = new("Segoe UI", 9F, FontStyle.Bold);
    public static readonly Font CardTitle = new("Segoe UI Semibold", 10.5F);
    public static readonly Font Title = new("Segoe UI Semibold", 17F);
    public static readonly Font StatValue = new("Segoe UI Semibold", 10F);
    public static readonly Font Mono = new("Consolas", 9F);

    public static Color ForStatus(RowStatus status) => status switch
    {
        RowStatus.Accessible => Success,
        RowStatus.Unreachable or RowStatus.Partial or RowStatus.Invalid => Danger,
        RowStatus.Warning => Warning,
        RowStatus.Testing => Accent,
        _ => Neutral,
    };

    public static Color Tint(Color color) => Color.FromArgb(
        255 - (255 - color.R) / 9, 255 - (255 - color.G) / 9, 255 - (255 - color.B) / 9);

    public static Button PrimaryButton(string text)
    {
        var button = BaseButton(text);
        button.BackColor = Accent;
        button.ForeColor = Color.White;
        button.FlatAppearance.BorderColor = Accent;
        button.FlatAppearance.MouseOverBackColor = AccentHover;
        button.FlatAppearance.MouseDownBackColor = AccentHover;
        button.Font = Bold;
        return button;
    }

    public static Button SecondaryButton(string text)
    {
        var button = BaseButton(text);
        button.BackColor = Color.White;
        button.ForeColor = Text;
        button.FlatAppearance.BorderColor = Border;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(246, 248, 250);
        button.FlatAppearance.MouseDownBackColor = Divider;
        return button;
    }

    private static Button BaseButton(string text) => new()
    {
        Text = text,
        FlatStyle = FlatStyle.Flat,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowOnly,
        MinimumSize = new Size(0, 30),
        Padding = new Padding(8, 0, 8, 0),
        Margin = new Padding(0, 0, 8, 0),
        Cursor = Cursors.Hand,
        UseVisualStyleBackColor = false,
    };

    public static Label MutedLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = Muted,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 3, 8, 3),
    };

    public static Label ValueLabel(string text = "—") => new()
    {
        Text = text,
        AutoSize = false,
        AutoEllipsis = true,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Text,
        Margin = new Padding(0),
    };

    public static LinkLabel Link(string text, EventHandler onClick)
    {
        var link = new LinkLabel
        {
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            LinkColor = Accent,
            ActiveLinkColor = AccentHover,
            LinkBehavior = LinkBehavior.HoverUnderline,
            Margin = new Padding(6, 3, 0, 3),
        };
        link.LinkClicked += (s, e) => onClick(s, e);
        return link;
    }

    public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

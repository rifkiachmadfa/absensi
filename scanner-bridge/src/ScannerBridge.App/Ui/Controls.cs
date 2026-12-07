using System.Drawing.Drawing2D;

namespace ScannerBridge.Ui;

/// <summary>Kartu putih berborder + radius 14 (UI_RULES bagian 14). Isi ditaruh di dalamnya seperti Panel biasa.</summary>
internal class CardPanel : Panel
{
    public Color CardColor { get; set; } = Theme.Surface;
    public Color BorderColor { get; set; } = Theme.Border;

    public CardPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Surface;
        Padding = new Padding(16);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Background);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.RoundedRect(r, LogicalToDeviceUnits(Theme.RadiusCard));
        using var fill = new SolidBrush(CardColor);
        using var pen = new Pen(BorderColor);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
    }
}

internal enum BadgeKind { Success, Warning, Danger, Info, Neutral }

/// <summary>
/// Pil status. SELALU berisi ikon + teks (UI_RULES bagian 19 dan 32: status
/// tidak boleh dibedakan hanya dengan warna).
/// </summary>
internal sealed class PillBadge : Control
{
    private string _text = "";
    private BadgeKind _kind = BadgeKind.Neutral;
    private bool _onDark;

    public PillBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        Font = Theme.Font(9.5f, FontStyle.Bold);
        BackColor = Color.Transparent;
        TabStop = false;
    }

    public void Set(string text, BadgeKind kind, bool onDark = false)
    {
        if (_text == text && _kind == kind && _onDark == onDark) return;
        _text = text;
        _kind = kind;
        _onDark = onDark;
        Size = GetPreferredSize(Size.Empty);
        Invalidate();
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var size = TextRenderer.MeasureText(_text, Font);
        return new Size(size.Width + LogicalToDeviceUnits(24), size.Height + LogicalToDeviceUnits(8));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var (fg, bg) = Colors();

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.RoundedRect(rect, Height / 2);
        using var brush = new SolidBrush(bg);
        e.Graphics.FillPath(brush, path);
        TextRenderer.DrawText(e.Graphics, _text, Font, rect, fg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private (Color Fg, Color Bg) Colors() => _kind switch
    {
        BadgeKind.Success => _onDark ? (Color.White, Color.FromArgb(60, 22, 163, 74)) : (Theme.Success, Theme.SuccessBg),
        BadgeKind.Warning => _onDark ? (Theme.Accent, Color.FromArgb(50, 255, 204, 49)) : (Theme.Warning, Theme.WarningBg),
        BadgeKind.Danger => _onDark ? (Color.White, Color.FromArgb(120, 220, 38, 38)) : (Theme.Danger, Theme.DangerBg),
        BadgeKind.Info => _onDark ? (Color.White, Color.FromArgb(60, 255, 255, 255)) : (Theme.Primary, Theme.TealSoft),
        _ => _onDark ? (Color.White, Color.FromArgb(40, 255, 255, 255)) : (Theme.TextSecondary, Theme.SurfaceMuted),
    };
}

internal enum ButtonKind { Primary, Secondary, Accent, Danger, Ghost, OnDark }

/// <summary>Tombol datar bergaya shadcn: radius 10, tinggi minimal 44 (target sentuh UI_RULES bagian 21), hover lebih gelap.</summary>
internal sealed class FlatButton : Button
{
    private ButtonKind _kind;
    private bool _hover;

    public FlatButton(string text, ButtonKind kind = ButtonKind.Secondary)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Text = text;
        _kind = kind;
        Font = Theme.Font(10.5f, FontStyle.Bold);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        AutoSize = false;
        Margin = new Padding(0, 0, 8, 0);
        UseVisualStyleBackColor = false;
    }

    public ButtonKind Kind
    {
        get => _kind;
        set { _kind = value; Invalidate(); }
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = TextRenderer.MeasureText(Text, Font);
        return new Size(text.Width + LogicalToDeviceUnits(36), LogicalToDeviceUnits(44));
    }

    protected override void OnCreateControl()
    {
        base.OnCreateControl();
        Size = GetPreferredSize(Size.Empty);
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (IsHandleCreated) Size = GetPreferredSize(Size.Empty);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Background);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        var (fill, fg, border) = Palette();
        if (!Enabled)
        {
            fill = _kind is ButtonKind.Primary or ButtonKind.Danger or ButtonKind.Accent ? Theme.SurfaceMuted : fill;
            fg = Theme.TextDisabled;
        }

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.RoundedRect(rect, LogicalToDeviceUnits(Theme.RadiusControl));
        using var brush = new SolidBrush(fill);
        e.Graphics.FillPath(brush, path);
        if (border is { } b)
        {
            using var pen = new Pen(b);
            e.Graphics.DrawPath(pen, path);
        }

        if (Focused && ShowFocusCues)
        {
            var focus = Rectangle.Inflate(rect, -3, -3);
            using var fpen = new Pen(Theme.Primary) { DashStyle = DashStyle.Dot };
            using var fpath = Theme.RoundedRect(focus, LogicalToDeviceUnits(Theme.RadiusControl - 2));
            e.Graphics.DrawPath(fpen, fpath);
        }

        TextRenderer.DrawText(e.Graphics, Text, Font, rect, fg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private (Color Fill, Color Fg, Color? Border) Palette() => _kind switch
    {
        ButtonKind.Primary => (_hover ? Theme.PrimaryHover : Theme.Primary, Color.White, null),
        ButtonKind.Accent => (_hover ? Color.FromArgb(240, 188, 30) : Theme.Accent, Theme.Text, null),
        ButtonKind.Danger => (_hover ? Color.FromArgb(185, 28, 28) : Theme.Danger, Color.White, null),
        ButtonKind.Ghost => (_hover ? Theme.SurfaceMuted : Parent?.BackColor ?? Theme.Surface, Theme.TextSecondary, null),
        ButtonKind.OnDark => (_hover ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(35, 255, 255, 255), Color.White, null),
        _ => (_hover ? Theme.SurfaceMuted : Theme.Surface, Theme.Text, Theme.Border),
    };
}

/// <summary>Label dengan font/warna dari tema; AutoSize + bisa membungkus baris lewat MaximumSize.</summary>
internal static class UiKit
{
    public static Label Label(string text, Font? font = null, Color? color = null) => new()
    {
        Text = text,
        Font = font ?? Theme.Body,
        ForeColor = color ?? Theme.Text,
        AutoSize = true,
        BackColor = Color.Transparent,
        Margin = new Padding(0),
    };

    /// <summary>Paragraf yang membungkus pada lebar tertentu (px logis).</summary>
    public static Label Paragraph(Control host, string text, int widthLogical, Font? font = null, Color? color = null)
    {
        var l = Label(text, font ?? Theme.Body, color ?? Theme.TextSecondary);
        l.MaximumSize = new Size(host.LogicalToDeviceUnits(widthLogical), 0);
        return l;
    }
}

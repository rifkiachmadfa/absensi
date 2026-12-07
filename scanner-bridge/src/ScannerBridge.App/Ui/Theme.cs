using System.Drawing.Drawing2D;

namespace ScannerBridge.Ui;

/// <summary>
/// Token desain "Modern School" (UI_RULES.MD) untuk aplikasi desktop.
/// Warna persis sama dengan aplikasi web supaya terasa satu produk.
/// Font: Segoe UI (bawaan Windows). Inter tidak dipasang di PC sekolah, dan
/// UI_RULES mengizinkan font sans-serif konsisten lain.
/// </summary>
internal static class Theme
{
    public static readonly Color BrandDeep = ColorTranslator.FromHtml("#17586F");
    public static readonly Color Primary = ColorTranslator.FromHtml("#22949E");
    public static readonly Color PrimaryHover = ColorTranslator.FromHtml("#1C7F88");
    public static readonly Color Accent = ColorTranslator.FromHtml("#FFCC31");

    public static readonly Color Background = ColorTranslator.FromHtml("#F8FAFA");
    public static readonly Color Surface = Color.White;
    public static readonly Color SurfaceMuted = ColorTranslator.FromHtml("#F1F5F5");
    public static readonly Color TealSoft = ColorTranslator.FromHtml("#EAF7F8");
    public static readonly Color YellowSoft = ColorTranslator.FromHtml("#FFF8D9");

    public static readonly Color Text = ColorTranslator.FromHtml("#17313A");
    public static readonly Color TextSecondary = ColorTranslator.FromHtml("#48616A");
    public static readonly Color TextMuted = ColorTranslator.FromHtml("#71858C");
    public static readonly Color TextDisabled = ColorTranslator.FromHtml("#A5B2B6");

    public static readonly Color Border = ColorTranslator.FromHtml("#DCE7E9");
    public static readonly Color BorderStrong = ColorTranslator.FromHtml("#C5D6D9");

    public static readonly Color Success = ColorTranslator.FromHtml("#16A34A");
    public static readonly Color SuccessBg = ColorTranslator.FromHtml("#F0FDF4");
    public static readonly Color Warning = ColorTranslator.FromHtml("#D97706");
    public static readonly Color WarningBg = ColorTranslator.FromHtml("#FFFBEB");
    public static readonly Color Danger = ColorTranslator.FromHtml("#DC2626");
    public static readonly Color DangerBg = ColorTranslator.FromHtml("#FEF2F2");

    // Radius (px logis): button/input 10, card 14, pill penuh.
    public const int RadiusControl = 10;
    public const int RadiusCard = 14;

    private static readonly Dictionary<(float, FontStyle), Font> FontCache = new();

    public static Font Font(float points = 10.5f, FontStyle style = FontStyle.Regular)
    {
        if (!FontCache.TryGetValue((points, style), out var font))
        {
            font = new Font("Segoe UI", points, style, GraphicsUnit.Point);
            FontCache[(points, style)] = font;
        }
        return font;
    }

    public static Font Title => Font(17f, FontStyle.Bold);
    public static Font Section => Font(13f, FontStyle.Bold);
    public static Font Body => Font(10.5f);
    public static Font BodyStrong => Font(10.5f, FontStyle.Bold);
    public static Font Caption => Font(9f);

    public static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        var d = Math.Max(1, radius * 2);
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Jalankan <paramref name="action"/> di UI thread milik <paramref name="control"/> bila perlu, aman terhadap kontrol yang sudah ditutup.</summary>
    public static void OnUi(Control control, Action action)
    {
        if (control.IsDisposed || !control.IsHandleCreated) return;
        if (control.InvokeRequired)
        {
            try { control.BeginInvoke(action); } catch (ObjectDisposedException) { }
        }
        else
        {
            action();
        }
    }
}

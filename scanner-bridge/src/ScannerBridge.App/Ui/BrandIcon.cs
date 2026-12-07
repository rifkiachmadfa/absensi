using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ScannerBridge.Ui;

internal enum TrayState
{
    Ready,    // berjalan + minimal satu scanner siap
    Waiting,  // berjalan tapi belum ada scanner siap / belum ada scanner
    Paused,
    Problem,
}

/// <summary>
/// Ikon dibuat lewat kode (kotak teal + sudut pemindai + garis kuning +
/// titik status di pojok) sehingga tidak perlu aset terpisah untuk tray yang
/// berganti warna sesuai status. Logo resmi sekolah bisa menggantikan ini
/// kapan pun (lihat Assets/app.ico untuk ikon .exe).
/// </summary>
internal static class BrandIcon
{
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    private static readonly Dictionary<TrayState, Icon> Cache = new();

    public static Bitmap Draw(int size, Color? dot)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using (var path = Theme.RoundedRect(new Rectangle(0, 0, size - 1, size - 1), (int)(size * 0.22)))
        using (var fill = new SolidBrush(Theme.Primary))
            g.FillPath(fill, path);

        var m = size * 0.22f;
        var len = size * 0.2f;
        using (var pen = new Pen(Color.White, Math.Max(2f, size * 0.07f)))
        {
            g.DrawLines(pen, [new PointF(m, m + len), new PointF(m, m), new PointF(m + len, m)]);
            g.DrawLines(pen, [new PointF(size - m - len, m), new PointF(size - m, m), new PointF(size - m, m + len)]);
            g.DrawLines(pen, [new PointF(m, size - m - len), new PointF(m, size - m), new PointF(m + len, size - m)]);
            g.DrawLines(pen, [new PointF(size - m - len, size - m), new PointF(size - m, size - m), new PointF(size - m, size - m - len)]);
        }

        using (var line = new SolidBrush(Theme.Accent))
            g.FillRectangle(line, m + len / 2, size / 2f - size * 0.035f, size - 2 * m - len, size * 0.07f);

        if (dot is { } c)
        {
            var d = size * 0.42f;
            var rect = new RectangleF(size - d, size - d, d, d);
            using var ring = new SolidBrush(Color.White);
            using var core = new SolidBrush(c);
            g.FillEllipse(ring, rect);
            g.FillEllipse(core, Rectangle.Round(RectangleF.Inflate(rect, -size * 0.06f, -size * 0.06f)));
        }

        return bmp;
    }

    public static Icon Tray(TrayState state)
    {
        if (Cache.TryGetValue(state, out var cached)) return cached;

        var color = state switch
        {
            TrayState.Ready => Theme.Success,
            TrayState.Waiting => Theme.Warning,
            TrayState.Paused => Theme.TextMuted,
            _ => Theme.Danger,
        };

        using var bmp = Draw(32, color);
        var handle = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            var icon = (Icon)temp.Clone(); // salinan mandiri, handle asli bisa dibebaskan
            Cache[state] = icon;
            return icon;
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static Icon? _window;

    /// <summary>Ikon jendela/dialog: tanpa titik status.</summary>
    public static Icon Window()
    {
        if (_window is not null) return _window;

        using var bmp = Draw(32, null);
        var handle = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            _window = (Icon)temp.Clone();
            return _window;
        }
        finally
        {
            DestroyIcon(handle);
        }
    }
}

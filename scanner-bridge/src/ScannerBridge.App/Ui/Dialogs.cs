using ScannerBridge.Hosting;
using ScannerBridge.Mapping;

namespace ScannerBridge.Ui;

/// <summary>Dasar semua dialog: tema, DPI, posisi, tanpa tombol maksimalkan.</summary>
internal class DialogBase : Form
{
    public DialogBase(string title, int widthLogical, int heightLogical)
    {
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = title;
        Font = Theme.Body;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(widthLogical, heightLogical);
        Icon = BrandIcon.Window();
    }
}

/// <summary>Dialog satu isian (ganti nama, PIN).</summary>
internal sealed class PromptDialog : DialogBase
{
    private readonly TextBox _input = new();
    public string Value => _input.Text.Trim();

    private PromptDialog(string title, string label, string initial, int maxLength)
        : base(title, 420, 190)
    {
        var l = UiKit.Label(label, Theme.Body, Theme.TextSecondary);
        l.Location = new Point(LogicalToDeviceUnits(24), LogicalToDeviceUnits(20));

        _input.Font = Theme.Body;
        _input.MaxLength = maxLength;
        _input.Text = initial;
        _input.Location = new Point(LogicalToDeviceUnits(24), LogicalToDeviceUnits(52));
        _input.Width = LogicalToDeviceUnits(372);
        _input.SelectAll();

        var ok = new FlatButton("OK", ButtonKind.Primary) { DialogResult = DialogResult.OK };
        var cancel = new FlatButton("Batal") { DialogResult = DialogResult.Cancel };
        ok.Location = new Point(LogicalToDeviceUnits(420 - 24 - 90 - 8 - 90), LogicalToDeviceUnits(110));
        cancel.Location = new Point(LogicalToDeviceUnits(420 - 24 - 90), LogicalToDeviceUnits(110));
        ok.Width = cancel.Width = LogicalToDeviceUnits(90);

        Controls.AddRange([l, _input, ok, cancel]);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    /// <summary>Mengembalikan teks (sudah di-trim) atau null kalau dibatalkan / kosong.</summary>
    public static string? Ask(IWin32Window? owner, string title, string label, string initial = "", int maxLength = 40)
    {
        using var dialog = new PromptDialog(title, label, initial, maxLength);
        var result = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        return result == DialogResult.OK && dialog.Value.Length > 0 ? dialog.Value : null;
    }
}

/// <summary>Pengaturan: port, token, jalankan saat Windows menyala, daftar situs yang diizinkan.</summary>
internal sealed class SettingsDialog : DialogBase
{
    private readonly BridgeHost _host;
    private readonly TextBox _webUrl = new();
    private readonly CheckBox _openOnStart = new();
    private readonly NumericUpDown _port = new();
    private readonly TextBox _token = new();
    private readonly CheckBox _showToken = new();
    private readonly CheckBox _autostart = new();
    private readonly ListBox _origins = new();
    private readonly FlatButton _removeOrigin = new("Cabut izin");

    public SettingsDialog(BridgeHost host) : base("Pengaturan", 560, 780)
    {
        _host = host;
        var cfg = host.Store.Current;

        var y = 20;
        Label Add(string text, Font? f = null, Color? c = null, int gap = 6)
        {
            var l = UiKit.Paragraph(this, text, 512, f, c);
            l.Location = new Point(LogicalToDeviceUnits(24), LogicalToDeviceUnits(y));
            Controls.Add(l);
            y += (int)(l.GetPreferredSize(new Size(l.MaximumSize.Width, 0)).Height / (DeviceDpi / 96f)) + gap;
            return l;
        }

        Add("Halaman Absensi", Theme.Section, Theme.Text, 10);

        Add("Alamat halaman Absensi", Theme.BodyStrong, Theme.Text, 2);
        _webUrl.Font = Theme.Body;
        _webUrl.PlaceholderText = "https://absensi.sekolah.sch.id/absensi/scanner-fisik";
        _webUrl.Text = cfg.WebAppUrl ?? "";
        _webUrl.Location = new Point(LogicalToDeviceUnits(24), LogicalToDeviceUnits(y));
        _webUrl.Width = LogicalToDeviceUnits(512);
        Controls.Add(_webUrl);
        y += 36;
        Add("Situs ini otomatis diizinkan menerima hasil scan, jadi tidak perlu menunggu kotak \"Izinkan\". Kosongkan kalau belum perlu.", Theme.Caption, Theme.TextMuted, 8);

        _openOnStart.Text = "Buka halaman ini otomatis saat Scanner Bridge dimulai";
        _openOnStart.Font = Theme.Body;
        _openOnStart.AutoSize = true;
        _openOnStart.Checked = cfg.OpenWebAppOnStart;
        _openOnStart.Location = new Point(LogicalToDeviceUnits(24), LogicalToDeviceUnits(y));
        Controls.Add(_openOnStart);
        y += 44;

        Add("Koneksi ke halaman web", Theme.Section, Theme.Text, 10);

        Add("Port", Theme.BodyStrong, Theme.Text, 2);
        _port.Minimum = ScannerMapConfig.MinPort;
        _port.Maximum = ScannerMapConfig.MaxPort;
        _port.Value = cfg.WebSocket.Port;
        _port.Font = Theme.Body;
        _port.Location = new Point(LogicalToDeviceUnits(24), LogicalToDeviceUnits(y));
        _port.Width = LogicalToDeviceUnits(140);
        Controls.Add(_port);
        y += 36;
        Add("Harus sama dengan port di NEXT_PUBLIC_SCANNER_BRIDGE_URL aplikasi web (bawaan 8765). Biarkan kalau tidak yakin.", Theme.Caption, Theme.TextMuted, 14);

        Add("Token (opsional)", Theme.BodyStrong, Theme.Text, 2);
        _token.Font = Theme.Body;
        _token.UseSystemPasswordChar = true;
        _token.Text = cfg.WebSocket.Token;
        _token.Location = new Point(LogicalToDeviceUnits(24), LogicalToDeviceUnits(y));
        _token.Width = LogicalToDeviceUnits(360);
        Controls.Add(_token);
        _showToken.Text = "Tampilkan";
        _showToken.Font = Theme.Caption;
        _showToken.AutoSize = true;
        _showToken.Location = new Point(LogicalToDeviceUnits(396), LogicalToDeviceUnits(y + 2));
        _showToken.CheckedChanged += (_, _) => _token.UseSystemPasswordChar = !_showToken.Checked;
        Controls.Add(_showToken);
        y += 36;
        Add("Kalau diisi, harus sama dengan NEXT_PUBLIC_SCANNER_BRIDGE_TOKEN. Daftar situs di bawah sudah cukup untuk kebanyakan sekolah.", Theme.Caption, Theme.TextMuted, 14);

        Add("Situs yang diizinkan", Theme.BodyStrong, Theme.Text, 2);
        _origins.Font = Theme.Body;
        _origins.IntegralHeight = false;
        _origins.Location = new Point(LogicalToDeviceUnits(24), LogicalToDeviceUnits(y));
        _origins.Size = new Size(LogicalToDeviceUnits(512), LogicalToDeviceUnits(100));
        foreach (var o in cfg.AllowedOrigins) _origins.Items.Add(o);
        Controls.Add(_origins);
        y += 108;
        _removeOrigin.Location = new Point(LogicalToDeviceUnits(24), LogicalToDeviceUnits(y));
        _removeOrigin.Click += (_, _) =>
        {
            if (_origins.SelectedItem is string o)
            {
                _host.Store.RemoveOrigin(o);
                _origins.Items.Remove(o);
            }
        };
        Controls.Add(_removeOrigin);
        y += 56;

        _autostart.Text = "Jalankan otomatis saat Windows menyala";
        _autostart.Font = Theme.Body;
        _autostart.AutoSize = true;
        _autostart.Checked = StartupRegistration.IsEnabled();
        _autostart.Location = new Point(LogicalToDeviceUnits(24), LogicalToDeviceUnits(y));
        Controls.Add(_autostart);
        y += 36;

        var folder = new FlatButton("Buka folder data & log", ButtonKind.Ghost) { Location = new Point(LogicalToDeviceUnits(24), LogicalToDeviceUnits(y)) };
        folder.Click += (_, _) => OpenFolder();
        Controls.Add(folder);

        var save = new FlatButton("Simpan", ButtonKind.Primary);
        var cancel = new FlatButton("Batal") { DialogResult = DialogResult.Cancel };
        save.Width = cancel.Width = LogicalToDeviceUnits(100);
        cancel.Location = new Point(LogicalToDeviceUnits(560 - 24 - 100), LogicalToDeviceUnits(780 - 64));
        save.Location = new Point(LogicalToDeviceUnits(560 - 24 - 100 - 8 - 100), LogicalToDeviceUnits(780 - 64));
        save.Click += (_, _) => Save();
        Controls.AddRange([save, cancel]);
        CancelButton = cancel;
    }

    private static void OpenFolder()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ConfigPaths.DataDirectory) { UseShellExecute = true });
        }
        catch
        {
            // folder belum ada / tidak ada penjelajah file -- abaikan
        }
    }

    private void Save()
    {
        var cfg = _host.Store.Current;
        var port = (int)_port.Value;
        var token = _token.Text.Trim();

        var webUrl = _webUrl.Text.Trim();
        if (webUrl.Length > 0 && ConfigStore.NormalizeWebAppUrl(webUrl) is null)
        {
            MessageBox.Show(this, "Alamat halaman Absensi tidak valid. Contoh yang benar:\r\nhttps://absensi.sekolah.sch.id/absensi/scanner-fisik",
                "Scanner Bridge", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _webUrl.Focus();
            return;
        }

        try
        {
            if (!_host.Store.SetWebApp(webUrl, _openOnStart.Checked)) return;

            if (port != cfg.WebSocket.Port || token != cfg.WebSocket.Token)
            {
                _host.Store.UpdateWebSocket(port, token);
                _host.RestartServer();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Pengaturan tidak bisa disimpan: {ex.Message}", "Scanner Bridge", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (_autostart.Checked != StartupRegistration.IsEnabled() && !StartupRegistration.SetEnabled(_autostart.Checked))
        {
            MessageBox.Show(this, "Windows menolak pengaturan jalankan otomatis.", "Scanner Bridge", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        DialogResult = DialogResult.OK;
    }
}

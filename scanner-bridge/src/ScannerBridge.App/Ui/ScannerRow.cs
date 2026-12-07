using ScannerBridge.Hosting;
using ScannerBridge.Mapping;

namespace ScannerBridge.Ui;

/// <summary>Satu scanner terdaftar: nama, jenis koneksi, status (ikon + teks), scan terakhir, aksi ganti nama / hapus.</summary>
internal sealed class ScannerRow : CardPanel
{
    private readonly Label _kind = new();
    private readonly Label _name = UiKit.Label("", Theme.BodyStrong);
    private readonly Label _sub = UiKit.Label("", Theme.Caption, Theme.TextMuted);
    private readonly Label _hint = UiKit.Label("", Theme.Caption, Theme.Warning);
    private readonly PillBadge _badge = new();
    private readonly FlatButton _rename = new("Ganti nama", ButtonKind.Ghost);
    private readonly FlatButton _remove = new("Hapus", ButtonKind.Ghost);

    public string ScannerId { get; private set; } = "";

    public event Action<string>? RenameRequested;
    public event Action<string>? RemoveRequested;

    public ScannerRow()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = new Padding(0, 0, 0, 12);

        _kind.Size = new Size(LogicalToDeviceUnits(44), LogicalToDeviceUnits(44));
        _kind.TextAlign = ContentAlignment.MiddleCenter;
        _kind.Font = Theme.Font(9f, FontStyle.Bold);
        _kind.ForeColor = Theme.Primary;
        _kind.BackColor = Theme.TealSoft;
        _kind.Margin = new Padding(0, 0, LogicalToDeviceUnits(14), 0);

        _remove.ForeColor = Theme.Danger;
        _remove.Margin = new Padding(0);
        _rename.Click += (_, _) => RenameRequested?.Invoke(ScannerId);
        _remove.Click += (_, _) => RemoveRequested?.Invoke(ScannerId);

        var text = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            Margin = new Padding(0),
            BackColor = Color.Transparent,
        };
        text.Controls.AddRange([_name, _sub, _hint]);

        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0),
            Anchor = AnchorStyles.Right,
            BackColor = Color.Transparent,
        };
        _badge.Margin = new Padding(0, 0, LogicalToDeviceUnits(12), 0);
        _badge.Anchor = AnchorStyles.None;
        actions.Controls.AddRange([_badge, _rename, _remove]);

        var layout = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 1,
            Dock = DockStyle.Fill,
            AutoSize = true,
            BackColor = Color.Transparent,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.Controls.Add(_kind, 0, 0);
        layout.Controls.Add(text, 1, 0);
        layout.Controls.Add(actions, 2, 0);
        text.Anchor = AnchorStyles.Left;
        _kind.Anchor = AnchorStyles.Left;

        Controls.Add(layout);
    }

    public void Bind(ScannerSnapshot s)
    {
        ScannerId = s.Entry.Id;
        _name.Text = s.Entry.Name;

        var isBluetooth = s.Entry.BluetoothAddress is not null;
        _kind.Text = isBluetooth ? "BT" : "HID";

        var parts = new List<string>
        {
            isBluetooth
                ? "Bluetooth" + (string.IsNullOrEmpty(s.Entry.BluetoothName) ? "" : $" · {s.Entry.BluetoothName}")
                : "Terhubung lewat Windows",
        };
        if (s.LastScanLocal is { } t) parts.Add($"scan terakhir {t:HH:mm:ss}");
        _sub.Text = string.Join("  ·  ", parts);

        switch (s.State)
        {
            case ScannerState.Ready:
                _badge.Set("✓ Siap", BadgeKind.Success);
                break;
            case ScannerState.Connecting:
                _badge.Set("◌ Menghubungkan…", BadgeKind.Info);
                break;
            default:
                _badge.Set("✕ Tidak terhubung", BadgeKind.Warning);
                break;
        }

        if (s.State == ScannerState.Offline)
        {
            _hint.Text = "Nyalakan scanner atau tekan tombol trigger agar tersambung kembali.";
            _hint.Visible = true;
        }
        else if (s.LastScanHadNoBrowser)
        {
            _hint.Text = "Scan terakhir tidak diterima: halaman Absensi belum terhubung.";
            _hint.Visible = true;
        }
        else
        {
            _hint.Visible = false;
        }
    }
}

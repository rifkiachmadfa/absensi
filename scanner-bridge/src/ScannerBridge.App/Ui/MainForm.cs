using System.Text;
using ScannerBridge.Hosting;
using ScannerBridge.Logging;
using ScannerBridge.Bluetooth;
using ScannerBridge.Mapping;

namespace ScannerBridge.Ui;

/// <summary>
/// Jendela utama. Tiga hal yang harus bisa dipahami guru dalam sekali lihat:
///   1. Apakah bridge berjalan dan tersambung ke halaman web? (header)
///   2. Scanner mana yang siap? (daftar)
///   3. Ada yang perlu saya lakukan? (banner: Bluetooth mati, situs meminta izin, port bentrok)
/// </summary>
internal sealed class MainForm : Form
{
    private readonly BridgeHost _host;

    // header
    private readonly PillBadge _serverPill = new();
    private readonly FlatButton _toggle = new("Jeda", ButtonKind.OnDark);

    // banner
    private readonly FlowLayoutPanel _banners = new();
    private string _bannerKey = "";

    // tab
    private readonly FlatButton _tabScanners = new("Scanner", ButtonKind.Ghost);
    private readonly FlatButton _tabActivity = new("Aktivitas", ButtonKind.Ghost);
    private readonly Panel _scannersPage = new() { Dock = DockStyle.Fill, BackColor = Theme.Background };
    private readonly Panel _activityPage = new() { Dock = DockStyle.Fill, BackColor = Theme.Background, Visible = false };

    // halaman scanner
    private readonly Label _count = UiKit.Label("", Theme.Caption, Theme.TextMuted);
    private readonly FlatButton _openWeb = new("Buka halaman Absensi", ButtonKind.Secondary);
    private readonly FlowLayoutPanel _rows = new();
    private readonly CardPanel _empty = new();
    private readonly Label _connectionInfo = UiKit.Label("", Theme.Caption, Theme.TextSecondary);
    private readonly Dictionary<string, ScannerRow> _rowById = new();

    // halaman aktivitas
    private readonly ListView _log = new();

    public MainForm(BridgeHost host)
    {
        _host = host;

        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Scanner Bridge · SMK Yadika Tanjungsari";
        Font = Theme.Body;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Icon = BrandIcon.Window();
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(940, 660);
        MinimumSize = new Size(LogicalToDeviceUnits(780), LogicalToDeviceUnits(560));

        var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(LogicalToDeviceUnits(28), LogicalToDeviceUnits(8), LogicalToDeviceUnits(28), LogicalToDeviceUnits(20)) };
        BuildScannersPage();
        BuildActivityPage();
        content.Controls.Add(_scannersPage);
        content.Controls.Add(_activityPage);

        var tabs = BuildTabs();
        BuildBanners();

        Controls.Add(content);
        Controls.Add(tabs);
        Controls.Add(_banners);
        Controls.Add(BuildHeader());

        _host.StateChanged += OnHostStateChanged;
        Log.Written += OnLogWritten;
        FormClosed += (_, _) =>
        {
            _host.StateChanged -= OnHostStateChanged;
            Log.Written -= OnLogWritten;
        };

        foreach (var entry in Log.Snapshot()) AppendLog(entry);
        Refresh_();
    }

    // ------------------------------------------------------------ build

    private Control BuildHeader()
    {
        var header = new Panel { Dock = DockStyle.Top, BackColor = Theme.BrandDeep, Height = LogicalToDeviceUnits(84) };

        var logo = new PictureBox
        {
            Image = BrandIcon.Draw(LogicalToDeviceUnits(44), null),
            SizeMode = PictureBoxSizeMode.AutoSize,
            Location = new Point(LogicalToDeviceUnits(28), LogicalToDeviceUnits(20)),
        };
        var title = UiKit.Label("Scanner Bridge", Theme.Title, Color.White);
        title.Location = new Point(LogicalToDeviceUnits(86), LogicalToDeviceUnits(14));
        var sub = UiKit.Label("SMK Yadika Tanjungsari  ·  Penghubung scanner meja ke halaman Absensi", Theme.Caption, Color.FromArgb(200, 235, 238));
        sub.Location = new Point(LogicalToDeviceUnits(88), LogicalToDeviceUnits(46));

        var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0, LogicalToDeviceUnits(20), LogicalToDeviceUnits(28), 0), BackColor = Color.Transparent };
        _serverPill.Margin = new Padding(0, LogicalToDeviceUnits(10), LogicalToDeviceUnits(12), 0);
        _toggle.Margin = new Padding(0);
        _toggle.Click += (_, _) => _host.SetPaused(!_host.IsPaused);
        right.Controls.AddRange([_serverPill, _toggle]);

        // Garis aksen kuning tipis di bawah header (UI_RULES: yellow sebagai aksen, bukan area besar).
        var accent = new Panel { Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(3), BackColor = Theme.Accent };

        header.Controls.AddRange([logo, title, sub, right, accent]);
        return header;
    }

    private void BuildBanners()
    {
        _banners.Dock = DockStyle.Top;
        _banners.AutoSize = true;
        _banners.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _banners.FlowDirection = FlowDirection.TopDown;
        _banners.WrapContents = false;
        _banners.Padding = new Padding(LogicalToDeviceUnits(28), LogicalToDeviceUnits(12), LogicalToDeviceUnits(28), 0);
        _banners.BackColor = Theme.Background;
    }

    private Control BuildTabs()
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(LogicalToDeviceUnits(20), LogicalToDeviceUnits(8), 0, 0),
            BackColor = Theme.Background,
        };
        _tabScanners.Click += (_, _) => SelectTab(true);
        _tabActivity.Click += (_, _) => SelectTab(false);
        bar.Controls.AddRange([_tabScanners, _tabActivity]);
        SelectTab(true);
        return bar;
    }

    private void SelectTab(bool scanners)
    {
        _scannersPage.Visible = scanners;
        _activityPage.Visible = !scanners;
        _tabScanners.Kind = scanners ? ButtonKind.Secondary : ButtonKind.Ghost;
        _tabActivity.Kind = scanners ? ButtonKind.Ghost : ButtonKind.Secondary;
    }

    private void BuildScannersPage()
    {
        var head = new Panel { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(64) };
        var title = UiKit.Label("Scanner", Theme.Section);
        title.Location = new Point(0, LogicalToDeviceUnits(8));
        _count.Location = new Point(0, LogicalToDeviceUnits(36));
        var add = new FlatButton("＋  Tambah scanner", ButtonKind.Primary) { Dock = DockStyle.Right };
        add.Margin = new Padding(0);
        add.Click += (_, _) => OpenPairing();
        var settings = new FlatButton("Pengaturan") { Dock = DockStyle.Right };
        settings.Click += (_, _) => OpenSettings();
        _openWeb.Dock = DockStyle.Right;
        _openWeb.Click += (_, _) =>
        {
            if (!_host.OpenWebApp()) OpenSettings(); // belum ada alamat: arahkan ke tempat mengisinya
        };
        head.Controls.AddRange([title, _count, settings, add]);
        head.Controls.SetChildIndex(add, 0);
        head.Controls.Add(_openWeb);
        head.Controls.SetChildIndex(_openWeb, 1); // urutan dari kanan: Pengaturan, Buka halaman Absensi, Tambah scanner

        _rows.Dock = DockStyle.Fill;
        _rows.FlowDirection = FlowDirection.TopDown;
        _rows.WrapContents = false;
        _rows.AutoScroll = true;
        _rows.BackColor = Theme.Background;
        _rows.Resize += (_, _) => FitRows();

        // Empty state (UI_RULES bagian 28): informatif, satu ikon sederhana, satu aksi.
        _empty.Margin = new Padding(0);
        _empty.Padding = new Padding(LogicalToDeviceUnits(28));
        var emptyBody = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Color.Transparent };
        emptyBody.Controls.Add(UiKit.Label("Belum ada scanner", Theme.Section));
        var emptyText = UiKit.Paragraph(this, "Tambahkan scanner meja Anda supaya hasil scan masuk ke halaman Absensi. Prosesnya sekitar satu menit.", 560);
        emptyText.Margin = new Padding(0, LogicalToDeviceUnits(6), 0, LogicalToDeviceUnits(16));
        emptyBody.Controls.Add(emptyText);
        var emptyAdd = new FlatButton("＋  Tambah scanner", ButtonKind.Primary);
        emptyAdd.Click += (_, _) => OpenPairing();
        emptyBody.Controls.Add(emptyAdd);
        _empty.Controls.Add(emptyBody);
        _empty.AutoSize = true;
        _empty.AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var info = new CardPanel { Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(64), CardColor = Theme.TealSoft, BorderColor = Theme.Border };
        _connectionInfo.Dock = DockStyle.Fill;
        _connectionInfo.AutoSize = false;
        _connectionInfo.TextAlign = ContentAlignment.MiddleLeft;
        info.Controls.Add(_connectionInfo);

        _scannersPage.Controls.Add(_rows);
        _scannersPage.Controls.Add(info);
        _scannersPage.Controls.Add(head);
        _rows.BringToFront();
    }

    private void BuildActivityPage()
    {
        _log.View = View.Details;
        _log.FullRowSelect = true;
        _log.HideSelection = false;
        _log.Font = Theme.Caption;
        _log.BorderStyle = BorderStyle.FixedSingle;
        _log.Dock = DockStyle.Fill;
        _log.Columns.Add("Waktu", LogicalToDeviceUnits(80));
        _log.Columns.Add("Level", LogicalToDeviceUnits(64));
        _log.Columns.Add("Pesan", LogicalToDeviceUnits(640));

        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, LogicalToDeviceUnits(12), 0, 0), BackColor = Color.Transparent };
        var copy = new FlatButton("Salin log");
        var folder = new FlatButton("Buka folder log", ButtonKind.Ghost);
        copy.Click += (_, _) => CopyLog();
        folder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(ConfigPaths.LogDirectory);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ConfigPaths.LogDirectory) { UseShellExecute = true });
            }
            catch { /* tidak ada penjelajah file -- abaikan */ }
        };
        bar.Controls.AddRange([copy, folder]);

        var head = UiKit.Label("Aktivitas", Theme.Section);
        head.Dock = DockStyle.Top;
        head.AutoSize = false;
        head.Height = LogicalToDeviceUnits(44);

        _activityPage.Controls.Add(_log);
        _activityPage.Controls.Add(bar);
        _activityPage.Controls.Add(head);
        _log.BringToFront();
    }

    // ------------------------------------------------------------ aksi

    private void OpenSettings()
    {
        using var dialog = new SettingsDialog(_host);
        dialog.ShowDialog(this);
        Refresh_();
    }

    public void OpenPairing()
    {
        using var dialog = new PairingDialog(_host);
        dialog.ShowDialog(this);
        Refresh_();
    }

    private void RenameScanner(string id)
    {
        var entry = _host.Store.Current.Scanners.FirstOrDefault(s => s.Id == id);
        if (entry is null) return;
        var name = PromptDialog.Ask(this, "Ganti nama scanner", "Nama baru:", entry.Name, ConfigStore.MaxNameLength);
        if (name is not null && _host.Store.RenameScanner(id, name)) _host.RefreshNow();
    }

    private void RemoveScanner(string id)
    {
        var entry = _host.Store.Current.Scanners.FirstOrDefault(s => s.Id == id);
        if (entry is null) return;

        var answer = MessageBox.Show(this,
            $"Hapus \"{entry.Name}\" dari daftar?\r\n\r\nPairing Bluetooth di Windows tidak ikut terhapus. Anda bisa menambahkannya lagi kapan saja.",
            "Hapus scanner", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.Yes && _host.Store.RemoveScanner(id)) _host.RefreshNow();
    }

    private void CopyLog()
    {
        var sb = new StringBuilder();
        foreach (var entry in Log.Snapshot()) sb.AppendLine(entry.ToString());
        try { Clipboard.SetText(sb.Length == 0 ? "(log kosong)" : sb.ToString()); }
        catch { /* clipboard sedang dipakai aplikasi lain */ }
    }

    // ------------------------------------------------------------ render

    private void OnHostStateChanged() => Theme.OnUi(this, Refresh_);

    private void Refresh_()
    {
        RenderHeader();
        RenderBanners();
        RenderScanners();
    }

    private void RenderHeader()
    {
        var port = _host.Store.Current.WebSocket.Port;
        switch (_host.ServerStatus)
        {
            case ServerStatus.Running when _host.ClientCount > 0:
                _serverPill.Set($"●  Tersambung ke halaman web ({_host.ClientCount})", BadgeKind.Success, onDark: true);
                break;
            case ServerStatus.Running:
                _serverPill.Set("●  Berjalan · menunggu halaman web", BadgeKind.Info, onDark: true);
                break;
            case ServerStatus.Stopped:
                _serverPill.Set("Ⅱ  Dijeda", BadgeKind.Neutral, onDark: true);
                break;
            default:
                _serverPill.Set("✕  Server gagal dimulai", BadgeKind.Danger, onDark: true);
                break;
        }

        _openWeb.Text = _host.Store.Current.WebAppUrl is null ? "Atur alamat Absensi" : "Buka halaman Absensi";
        _toggle.Text = _host.IsPaused ? "Lanjutkan" : "Jeda";
        _toggle.Visible = _host.ServerStatus is ServerStatus.Running or ServerStatus.Stopped;
        _connectionInfo.Text = _host.ServerStatus == ServerStatus.Running
            ? $"   Server lokal aktif di 127.0.0.1:{port} (hanya bisa diakses dari komputer ini).  Buka halaman Absensi di browser untuk menerima scan."
            : $"   {_host.ServerMessage ?? "Server lokal tidak aktif."}";
    }

    private void RenderBanners()
    {
        var origins = _host.PendingOrigins;
        var btOff = _host.AdapterState == BluetoothAdapterState.Off && _host.Store.Current.Scanners.Any(s => s.BluetoothAddress is not null);
        var serverProblem = _host.ServerStatus is ServerStatus.PortInUse or ServerStatus.Error;

        var needWebApp = _host.Store.Current.WebAppUrl is null && origins.Count == 0;

        var key = $"{btOff}|{serverProblem}:{_host.ServerMessage}|{string.Join(',', origins)}|{needWebApp}";
        if (key == _bannerKey) return;
        _bannerKey = key;

        _banners.SuspendLayout();
        foreach (Control c in _banners.Controls) c.Dispose();
        _banners.Controls.Clear();

        if (serverProblem)
        {
            _banners.Controls.Add(Banner("✕  " + _host.ServerMessage, Theme.DangerBg, Theme.Danger));
        }

        foreach (var origin in origins)
        {
            var allow = new FlatButton("Izinkan", ButtonKind.Primary);
            var ignore = new FlatButton("Abaikan", ButtonKind.Secondary);
            var captured = origin;
            allow.Click += (_, _) => _host.ApproveOrigin(captured);
            ignore.Click += (_, _) => _host.DismissOrigin(captured);
            _banners.Controls.Add(Banner(
                $"!  Situs {origin} meminta izin menerima hasil scan. Izinkan hanya kalau itu alamat aplikasi absensi sekolah Anda.",
                Theme.YellowSoft, Theme.Text, allow, ignore));
        }

        if (needWebApp)
        {
            var set = new FlatButton("Atur sekarang", ButtonKind.Primary);
            set.Click += (_, _) => OpenSettings();
            _banners.Controls.Add(Banner(
                "!  Isi alamat halaman Absensi di Pengaturan: situs otomatis diizinkan dan halaman bisa dibuka langsung dari sini.",
                Theme.TealSoft, Theme.Text, set));
        }

        if (btOff)
        {
            var on = new FlatButton("Nyalakan Bluetooth", ButtonKind.Secondary);
            on.Click += async (_, _) =>
            {
                if (!await _host.Bluetooth.TryTurnOnAsync())
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); }
                    catch { /* Pengaturan tidak tersedia */ }
                }
            };
            _banners.Controls.Add(Banner("!  Bluetooth komputer ini mati, scanner Bluetooth tidak bisa tersambung.", Theme.WarningBg, Theme.Warning, on));
        }

        _banners.ResumeLayout(true);
        FitBanners();
    }

    private Control Banner(string text, Color bg, Color fg, params FlatButton[] actions)
    {
        var card = new CardPanel
        {
            CardColor = bg,
            BorderColor = Theme.Border,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(8)),
            Padding = new Padding(LogicalToDeviceUnits(16), LogicalToDeviceUnits(10), LogicalToDeviceUnits(16), LogicalToDeviceUnits(10)),
        };
        var flow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, BackColor = Color.Transparent, Dock = DockStyle.Fill };
        var label = UiKit.Paragraph(this, text, 560, Theme.BodyStrong, fg);
        label.Margin = new Padding(0, LogicalToDeviceUnits(10), LogicalToDeviceUnits(16), LogicalToDeviceUnits(10));
        flow.Controls.Add(label);
        foreach (var a in actions) flow.Controls.Add(a);
        card.Controls.Add(flow);
        card.Width = Math.Max(LogicalToDeviceUnits(500), ClientSize.Width - LogicalToDeviceUnits(56));
        return card;
    }

    private void FitBanners()
    {
        foreach (Control c in _banners.Controls) c.Width = Math.Max(LogicalToDeviceUnits(500), ClientSize.Width - LogicalToDeviceUnits(56));
    }

    private void RenderScanners()
    {
        var snapshots = _host.Scanners;
        var ready = snapshots.Count(s => s.State == ScannerState.Ready);
        _count.Text = snapshots.Count == 0 ? "Belum ada scanner terdaftar" : $"{snapshots.Count} terdaftar  ·  {ready} siap dipakai";

        _rows.SuspendLayout();

        foreach (var id in _rowById.Keys.Where(id => snapshots.All(s => s.Entry.Id != id)).ToList())
        {
            _rows.Controls.Remove(_rowById[id]);
            _rowById[id].Dispose();
            _rowById.Remove(id);
        }

        if (snapshots.Count == 0)
        {
            if (!_rows.Controls.Contains(_empty)) _rows.Controls.Add(_empty);
        }
        else
        {
            _rows.Controls.Remove(_empty);
            foreach (var snapshot in snapshots)
            {
                if (!_rowById.TryGetValue(snapshot.Entry.Id, out var row))
                {
                    row = new ScannerRow();
                    row.RenameRequested += RenameScanner;
                    row.RemoveRequested += RemoveScanner;
                    _rowById[snapshot.Entry.Id] = row;
                    _rows.Controls.Add(row);
                }
                row.Bind(snapshot);
            }
        }

        _rows.ResumeLayout(true);
        FitRows();
    }

    private void FitRows()
    {
        var width = _rows.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - LogicalToDeviceUnits(4);
        if (width <= 0) return;
        foreach (Control c in _rows.Controls) c.Width = width;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        FitBanners();
    }

    // ------------------------------------------------------------ log

    private void OnLogWritten(LogEntry entry) => Theme.OnUi(this, () => AppendLog(entry));

    private void AppendLog(LogEntry entry)
    {
        var item = new ListViewItem(entry.Time.ToString("HH:mm:ss"))
        {
            ForeColor = entry.Level switch
            {
                LogLevel.Error => Theme.Danger,
                LogLevel.Warn => Theme.Warning,
                _ => Theme.Text,
            },
        };
        item.SubItems.Add(entry.LevelLabel);
        item.SubItems.Add(entry.Message);

        _log.Items.Add(item);
        while (_log.Items.Count > 500) _log.Items.RemoveAt(0);
        item.EnsureVisible();
    }
}

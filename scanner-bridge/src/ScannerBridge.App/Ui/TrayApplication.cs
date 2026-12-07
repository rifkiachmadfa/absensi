using ScannerBridge.Hosting;
using ScannerBridge.Logging;
using ScannerBridge.Mapping;

namespace ScannerBridge.Ui;

/// <summary>
/// Siklus hidup aplikasi: tray icon, jendela utama, BridgeHost. Menutup
/// jendela (X) hanya menyembunyikannya ke tray -- scanner harus tetap
/// bekerja. "Keluar" ada di menu tray.
/// </summary>
internal sealed class TrayApplication : ApplicationContext
{
    private readonly Control _sync = new();
    private readonly BridgeHost _host;
    private readonly MainForm _main;
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _statusItem = new("") { Enabled = false };
    private readonly ToolStripMenuItem _pauseItem = new("Jeda");
    private bool _exiting;
    private bool _hintShown;

    public TrayApplication(bool startMinimized, SingleInstance single)
    {
        _ = _sync.Handle; // paksa handle dibuat di UI thread supaya BeginInvoke dari thread lain valid

        var store = ConfigStore.OpenDefault();
        Log.Info($"Scanner Bridge dimulai. Config: {store.Path}");

        _host = new BridgeHost(store, action =>
        {
            try { if (!_sync.IsDisposed) _sync.BeginInvoke(action); } catch (InvalidOperationException) { }
        });

        _main = new MainForm(_host);
        _main.FormClosing += OnMainClosing;

        var menu = new ContextMenuStrip { Font = Theme.Body };
        var open = new ToolStripMenuItem("Buka Scanner Bridge");
        open.Click += (_, _) => ShowMain();
        var openWeb = new ToolStripMenuItem("Buka halaman Absensi");
        openWeb.Click += (_, _) => { if (!_host.OpenWebApp()) ShowMain(); }; // belum diatur -> tampilkan jendela (ada banner "Atur alamat")
        _pauseItem.Click += (_, _) => _host.SetPaused(!_host.IsPaused);
        var exit = new ToolStripMenuItem("Keluar");
        exit.Click += (_, _) => ExitApp();
        menu.Items.AddRange(new ToolStripItem[] { open, openWeb, _statusItem, new ToolStripSeparator(), _pauseItem, new ToolStripSeparator(), exit });

        _tray = new NotifyIcon
        {
            Icon = BrandIcon.Tray(TrayState.Waiting),
            Text = "Scanner Bridge",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowMain();

        _host.StateChanged += UpdateTray;
        _host.ScannerStateTransition += OnTransition;
        single.ListenForShow(() => { try { _sync.BeginInvoke(ShowMain); } catch { } });

        _host.Start();
        UpdateTray();

        if (!startMinimized || _host.Scanners.Count == 0) ShowMain();

        // Satu langkah dari boot ke siap pakai: bridge sudah aktif, lalu halaman Absensi dibuka.
        if (store.Current.OpenWebAppOnStart) _host.OpenWebApp();
    }

    private void ShowMain()
    {
        if (_exiting) return;
        if (!_main.Visible) _main.Show();
        if (_main.WindowState == FormWindowState.Minimized) _main.WindowState = FormWindowState.Normal;
        _main.Activate();
        _main.BringToFront();
    }

    private void OnMainClosing(object? sender, FormClosingEventArgs e)
    {
        if (_exiting || e.CloseReason != CloseReason.UserClosing) return;

        e.Cancel = true;
        _main.Hide();

        if (!_hintShown)
        {
            _hintShown = true;
            _tray.ShowBalloonTip(4000, "Scanner Bridge tetap berjalan",
                "Scanner tetap bisa dipakai. Klik ikon di dekat jam untuk membuka lagi, atau pilih Keluar untuk menghentikan.", ToolTipIcon.Info);
        }
    }

    private void OnTransition(ScannerSnapshot s)
    {
        if (_main.Visible) return; // jendela terbuka: perubahan sudah terlihat di daftar
        var ready = s.State == ScannerState.Ready;
        _tray.ShowBalloonTip(3000, "Scanner Bridge", $"{s.Entry.Name} {(ready ? "terhubung" : "terputus")}.",
            ready ? ToolTipIcon.Info : ToolTipIcon.Warning);
    }

    private void UpdateTray()
    {
        var ready = _host.Scanners.Count(s => s.State == ScannerState.Ready);

        var state = _host.ServerStatus switch
        {
            ServerStatus.Stopped => TrayState.Paused,
            ServerStatus.Running => ready > 0 ? TrayState.Ready : TrayState.Waiting,
            _ => TrayState.Problem,
        };

        _tray.Icon = BrandIcon.Tray(state);

        var text = state switch
        {
            TrayState.Paused => "Dijeda",
            TrayState.Problem => "Server bermasalah",
            _ => $"{ready} scanner siap · {_host.ClientCount} browser",
        };
        _statusItem.Text = text;
        _pauseItem.Text = _host.IsPaused ? "Lanjutkan" : "Jeda";
        _tray.Text = ("Scanner Bridge: " + text).Length > 63 ? "Scanner Bridge" : "Scanner Bridge: " + text; // batas NotifyIcon 63 karakter
    }

    private void ExitApp()
    {
        _exiting = true;
        _tray.Visible = false;
        _tray.Dispose();
        _main.Close();
        _host.Dispose();
        _sync.Dispose();
        ExitThread();
    }
}

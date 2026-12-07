using ScannerBridge.Bluetooth;
using ScannerBridge.Discovery;
using ScannerBridge.Hosting;
using ScannerBridge.Logging;
using ScannerBridge.Mapping;
using ScannerBridge.RawInput;
using ScannerBridge.Scanning;

namespace ScannerBridge.Ui;

/// <summary>
/// Wizard "Tambah scanner" -- menggantikan langkah manual di README lama
/// (pairing lewat Pengaturan Windows, jalankan --discover, salin nomor
/// device, jalankan --assign).
///
///   Siapkan  -> Pilih perangkat Bluetooth -> Menghubungkan -> Selesai
///      \________________________________________________/
///       "Sudah terpasang / USB" langsung ke Selesai (mode scan)
///
/// Cara aplikasi menentukan device Windows milik scanner itu:
///   - Baru dipasangkan di sini: bandingkan daftar device Windows sebelum
///     dan sesudah pairing, ambil keyboard BARU (otomatis).
///   - Sudah terpasang sebelumnya / USB: operator scan satu barcode, device
///     yang mengirim rentetan tombol secepat scanner yang dipilih. Manusia
///     mengetik di keyboard laptop tidak akan lolos (ScanBurstDetector).
/// </summary>
internal sealed class PairingDialog : DialogBase
{
    private enum Step { Prepare, Pick, Connecting, Finish }

    private const string BluetoothHidUuid = "00001124-0000-1000-8000-00805f9b34fb";

    private readonly BridgeHost _host;
    private readonly Dictionary<Step, Panel> _panels = new();
    private readonly Panel _stepHost = new() { Dock = DockStyle.Fill };
    private readonly Panel _footer = new() { Dock = DockStyle.Bottom, BackColor = Theme.Surface };
    private readonly ScanBurstDetector _burst = new();
    private readonly CancellationTokenSource _cts = new();

    // Prepare
    private readonly Label _btStatus = UiKit.Label("", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _btFix = new("Nyalakan Bluetooth", ButtonKind.Secondary) { Visible = false };
    private readonly FlatButton _btSettings = new("Buka pengaturan Bluetooth", ButtonKind.Ghost) { Visible = false };
    private readonly FlatButton _search = new("Cari scanner Bluetooth", ButtonKind.Primary);
    private readonly FlatButton _viaScan = new("Scanner sudah terpasang / USB: hubungkan lewat scan", ButtonKind.Secondary);

    // Pick
    private readonly ListView _list = new();
    private readonly Label _pickHint = UiKit.Label("Mencari perangkat di sekitar…", Theme.Caption, Theme.TextMuted);
    private readonly FlatButton _connect = new("Hubungkan", ButtonKind.Primary) { Enabled = false };

    // Connecting
    private readonly Label _connStatus = UiKit.Label("", Theme.Body, Theme.TextSecondary);
    private readonly ProgressBar _progress = new() { Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30 };
    private readonly FlowLayoutPanel _connButtons = new() { AutoSize = true, Visible = false, BackColor = Color.Transparent };

    // Finish
    private readonly Label _finishTitle = UiKit.Label("", Theme.Section);
    private readonly Label _finishText = UiKit.Label("", Theme.Body, Theme.TextSecondary);
    private readonly TextBox _name = new();
    private readonly Label _testResult = UiKit.Label("", Theme.BodyStrong, Theme.Success);
    private readonly FlatButton _done = new("Selesai", ButtonKind.Primary) { Enabled = false };

    private readonly FlatButton _back = new("Kembali") { Visible = false };
    private readonly FlatButton _cancel = new("Batal");

    private BluetoothDeviceItem? _selected;
    private bool _claimMode;
    private string? _assignedId;
    private bool _createdNew;
    private Step _step;

    public PairingDialog(BridgeHost host) : base("Tambah scanner", 640, 580)
    {
        _host = host;

        BuildFooter();
        Controls.Add(_stepHost);
        Controls.Add(_footer);
        _stepHost.BringToFront();

        BuildPrepare();
        BuildPick();
        BuildConnecting();
        BuildFinish();

        host.Bluetooth.DeviceChanged += OnDeviceChanged;
        host.Bluetooth.DeviceRemoved += OnDeviceRemoved;
        host.StateChanged += OnHostStateChanged;
        host.Listener.UnmappedKeyDown += OnUnmappedKeyDown;
        host.ScanReceived += OnScanReceived;

        FormClosing += OnClosing;
        Shown += async (_, _) => { ShowStep(Step.Prepare); await RefreshAdapterAsync(); };
    }

    // ------------------------------------------------------------ layout

    private Panel NewPanel(Step step)
    {
        var p = new Panel { Dock = DockStyle.Fill, Padding = new Padding(LogicalToDeviceUnits(28)), Visible = false, BackColor = Theme.Background };
        _panels[step] = p;
        _stepHost.Controls.Add(p);
        return p;
    }

    private static FlowLayoutPanel Column() => new()
    {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoScroll = false,
        BackColor = Color.Transparent,
    };

    private void BuildFooter()
    {
        _footer.Height = LogicalToDeviceUnits(72);
        _footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, 0, _footer.Width, 0);
        };

        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(LogicalToDeviceUnits(20), LogicalToDeviceUnits(12), LogicalToDeviceUnits(20), 0),
            BackColor = Color.Transparent,
        };
        _cancel.Margin = new Padding(LogicalToDeviceUnits(8), 0, 0, 0);
        _back.Margin = new Padding(LogicalToDeviceUnits(8), 0, 0, 0);
        flow.Controls.AddRange([_cancel, _back]);
        _footer.Controls.Add(flow);

        _cancel.Click += (_, _) => Close();
        _back.Click += OnBack;
    }

    private void BuildPrepare()
    {
        var col = Column();
        col.Controls.Add(UiKit.Label("Siapkan scanner", Theme.Section));
        col.Controls.Add(Space(8));
        col.Controls.Add(UiKit.Paragraph(this,
            "1.  Nyalakan scanner.\r\n2.  Aktifkan mode pairing Bluetooth (biasanya lampu biru berkedip; lihat buku panduan scanner).\r\n3.  Dekatkan scanner ke komputer ini.",
            560));
        col.Controls.Add(Space(20));
        col.Controls.Add(_btStatus);
        col.Controls.Add(Space(8));
        var fixRow = new FlowLayoutPanel { AutoSize = true, BackColor = Color.Transparent };
        fixRow.Controls.AddRange([_btFix, _btSettings]);
        col.Controls.Add(fixRow);
        col.Controls.Add(Space(24));
        col.Controls.Add(_search);
        col.Controls.Add(Space(8));
        col.Controls.Add(_viaScan);

        _btFix.Click += async (_, _) =>
        {
            _btFix.Enabled = false;
            if (!await _host.Bluetooth.TryTurnOnAsync()) OpenBluetoothSettings();
            _btFix.Enabled = true;
            await RefreshAdapterAsync();
        };
        _btSettings.Click += (_, _) => OpenBluetoothSettings();
        _search.Click += (_, _) => ShowStep(Step.Pick);
        _viaScan.Click += (_, _) => { _selected = null; EnterFinish(claim: true, devicePath: null); };

        NewPanel(Step.Prepare).Controls.Add(col);
    }

    private void BuildPick()
    {
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.HideSelection = false;
        _list.MultiSelect = false;
        _list.Font = Theme.Body;
        _list.BorderStyle = BorderStyle.FixedSingle;
        _list.Dock = DockStyle.Fill;
        _list.Columns.Add("Perangkat", LogicalToDeviceUnits(330));
        _list.Columns.Add("Status", LogicalToDeviceUnits(210));
        _list.SelectedIndexChanged += (_, _) => UpdateConnectEnabled();
        _list.DoubleClick += (_, _) => { if (_connect.Enabled) _connect.PerformClick(); };
        _connect.Click += async (_, _) => await BeginConnectAsync();

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Color.Transparent };
        top.Controls.Add(UiKit.Label("Pilih scanner Anda", Theme.Section));
        top.Controls.Add(Space(4));
        top.Controls.Add(_pickHint);
        top.Controls.Add(Space(10));

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, BackColor = Color.Transparent, Padding = new Padding(0, LogicalToDeviceUnits(12), 0, 0) };
        bottom.Controls.Add(_connect);

        var panel = NewPanel(Step.Pick);
        panel.Controls.Add(_list);
        panel.Controls.Add(top);
        panel.Controls.Add(bottom);
        _list.BringToFront();
    }

    private void BuildConnecting()
    {
        _progress.Width = LogicalToDeviceUnits(560);
        _progress.Height = LogicalToDeviceUnits(8);
        _connStatus.MaximumSize = new Size(LogicalToDeviceUnits(560), 0);

        var retry = new FlatButton("Coba lagi", ButtonKind.Primary);
        var back = new FlatButton("Pilih perangkat lain");
        retry.Click += async (_, _) => await BeginConnectAsync();
        back.Click += (_, _) => ShowStep(Step.Pick);
        _connButtons.Controls.AddRange([retry, back]);

        var col = Column();
        col.Controls.Add(UiKit.Label("Menghubungkan…", Theme.Section));
        col.Controls.Add(Space(12));
        col.Controls.Add(_connStatus);
        col.Controls.Add(Space(16));
        col.Controls.Add(_progress);
        col.Controls.Add(Space(16));
        col.Controls.Add(_connButtons);
        NewPanel(Step.Connecting).Controls.Add(col);
    }

    private void BuildFinish()
    {
        _name.Font = Theme.Body;
        _name.MaxLength = ConfigStore.MaxNameLength;
        _name.Width = LogicalToDeviceUnits(360);
        _finishText.MaximumSize = new Size(LogicalToDeviceUnits(560), 0);
        _testResult.MaximumSize = new Size(LogicalToDeviceUnits(560), 0);

        _done.Click += (_, _) => FinishAndClose();

        var warn = UiKit.Paragraph(this,
            "Catatan: scan percobaan diteruskan ke halaman Absensi kalau halaman itu sedang terbuka. Kartu siswa asli yang di-scan akan tercatat absensinya.",
            560, Theme.Caption, Theme.Warning);

        var col = Column();
        col.Controls.Add(_finishTitle);
        col.Controls.Add(Space(8));
        col.Controls.Add(_finishText);
        col.Controls.Add(Space(20));
        col.Controls.Add(UiKit.Label("Nama scanner (mis. Meja Guru Piket)", Theme.BodyStrong));
        col.Controls.Add(Space(4));
        col.Controls.Add(_name);
        col.Controls.Add(Space(20));
        col.Controls.Add(_testResult);
        col.Controls.Add(Space(8));
        col.Controls.Add(warn);
        col.Controls.Add(Space(20));
        col.Controls.Add(_done);
        NewPanel(Step.Finish).Controls.Add(col);
    }

    private Control Space(int logical) => new Panel { Height = LogicalToDeviceUnits(logical), Width = 1, Margin = new Padding(0), BackColor = Color.Transparent };

    // ------------------------------------------------------------ navigasi

    private void ShowStep(Step step)
    {
        _step = step;
        foreach (var (s, p) in _panels) p.Visible = s == step;

        _back.Visible = step is Step.Pick;

        if (step == Step.Pick)
        {
            _claimMode = false;
            _list.Items.Clear();
            _selected = null;
            UpdateConnectEnabled();
            _pickHint.Text = "Mencari perangkat di sekitar… Pastikan scanner dalam mode pairing.";
            _host.Bluetooth.StartDiscovery();
        }
        else
        {
            _host.Bluetooth.StopDiscovery();
        }
    }

    private void OnBack(object? sender, EventArgs e)
    {
        if (_step == Step.Pick) ShowStep(Step.Prepare);
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        _cts.Cancel();
        _host.Bluetooth.StopDiscovery();
        _host.Bluetooth.DeviceChanged -= OnDeviceChanged;
        _host.Bluetooth.DeviceRemoved -= OnDeviceRemoved;
        _host.StateChanged -= OnHostStateChanged;
        _host.Listener.UnmappedKeyDown -= OnUnmappedKeyDown;
        _host.ScanReceived -= OnScanReceived;

        // Dibatalkan sebelum "Selesai": entri yang barusan dibuat dialog ini dihapus lagi.
        if (DialogResult != DialogResult.OK && _assignedId is not null && _createdNew)
        {
            _host.Store.RemoveScanner(_assignedId);
        }
    }

    // ------------------------------------------------------------ Bluetooth

    private async Task RefreshAdapterAsync()
    {
        var state = await _host.Bluetooth.GetAdapterStateAsync();
        if (IsDisposed) return;

        switch (state)
        {
            case BluetoothAdapterState.On:
                _btStatus.Text = "✓ Bluetooth komputer ini aktif.";
                _btStatus.ForeColor = Theme.Success;
                _btFix.Visible = _btSettings.Visible = false;
                _search.Enabled = true;
                break;
            case BluetoothAdapterState.Off:
                _btStatus.Text = "✕ Bluetooth komputer ini mati. Nyalakan dulu untuk mencari scanner.";
                _btStatus.ForeColor = Theme.Warning;
                _btFix.Visible = _btSettings.Visible = true;
                _search.Enabled = false;
                break;
            case BluetoothAdapterState.NotAvailable:
                _btStatus.Text = "✕ Komputer ini tidak punya Bluetooth. Pasang adaptor Bluetooth USB, atau gunakan scanner USB (tombol di bawah).";
                _btStatus.ForeColor = Theme.Danger;
                _btFix.Visible = false;
                _btSettings.Visible = true;
                _search.Enabled = false;
                break;
            default:
                _btStatus.Text = "Status Bluetooth tidak bisa dibaca. Anda tetap bisa mencoba mencari scanner.";
                _btStatus.ForeColor = Theme.TextSecondary;
                _btFix.Visible = false;
                _btSettings.Visible = true;
                _search.Enabled = true;
                break;
        }
    }

    private void OnHostStateChanged()
    {
        if (_step == Step.Prepare) _ = RefreshAdapterAsync();
    }

    private static void OpenBluetoothSettings()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
        }
        catch
        {
            // Pengaturan tidak tersedia -- operator bisa membukanya manual
        }
    }

    private void OnDeviceChanged(BluetoothDeviceItem item) => Theme.OnUi(this, () =>
    {
        if (_step != Step.Pick) return;

        var existing = _list.Items.Cast<ListViewItem>().FirstOrDefault(i => ((BluetoothDeviceItem)i.Tag!).Id == item.Id);
        var status = StatusText(item);

        if (existing is null)
        {
            var row = new ListViewItem(item.Name) { Tag = item };
            row.SubItems.Add(status);
            // Perangkat yang belum terpasang (kemungkinan besar scanner baru) ditaruh di atas.
            _list.Items.Insert(item.IsPaired ? _list.Items.Count : 0, row);
        }
        else
        {
            existing.Tag = item;
            existing.Text = item.Name;
            existing.SubItems[1].Text = status;
        }

        _pickHint.Text = "Pilih scanner dari daftar, lalu tekan Hubungkan.";
        UpdateConnectEnabled();
    });

    private void OnDeviceRemoved(string id) => Theme.OnUi(this, () =>
    {
        var existing = _list.Items.Cast<ListViewItem>().FirstOrDefault(i => ((BluetoothDeviceItem)i.Tag!).Id == id);
        if (existing is not null) _list.Items.Remove(existing);
        UpdateConnectEnabled();
    });

    private bool IsRegistered(BluetoothDeviceItem item) =>
        item.Address is not null &&
        _host.Store.Current.Scanners.Any(s => string.Equals(s.BluetoothAddress, item.Address, StringComparison.OrdinalIgnoreCase));

    private string StatusText(BluetoothDeviceItem item)
    {
        if (IsRegistered(item)) return "Sudah terdaftar";
        return item.IsPaired ? "Sudah terpasang di Windows" : "Siap dipasangkan";
    }

    private void UpdateConnectEnabled()
    {
        var item = _list.SelectedItems.Count > 0 ? (BluetoothDeviceItem)_list.SelectedItems[0].Tag! : null;
        _connect.Enabled = item is not null && !IsRegistered(item);
    }

    // ------------------------------------------------------------ pairing

    private async Task BeginConnectAsync()
    {
        if (_step == Step.Pick)
        {
            if (_list.SelectedItems.Count == 0) return;
            _selected = (BluetoothDeviceItem)_list.SelectedItems[0].Tag!;
        }
        if (_selected is null) return;

        var device = _selected;
        ShowStep(Step.Connecting);
        _connButtons.Visible = false;
        _progress.Visible = true;

        // Snapshot SEBELUM pairing: device baru dicari lewat selisih daftar.
        var before = DiscoveryService.EnumerateAll().Select(d => d.DevicePath).ToList();

        if (device.IsPaired)
        {
            // Sudah terpasang di Windows: tidak ada device "baru" yang bisa dibandingkan -> mode scan.
            EnterFinish(claim: true, devicePath: null);
            return;
        }

        SetConnecting($"Memasangkan dengan {device.Name}…");
        var outcome = await _host.Bluetooth.PairAsync(device, PromptAsync);
        if (IsDisposed) return;

        if (!outcome.Success)
        {
            ShowConnectError(outcome.Message);
            return;
        }

        SetConnecting("Berhasil dipasangkan. Menunggu Windows mengenali scanner… (sampai 20 detik)");
        var path = await WaitForNewKeyboardAsync(before, TimeSpan.FromSeconds(20));
        if (IsDisposed) return;

        EnterFinish(claim: path is null, devicePath: path);
    }

    private void SetConnecting(string text)
    {
        _connStatus.Text = text;
        _connStatus.ForeColor = Theme.TextSecondary;
    }

    private void ShowConnectError(string message)
    {
        _progress.Visible = false;
        _connStatus.Text = "✕ " + message;
        _connStatus.ForeColor = Theme.Danger;
        _connButtons.Visible = true;
    }

    private Task<string?> PromptAsync(PairingPrompt prompt)
    {
        var tcs = new TaskCompletionSource<string?>();
        Theme.OnUi(this, () =>
        {
            try
            {
                switch (prompt.Kind)
                {
                    case PairingPromptKind.EnterPin:
                        tcs.SetResult(PromptDialog.Ask(this, "PIN scanner",
                            "Scanner meminta PIN. Kebanyakan scanner memakai 0000 atau 1234:", "0000", 16));
                        break;
                    case PairingPromptKind.ConfirmPin:
                        tcs.SetResult(MessageBox.Show(this, $"Apakah PIN ini sama dengan yang tampil di scanner?\r\n\r\n{prompt.Pin}",
                            "Konfirmasi pairing", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes ? "" : null);
                        break;
                    default:
                        MessageBox.Show(this, $"Ketik PIN berikut di scanner lalu tekan Enter:\r\n\r\n{prompt.Pin}",
                            "PIN pairing", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        tcs.SetResult("");
                        break;
                }
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    /// <summary>Cari keyboard HID baru (hasil pairing) sampai <paramref name="timeout"/>. Null kalau tidak ada atau ambigu.</summary>
    private async Task<string?> WaitForNewKeyboardAsync(IReadOnlyCollection<string> before, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until && !_cts.IsCancellationRequested)
        {
            var found = DeviceDiff.FindNewKeyboards(before, DiscoveryService.EnumerateAll(), _host.Store.Current);

            if (found.Count > 1)
            {
                // Ada beberapa: utamakan yang berupa Bluetooth HID.
                var bt = found.Where(d => d.DevicePath.Contains(BluetoothHidUuid, StringComparison.OrdinalIgnoreCase)).ToList();
                if (bt.Count > 0) found = bt;
            }

            if (found.Count == 1) return found[0].DevicePath;
            if (found.Count > 1)
            {
                Log.Info("Lebih dari satu keyboard baru terdeteksi setelah pairing; operator diminta scan untuk memastikan.");
                return null;
            }

            try { await Task.Delay(500, _cts.Token); } catch (OperationCanceledException) { return null; }
        }

        return null;
    }

    // ------------------------------------------------------------ selesai

    private void EnterFinish(bool claim, string? devicePath)
    {
        _claimMode = claim;
        ShowStep(Step.Finish);
        _burst.Reset();
        _testResult.Text = "";

        if (devicePath is not null) AssignPath(devicePath);

        UpdateFinishUi();
    }

    private void AssignPath(string path)
    {
        var existingIds = _host.Store.Current.Scanners.Select(s => s.Id).ToHashSet();
        var entry = _host.Store.AddOrUpdateScanner(path, null, _selected?.Address, _selected?.Name);

        _assignedId = entry.Id;
        _createdNew = !existingIds.Contains(entry.Id);
        _name.Text = entry.Name;
        _claimMode = false;
        _host.RefreshNow();
    }

    private void UpdateFinishUi()
    {
        if (_assignedId is not null)
        {
            _finishTitle.Text = "✓ Scanner terhubung";
            _finishTitle.ForeColor = Theme.Success;
            _finishText.Text = "Beri nama yang mudah dikenali, lalu tekan Selesai. Anda bisa mencoba scan sekarang untuk memastikan.";
            _done.Enabled = true;
            _testResult.Text = "Menunggu percobaan scan…";
            _testResult.ForeColor = Theme.TextMuted;
        }
        else
        {
            _finishTitle.Text = _selected is null ? "Hubungkan lewat scan" : $"Hampir selesai: {_selected.Name}";
            _finishTitle.ForeColor = Theme.Text;
            _finishText.Text = "Scan satu barcode apa saja dengan scanner ini, untuk memberi tahu aplikasi mana perangkatnya. Mengetik di keyboard komputer tidak akan terhitung.";
            _done.Enabled = false;
            _testResult.Text = "Menunggu scan…";
            _testResult.ForeColor = Theme.Primary;
        }
    }

    private void OnUnmappedKeyDown(IntPtr hDevice, DateTime utc)
    {
        if (_step != Step.Finish || !_claimMode || _assignedId is not null) return;
        if (!_burst.Feed((long)hDevice, utc)) return;

        var path = RawInputListener.PathOf(hDevice);
        if (path is null) return;

        AssignPath(path);
        UpdateFinishUi();
        _testResult.Text = "✓ Scanner terdeteksi. Scan lagi untuk memastikan teksnya terbaca.";
        _testResult.ForeColor = Theme.Success;
    }

    private void OnScanReceived(ScanCompletedEventArgs args)
    {
        if (_step != Step.Finish || args.ScannerId != _assignedId) return;
        _testResult.Text = $"✓ Terbaca: {Log.Mask(args.Text)}";
        _testResult.ForeColor = Theme.Success;
    }

    private void FinishAndClose()
    {
        if (_assignedId is null) return;

        var name = _name.Text.Trim();
        if (name.Length > 0) _host.Store.RenameScanner(_assignedId, name);
        _host.RefreshNow();

        DialogResult = DialogResult.OK;
        Close();
    }
}

using ScannerBridge.Bluetooth;
using ScannerBridge.Discovery;
using ScannerBridge.Logging;
using ScannerBridge.Mapping;
using ScannerBridge.Networking;
using ScannerBridge.RawInput;

namespace ScannerBridge.Hosting;

public enum ServerStatus
{
    Stopped,
    Running,
    PortInUse,
    Error,
}

/// <summary>Satu baris scanner untuk UI: entri config + status terkini.</summary>
public sealed record ScannerSnapshot(
    ScannerEntry Entry,
    ScannerState State,
    bool? BluetoothConnected,
    DateTime? LastScanLocal,
    bool LastScanHadNoBrowser);

/// <summary>
/// Orkestrator: menggabungkan ConfigStore, RawInputListener, server
/// WebSocket, dan BluetoothService, lalu mengekspos SATU status yang
/// dibaca UI. Aturan thread:
///   - Dibuat DAN dipakai dari UI thread (RawInputWindow butuh message loop).
///   - Event dari thread lain (server, Bluetooth, timer scan) dipindah ke UI
///     thread lewat <c>post</c>, sehingga seluruh state di kelas ini hanya
///     berubah di UI thread dan UI boleh membacanya tanpa lock.
///   - Satu-satunya pengecualian: <see cref="_announce"/>, dibaca server dari
///     thread lain, jadi selalu ditukar sebagai satu referensi utuh.
///
/// Tidak ada logic absensi di sini: bridge hanya mengantar teks QR mentah
/// (AttendanceService di server Next.js tetap satu-satunya yang memutuskan).
/// </summary>
public sealed class BridgeHost : IDisposable
{
    private readonly Action<Action> _post;
    private readonly Dictionary<string, (DateTime Time, bool NoBrowser)> _lastScan = new();
    private readonly HashSet<string> _dismissedOrigins = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };

    private IReadOnlyList<ScannerAnnounce> _announce = [];
    private Dictionary<string, ScannerState> _lastStates = new();
    private int _tick;
    private bool _paused;
    private bool _firstRefreshDone;
    private bool _btPollRunning;
    private string? _trackedKey;

    public ConfigStore Store { get; }
    public RawInputListener Listener { get; }
    public LocalWebSocketServer Server { get; }
    public BluetoothService Bluetooth { get; } = new();

    public ServerStatus ServerStatus { get; private set; } = ServerStatus.Stopped;
    public string? ServerMessage { get; private set; }
    public int ClientCount { get; private set; }
    public BluetoothAdapterState AdapterState { get; private set; } = BluetoothAdapterState.Unknown;
    public IReadOnlyList<ScannerSnapshot> Scanners { get; private set; } = [];
    public IReadOnlyList<string> PendingOrigins => _pending.ToList();
    public bool IsPaused => _paused;

    private readonly List<string> _pending = [];

    /// <summary>Status apa pun berubah (daftar scanner, server, Bluetooth, permintaan situs). Selalu di UI thread.</summary>
    public event Action? StateChanged;

    /// <summary>Satu scan diterima dari scanner terdaftar. UI thread.</summary>
    public event Action<ScanCompletedEventArgs>? ScanReceived;

    /// <summary>Scanner berpindah Siap/Tidak terhubung (bukan pada pembacaan pertama). UI thread.</summary>
    public event Action<ScannerSnapshot>? ScannerStateTransition;

    public BridgeHost(ConfigStore store, Action<Action> post)
    {
        Store = store;
        _post = post;

        Listener = new RawInputListener(store);
        Server = new LocalWebSocketServer(store, () => _announce);

        Listener.ScanCompleted += OnScanCompleted;
        Server.ClientCountChanged += count => _post(() =>
        {
            ClientCount = count;
            StateChanged?.Invoke();
        });
        Server.OriginBlocked += origin => _post(() => OnOriginBlocked(origin));
        Bluetooth.ConnectionChanged += (_, _) => _post(RefreshNow);
        store.Changed += _ => _post(RefreshNow);

        _timer.Tick += (_, _) => OnTimer();
    }

    // ------------------------------------------------------------ lifecycle

    public void Start()
    {
        StartServer();
        RefreshNow();
        _ = PollBluetoothAsync();
        _timer.Start();
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (paused) Server.Stop(); else StartServer();
        if (paused)
        {
            ServerStatus = ServerStatus.Stopped;
            ServerMessage = "Dijeda. Scan tidak diteruskan ke halaman web.";
            ClientCount = 0;
        }
        StateChanged?.Invoke();
    }

    /// <summary>Dipanggil setelah port/token diubah di Pengaturan.</summary>
    public void RestartServer()
    {
        Server.Stop();
        if (!_paused) StartServer();
        StateChanged?.Invoke();
    }

    private void StartServer()
    {
        try
        {
            Server.Start();
            ServerStatus = ServerStatus.Running;
            ServerMessage = null;
        }
        catch (PortInUseException ex)
        {
            ServerStatus = ServerStatus.PortInUse;
            ServerMessage = $"Port {ex.Port} sedang dipakai aplikasi lain. Tutup Scanner Bridge versi lama (scanner-bridge.exe --serve) atau ganti port di Pengaturan.";
            Log.Error(ServerMessage);
        }
        catch (Exception ex)
        {
            ServerStatus = ServerStatus.Error;
            ServerMessage = $"Server lokal gagal dimulai: {ex.Message}";
            Log.Error(ServerMessage);
        }
    }

    // ------------------------------------------------------------ halaman Absensi

    /// <summary>
    /// Buka alamat halaman Absensi (Pengaturan) di browser bawaan. False kalau
    /// belum diatur atau browser tidak bisa dibuka. Browser yang dibuka lebih
    /// dulu dari bridge pun tidak masalah: client web menyambung ulang otomatis.
    /// </summary>
    public bool OpenWebApp()
    {
        var url = Store.Current.WebAppUrl;
        if (string.IsNullOrEmpty(url)) return false;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            Log.Info($"Membuka halaman Absensi: {url}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Gagal membuka halaman Absensi: {ex.Message}");
            return false;
        }
    }

    // ------------------------------------------------------------ situs

    private void OnOriginBlocked(string origin)
    {
        var normalized = ConfigStore.NormalizeOrigin(origin) ?? origin;
        if (_dismissedOrigins.Contains(normalized) || _pending.Contains(normalized, StringComparer.OrdinalIgnoreCase)) return;
        _pending.Add(normalized);
        StateChanged?.Invoke();
    }

    public void ApproveOrigin(string origin)
    {
        _pending.RemoveAll(o => string.Equals(o, origin, StringComparison.OrdinalIgnoreCase));
        if (Store.AllowOrigin(origin)) Log.Info($"Situs diizinkan: {origin}");
        StateChanged?.Invoke();
    }

    /// <summary>"Abaikan": tidak diizinkan dan tidak ditanyakan lagi sampai aplikasi dibuka ulang.</summary>
    public void DismissOrigin(string origin)
    {
        _dismissedOrigins.Add(origin);
        _pending.RemoveAll(o => string.Equals(o, origin, StringComparison.OrdinalIgnoreCase));
        StateChanged?.Invoke();
    }

    // ------------------------------------------------------------ scan

    private void OnScanCompleted(ScanCompletedEventArgs args)
    {
        // Dipanggil dari thread timer/UI. Siaran langsung (tanpa menunggu UI
        // thread) supaya latensi scan tetap minimal.
        var noBrowser = Server.ConnectedClientCount == 0;
        Log.Info($"[SCAN] {args.ScannerName}: {Log.Mask(args.Text)}" +
                 (noBrowser ? " -- TIDAK ADA browser tersambung, scan tidak diterima halaman web." : ""));

        if (!_paused)
        {
            _ = Server.BroadcastScanAsync(new ScanBroadcast(args.ScannerId, args.ScannerName, args.Text, args.TimestampUtc));
        }

        _post(() =>
        {
            _lastScan[args.ScannerId] = (DateTime.Now, noBrowser || _paused);
            ScanReceived?.Invoke(args);
            RefreshNow();
        });
    }

    // ------------------------------------------------------------ status

    private void OnTimer()
    {
        RefreshNow();

        // Bluetooth: baca adapter tiap ~6 detik dan jaring pengaman status koneksi.
        if (++_tick % 3 == 0) _ = PollBluetoothAsync();
    }

    private async Task PollBluetoothAsync()
    {
        if (_btPollRunning) return;
        _btPollRunning = true;
        try
        {
            var state = await Bluetooth.GetAdapterStateAsync();
            Bluetooth.Poll();
            _post(() =>
            {
                if (state != AdapterState)
                {
                    AdapterState = state;
                    StateChanged?.Invoke();
                }
            });
        }
        finally
        {
            _btPollRunning = false;
        }
    }

    /// <summary>Hitung ulang status semua scanner sekarang. Murah: dua syscall + pencocokan string.</summary>
    public void RefreshNow()
    {
        var config = Store.Current;

        // Daftar alamat BT yang perlu dipantau berubah -> sinkronkan (sekali, bukan tiap tick).
        var addresses = config.Scanners.Select(s => s.BluetoothAddress).Where(a => a is not null).Cast<string>().OrderBy(a => a).ToList();
        var key = string.Join(',', addresses);
        if (key != _trackedKey)
        {
            _trackedKey = key;
            _ = Bluetooth.TrackAsync(addresses);
        }

        HashSet<string> present;
        try
        {
            present = DiscoveryService.EnumerateAll().Select(d => d.DevicePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Log.Debug($"Enumerasi device gagal: {ex.Message}");
            present = [];
        }

        var snapshots = config.Scanners.Select(entry =>
        {
            bool? bt = entry.BluetoothAddress is null ? null : Bluetooth.GetConnected(entry.BluetoothAddress);
            var state = ScannerStateResolver.Resolve(present.Contains(entry.DevicePath), bt);
            _lastScan.TryGetValue(entry.Id, out var last);
            return new ScannerSnapshot(entry, state, bt, last.Time == default ? null : last.Time, last.NoBrowser);
        }).ToList();

        // Transisi Siap <-> tidak (bukan pada pembacaan pertama, supaya tidak ada notifikasi palsu saat start).
        var newStates = snapshots.ToDictionary(s => s.Entry.Id, s => s.State);
        var transitions = new List<ScannerSnapshot>();
        if (_firstRefreshDone)
        {
            foreach (var s in snapshots)
            {
                if (_lastStates.TryGetValue(s.Entry.Id, out var before) && (before == ScannerState.Ready) != (s.State == ScannerState.Ready))
                    transitions.Add(s);
            }
        }

        var announce = snapshots.Select(s => new ScannerAnnounce(s.Entry.Id, s.Entry.Name, s.State == ScannerState.Ready)).ToList();
        var announceChanged = !announce.SequenceEqual(_announce);

        var changed = announceChanged
                      || !newStates.OrderBy(k => k.Key).SequenceEqual(_lastStates.OrderBy(k => k.Key))
                      || snapshots.Count != Scanners.Count;

        _lastStates = newStates;
        _firstRefreshDone = true;
        Scanners = snapshots;

        if (announceChanged)
        {
            _announce = announce; // tukar referensi utuh -- dibaca thread server
            _ = Server.BroadcastScannersAsync();
        }

        foreach (var t in transitions)
        {
            Log.Info($"{t.Entry.Name}: {(t.State == ScannerState.Ready ? "terhubung" : "terputus")}.");
            ScannerStateTransition?.Invoke(t);
        }

        // Selalu beri tahu UI: "scan terakhir" dan hitungan browser ikut berubah di luar status.
        if (changed || transitions.Count > 0 || _lastScan.Count > 0) StateChanged?.Invoke();
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Dispose();
        Listener.ScanCompleted -= OnScanCompleted;
        Server.Dispose();
        Bluetooth.Dispose();
        Listener.Dispose();
    }
}

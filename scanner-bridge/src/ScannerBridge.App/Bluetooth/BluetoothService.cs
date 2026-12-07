using System.Collections.Concurrent;
using ScannerBridge.Logging;
using ScannerBridge.Mapping;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Foundation;

namespace ScannerBridge.Bluetooth;

public sealed record BluetoothDeviceItem(
    string Id,
    string Name,
    string? Address,
    bool IsPaired,
    bool? IsConnected,
    bool CanPair);

public enum BluetoothAdapterState
{
    Unknown,
    NotAvailable,
    Off,
    On,
}

public enum PairingPromptKind
{
    /// <summary>Perangkat meminta PIN (umumnya scanner: "0000" atau "1234").</summary>
    EnterPin,

    /// <summary>Windows menampilkan PIN dan meminta konfirmasi cocok.</summary>
    ConfirmPin,

    /// <summary>Hanya menampilkan PIN yang harus diketik di perangkat.</summary>
    DisplayPin,
}

public sealed record PairingPrompt(PairingPromptKind Kind, string? Pin);

public sealed record PairOutcome(bool Success, string Message);

/// <summary>
/// Deteksi + pairing Bluetooth Classic lewat WinRT (Windows.Devices.*).
/// Semua event datang dari thread pool -- pemanggil (BridgeHost/dialog)
/// wajib memindahkan ke UI thread sebelum menyentuh kontrol.
///
/// BELUM TERVERIFIKASI di perangkat keras sungguhan (kode ditulis tanpa
/// Windows). Hal yang perlu dicek pertama kali di PC target: (1) scanner
/// muncul di daftar saat mode pairing aktif, (2) PairAsync berhasil tanpa
/// dialog sistem tambahan, (3) apakah scanner meminta PIN.
/// </summary>
public sealed class BluetoothService : IDisposable
{
    // ProtocolId resmi Bluetooth Classic untuk AssociationEndpoint.
    private const string ClassicFilter = "(System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\")";

    private const string PropAddress = "System.Devices.Aep.DeviceAddress";
    private const string PropConnected = "System.Devices.Aep.IsConnected";
    private const string PropPaired = "System.Devices.Aep.IsPaired";
    private const string PropCanPair = "System.Devices.Aep.CanPair";

    private readonly ConcurrentDictionary<string, DeviceInformation> _found = new();
    private readonly ConcurrentDictionary<string, BluetoothDevice> _tracked = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _status = new(StringComparer.OrdinalIgnoreCase);
    private DeviceWatcher? _watcher;
    private bool _disposed;

    public event Action<BluetoothDeviceItem>? DeviceChanged;
    public event Action<string>? DeviceRemoved;

    /// <summary>(alamat "AA:BB:..", terhubung?) -- dari pelacakan scanner terdaftar.</summary>
    public event Action<string, bool>? ConnectionChanged;

    public bool IsDiscovering => _watcher is { Status: DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted };

    // ------------------------------------------------------------ adapter

    public async Task<BluetoothAdapterState> GetAdapterStateAsync()
    {
        try
        {
            var radios = await Radio.GetRadiosAsync();
            var bt = radios.Where(r => r.Kind == RadioKind.Bluetooth).ToList();
            if (bt.Count == 0) return BluetoothAdapterState.NotAvailable;
            return bt.Any(r => r.State == RadioState.On) ? BluetoothAdapterState.On : BluetoothAdapterState.Off;
        }
        catch (Exception ex)
        {
            Log.Debug($"Gagal membaca status adapter Bluetooth: {ex.Message}");
            return BluetoothAdapterState.Unknown;
        }
    }

    /// <summary>Coba menyalakan Bluetooth. False kalau Windows menolak -- UI lalu menawarkan buka Pengaturan.</summary>
    public async Task<bool> TryTurnOnAsync()
    {
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed) return false;

            var radios = await Radio.GetRadiosAsync();
            var any = false;
            foreach (var radio in radios.Where(r => r.Kind == RadioKind.Bluetooth))
            {
                any |= await radio.SetStateAsync(RadioState.On) == RadioAccessStatus.Allowed;
            }
            return any;
        }
        catch (Exception ex)
        {
            Log.Debug($"Gagal menyalakan Bluetooth: {ex.Message}");
            return false;
        }
    }

    // ------------------------------------------------------------ discovery

    public void StartDiscovery()
    {
        if (_disposed || IsDiscovering) return;

        _found.Clear();
        var watcher = DeviceInformation.CreateWatcher(
            ClassicFilter,
            [PropAddress, PropConnected, PropPaired, PropCanPair],
            DeviceInformationKind.AssociationEndpoint);

        watcher.Added += (_, info) =>
        {
            _found[info.Id] = info;
            Raise(info);
        };

        watcher.Updated += (_, update) =>
        {
            if (!_found.TryGetValue(update.Id, out var info)) return;
            info.Update(update);
            Raise(info);
        };

        watcher.Removed += (sender, update) =>
        {
            if (_found.TryRemove(update.Id, out _)) DeviceRemoved?.Invoke(update.Id);
        };

        _watcher = watcher;
        watcher.Start();
        Log.Debug("Pencarian perangkat Bluetooth dimulai.");
    }

    public void StopDiscovery()
    {
        var watcher = _watcher;
        _watcher = null;
        if (watcher is null) return;

        try
        {
            if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                watcher.Stop();
        }
        catch (Exception ex)
        {
            Log.Debug($"Gagal menghentikan pencarian Bluetooth: {ex.Message}");
        }
    }

    private void Raise(DeviceInformation info)
    {
        var item = ToItem(info);
        if (string.IsNullOrWhiteSpace(item.Name)) return; // perangkat tanpa nama tidak berguna bagi operator
        DeviceChanged?.Invoke(item);
    }

    private static BluetoothDeviceItem ToItem(DeviceInformation info)
    {
        info.Properties.TryGetValue(PropAddress, out var address);
        info.Properties.TryGetValue(PropConnected, out var connected);

        return new BluetoothDeviceItem(
            Id: info.Id,
            Name: info.Name ?? "",
            Address: ConfigStore.NormalizeBluetoothAddress(address as string),
            IsPaired: info.Pairing.IsPaired,
            IsConnected: connected as bool?,
            CanPair: info.Pairing.CanPair);
    }

    // ------------------------------------------------------------ pairing

    /// <summary>
    /// Pasangkan perangkat. <paramref name="promptAsync"/> dipanggil kalau
    /// perangkat meminta PIN/konfirmasi; mengembalikan PIN (atau "" untuk
    /// konfirmasi OK), null berarti operator membatalkan.
    /// </summary>
    public async Task<PairOutcome> PairAsync(BluetoothDeviceItem item, Func<PairingPrompt, Task<string?>> promptAsync)
    {
        if (!_found.TryGetValue(item.Id, out var info))
            return new PairOutcome(false, "Perangkat tidak lagi terlihat. Pastikan scanner masih dalam mode pairing, lalu cari lagi.");

        if (info.Pairing.IsPaired) return new PairOutcome(true, "Sudah terpasang di Windows.");
        if (!info.Pairing.CanPair) return new PairOutcome(false, "Perangkat ini tidak bisa dipasangkan dari komputer.");

        var custom = info.Pairing.Custom;

        TypedEventHandler<DeviceInformationCustomPairing, DevicePairingRequestedEventArgs> handler = async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                switch (args.PairingKind)
                {
                    case DevicePairingKinds.ProvidePin:
                        var pin = await promptAsync(new PairingPrompt(PairingPromptKind.EnterPin, null));
                        if (pin is not null) args.Accept(pin); // tidak di-Accept = pairing dibatalkan
                        break;

                    case DevicePairingKinds.ConfirmPinMatch:
                        if (await promptAsync(new PairingPrompt(PairingPromptKind.ConfirmPin, args.Pin)) is not null) args.Accept();
                        break;

                    case DevicePairingKinds.DisplayPin:
                        await promptAsync(new PairingPrompt(PairingPromptKind.DisplayPin, args.Pin));
                        args.Accept();
                        break;

                    default: // ConfirmOnly dan lainnya: scanner "just works"
                        args.Accept();
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Penanganan permintaan pairing gagal: {ex.Message}");
            }
            finally
            {
                deferral.Complete();
            }
        };

        custom.PairingRequested += handler;
        try
        {
            var result = await custom.PairAsync(
                DevicePairingKinds.ConfirmOnly | DevicePairingKinds.DisplayPin |
                DevicePairingKinds.ProvidePin | DevicePairingKinds.ConfirmPinMatch,
                DevicePairingProtectionLevel.Default);

            Log.Info($"Hasil pairing \"{item.Name}\": {result.Status}");
            return Describe(result.Status);
        }
        catch (Exception ex)
        {
            Log.Error($"Pairing \"{item.Name}\" gagal: {ex.Message}");
            return new PairOutcome(false, "Pairing gagal. Coba matikan lalu nyalakan lagi scanner dan ulangi.");
        }
        finally
        {
            custom.PairingRequested -= handler;
        }
    }

    private static PairOutcome Describe(DevicePairingResultStatus status) => status switch
    {
        DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired
            => new PairOutcome(true, "Berhasil dipasangkan."),
        DevicePairingResultStatus.AuthenticationFailure
            => new PairOutcome(false, "PIN salah. Untuk kebanyakan scanner PIN-nya 0000 atau 1234."),
        DevicePairingResultStatus.AuthenticationTimeout or DevicePairingResultStatus.ConnectionRejected
            => new PairOutcome(false, "Scanner tidak merespons. Pastikan masih dalam mode pairing (lampu berkedip), lalu coba lagi."),
        DevicePairingResultStatus.PairingCanceled or DevicePairingResultStatus.RejectedByHandler
            => new PairOutcome(false, "Pairing dibatalkan."),
        DevicePairingResultStatus.OperationAlreadyInProgress
            => new PairOutcome(false, "Windows sedang memproses pairing lain. Tunggu sebentar lalu coba lagi."),
        DevicePairingResultStatus.NoSupportedProfiles
            => new PairOutcome(false, "Perangkat ini tidak mendukung mode keyboard (HID). Atur scanner ke mode Bluetooth HID dulu."),
        DevicePairingResultStatus.AccessDenied
            => new PairOutcome(false, "Windows menolak akses. Coba pasangkan lewat Pengaturan Windows > Bluetooth."),
        _ => new PairOutcome(false, $"Pairing tidak berhasil ({status}). Coba lagi, atau pasangkan lewat Pengaturan Windows."),
    };

    // ------------------------------------------------------------ pelacakan scanner terdaftar

    public bool? GetConnected(string address) => _status.TryGetValue(address, out var v) ? v : null;

    /// <summary>Sinkronkan daftar alamat yang dipantau status koneksinya (scanner terdaftar yang punya alamat BT).</summary>
    public async Task TrackAsync(IReadOnlyCollection<string> addresses)
    {
        if (_disposed) return;

        foreach (var gone in _tracked.Keys.Where(a => !addresses.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList())
        {
            if (_tracked.TryRemove(gone, out var old))
            {
                old.ConnectionStatusChanged -= OnConnectionStatusChanged;
                old.Dispose();
            }
            _status.TryRemove(gone, out _);
        }

        foreach (var address in addresses)
        {
            if (_tracked.ContainsKey(address)) continue;

            try
            {
                var value = Convert.ToUInt64(address.Replace(":", ""), 16);
                var device = await BluetoothDevice.FromBluetoothAddressAsync(value);
                if (device is null) continue;

                device.ConnectionStatusChanged += OnConnectionStatusChanged;
                _tracked[address] = device;
                SetStatus(address, device.ConnectionStatus == BluetoothConnectionStatus.Connected);
            }
            catch (Exception ex)
            {
                Log.Debug($"Gagal memantau {address}: {ex.Message}");
            }
        }
    }

    /// <summary>Baca ulang semua status (jaring pengaman kalau ada event terlewat).</summary>
    public void Poll()
    {
        foreach (var (address, device) in _tracked)
        {
            try
            {
                SetStatus(address, device.ConnectionStatus == BluetoothConnectionStatus.Connected);
            }
            catch
            {
                // objek sudah tidak valid -- akan dibuat ulang saat TrackAsync berikutnya
            }
        }
    }

    private void OnConnectionStatusChanged(BluetoothDevice sender, object args)
    {
        var address = ConfigStore.NormalizeBluetoothAddress(sender.BluetoothAddress.ToString("X12"));
        if (address is not null) SetStatus(address, sender.ConnectionStatus == BluetoothConnectionStatus.Connected);
    }

    private void SetStatus(string address, bool connected)
    {
        var changed = !_status.TryGetValue(address, out var previous) || previous != connected;
        _status[address] = connected;
        if (changed) ConnectionChanged?.Invoke(address, connected);
    }

    public void Dispose()
    {
        _disposed = true;
        StopDiscovery();
        foreach (var (_, device) in _tracked)
        {
            device.ConnectionStatusChanged -= OnConnectionStatusChanged;
            device.Dispose();
        }
        _tracked.Clear();
    }
}

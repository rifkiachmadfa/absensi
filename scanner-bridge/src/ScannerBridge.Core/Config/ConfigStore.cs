using System.Net;
using ScannerBridge.Logging;

namespace ScannerBridge.Mapping;

/// <summary>
/// Satu-satunya pintu untuk MENGUBAH scanner-map.json saat aplikasi berjalan.
///
/// Kenapa ada kelas ini (versi lama: ScannerMapConfig dimutasi langsung dari
/// banyak tempat): sekarang pairing/rename/hapus terjadi SAAT listener
/// Raw Input dan server WebSocket sedang membaca config dari thread lain.
/// Maka dipakai copy-on-write: setiap perubahan membuat salinan baru,
/// menyimpannya ke disk, baru kemudian menukar referensi <see cref="Current"/>.
///
/// ATURAN: objek yang dikembalikan <see cref="Current"/> adalah snapshot
/// READ-ONLY. Jangan dimutasi -- ubah lewat method di kelas ini.
/// </summary>
public sealed class ConfigStore
{
    public const int MaxNameLength = 40;

    private readonly object _gate = new();
    private ScannerMapConfig _current;

    public string Path { get; }

    public ScannerMapConfig Current => Volatile.Read(ref _current);

    /// <summary>Dipanggil SETELAH perubahan tersimpan. Bisa dari thread mana pun.</summary>
    public event Action<ScannerMapConfig>? Changed;

    public ConfigStore(string path, ScannerMapConfig initial)
    {
        Path = path;
        _current = initial.Normalize();
    }

    /// <summary>Buka config di lokasi standar; migrasikan config lama kalau perlu.</summary>
    public static ConfigStore OpenDefault()
    {
        var path = ConfigPaths.ConfigFile;

        if (!File.Exists(path))
        {
            var legacy = ConfigPaths.FindLegacyConfig();
            if (legacy is not null)
            {
                try
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                    File.Copy(legacy, path);
                    Log.Info($"Config lama ditemukan di {legacy} dan disalin ke {path}.");
                }
                catch (Exception ex)
                {
                    Log.Warn($"Gagal menyalin config lama: {ex.Message}");
                }
            }
        }

        return new ConfigStore(path, ScannerMapConfig.LoadOrDefault(path));
    }

    // ------------------------------------------------------------ scanner

    /// <summary>
    /// Daftarkan device sebagai scanner, atau perbarui kalau sudah ada.
    /// Pencocokan berurutan: (1) devicePath sama; (2) alamat Bluetooth sama
    /// -- kasus pasang-ulang, devicePath berubah tapi perangkatnya sama,
    /// jadi mapping lama DIPERBARUI, bukan digandakan. Selain itu entri baru.
    /// </summary>
    public ScannerEntry AddOrUpdateScanner(
        string devicePath,
        string? name = null,
        string? bluetoothAddress = null,
        string? bluetoothName = null,
        string? explicitId = null)
    {
        if (string.IsNullOrWhiteSpace(devicePath))
            throw new ArgumentException("devicePath wajib diisi.", nameof(devicePath));

        var normalizedAddress = NormalizeBluetoothAddress(bluetoothAddress);
        ScannerEntry? result = null;

        Mutate(cfg =>
        {
            var existing = cfg.Scanners.FirstOrDefault(s =>
                              string.Equals(s.DevicePath, devicePath, StringComparison.OrdinalIgnoreCase))
                          ?? (normalizedAddress is null
                              ? null
                              : cfg.Scanners.FirstOrDefault(s =>
                                  string.Equals(s.BluetoothAddress, normalizedAddress, StringComparison.OrdinalIgnoreCase)));

            if (existing is not null)
            {
                existing.DevicePath = devicePath;
                if (!string.IsNullOrWhiteSpace(name)) existing.Name = CleanName(name);
                if (explicitId is not null) existing.Id = explicitId;
                if (normalizedAddress is not null) existing.BluetoothAddress = normalizedAddress;
                if (!string.IsNullOrWhiteSpace(bluetoothName)) existing.BluetoothName = bluetoothName.Trim();
                result = existing;
                return;
            }

            var id = explicitId ?? NextFreeId(cfg);
            var number = id.StartsWith("scanner-", StringComparison.Ordinal) ? id["scanner-".Length..] : id;
            var entry = new ScannerEntry
            {
                Id = id,
                DevicePath = devicePath,
                Name = string.IsNullOrWhiteSpace(name) ? $"Scanner {number}" : CleanName(name),
                BluetoothAddress = normalizedAddress,
                BluetoothName = string.IsNullOrWhiteSpace(bluetoothName) ? null : bluetoothName.Trim(),
            };
            cfg.Scanners.Add(entry);
            result = entry;
        });

        // `result` menunjuk objek di salinan yang kemudian jadi Current -- aman dibaca, jangan dimutasi.
        return result!;
    }

    public bool RenameScanner(string id, string newName)
    {
        var clean = CleanName(newName);
        if (clean.Length == 0) return false;

        var found = false;
        Mutate(cfg =>
        {
            var entry = cfg.Scanners.FirstOrDefault(s => s.Id == id);
            if (entry is null) return;
            entry.Name = clean;
            found = true;
        });
        return found;
    }

    public bool RemoveScanner(string id)
    {
        var removed = false;
        Mutate(cfg => removed = cfg.Scanners.RemoveAll(s => s.Id == id) > 0);
        return removed;
    }

    // ------------------------------------------------------------ origins

    /// <summary>
    /// Normalkan Origin ke "scheme://host[:port]" huruf kecil tanpa path.
    /// Hanya http/https. Mengembalikan null untuk "null", file://, atau
    /// string yang bukan URL.
    /// </summary>
    public static string? NormalizeOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return null;
        if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("http" or "https")) return null;
        if (string.IsNullOrEmpty(uri.Host)) return null;
        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }

    public bool IsOriginAllowed(string? origin)
    {
        var normalized = NormalizeOrigin(origin);
        if (normalized is null) return false;
        return Current.AllowedOrigins.Any(o => string.Equals(o, normalized, StringComparison.OrdinalIgnoreCase));
    }

    public bool AllowOrigin(string origin)
    {
        var normalized = NormalizeOrigin(origin);
        if (normalized is null) return false;

        var added = false;
        Mutate(cfg =>
        {
            if (cfg.AllowedOrigins.Any(o => string.Equals(o, normalized, StringComparison.OrdinalIgnoreCase))) return;
            cfg.AllowedOrigins.Add(normalized);
            added = true;
        });
        return added;
    }

    public bool RemoveOrigin(string origin)
    {
        var removed = false;
        Mutate(cfg => removed = cfg.AllowedOrigins.RemoveAll(o => string.Equals(o, origin, StringComparison.OrdinalIgnoreCase)) > 0);
        return removed;
    }

    // ------------------------------------------------------------ halaman web

    /// <summary>Alamat http/https valid, atau null. Tidak ada skema lain (file://, javascript:, dst.).</summary>
    public static string? NormalizeWebAppUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host)) return null;
        return uri.AbsoluteUri;
    }

    /// <summary>
    /// Simpan alamat halaman Absensi. Mengisi alamat adalah persetujuan
    /// eksplisit operator, jadi origin-nya langsung dimasukkan ke
    /// allowedOrigins (tanpa kotak "Izinkan"). Alamat kosong menghapus
    /// alamat tersimpan tetapi TIDAK mencabut izin yang sudah ada. Alamat
    /// tidak valid ditolak (false) dan config tidak berubah.
    /// </summary>
    public bool SetWebApp(string? url, bool openOnStart)
    {
        var normalized = NormalizeWebAppUrl(url);
        if (!string.IsNullOrWhiteSpace(url) && normalized is null) return false;

        Mutate(cfg =>
        {
            cfg.WebAppUrl = normalized;
            cfg.OpenWebAppOnStart = normalized is not null && openOnStart;

            var origin = NormalizeOrigin(normalized);
            if (origin is not null && !cfg.AllowedOrigins.Any(o => string.Equals(o, origin, StringComparison.OrdinalIgnoreCase)))
            {
                cfg.AllowedOrigins.Add(origin);
            }
        });
        return true;
    }

    // ------------------------------------------------------------ websocket

    public void UpdateWebSocket(int port, string token)
    {
        if (port is < ScannerMapConfig.MinPort or > ScannerMapConfig.MaxPort)
            throw new ArgumentOutOfRangeException(nameof(port), $"Port harus {ScannerMapConfig.MinPort}-{ScannerMapConfig.MaxPort}.");

        Mutate(cfg =>
        {
            cfg.WebSocket.Port = port;
            cfg.WebSocket.Token = token?.Trim() ?? "";
        });
    }

    // ------------------------------------------------------------ helpers

    public static string? NormalizeBluetoothAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        var hex = new string(address.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 12) return null;
        return string.Join(':', Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    private static string CleanName(string name)
    {
        var clean = name.Trim();
        return clean.Length > MaxNameLength ? clean[..MaxNameLength] : clean;
    }

    private static string NextFreeId(ScannerMapConfig cfg)
    {
        var used = cfg.Scanners.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; ; i++)
        {
            var candidate = $"scanner-{i}";
            if (!used.Contains(candidate)) return candidate;
        }
    }

    private void Mutate(Action<ScannerMapConfig> change)
    {
        ScannerMapConfig updated;
        lock (_gate)
        {
            updated = _current.Clone();
            change(updated);
            updated.Normalize();
            updated.Save(Path); // gagal tulis -> exception, _current TIDAK berubah
            Volatile.Write(ref _current, updated);
        }

        try
        {
            Changed?.Invoke(updated);
        }
        catch (Exception ex)
        {
            Log.Error($"Handler ConfigStore.Changed gagal: {ex.Message}");
        }
    }
}

using ScannerBridge.Models;

namespace ScannerBridge.Mapping;

public enum ScannerState
{
    /// <summary>Device HID ada di Windows (dan, kalau diketahui, Bluetooth terhubung) -- siap dipakai scan.</summary>
    Ready,

    /// <summary>Bluetooth terhubung tapi device HID belum muncul di Windows -- biasanya hitungan detik.</summary>
    Connecting,

    /// <summary>Tidak terdeteksi: scanner mati, di luar jangkauan, atau belum menyambung ulang.</summary>
    Offline,
}

/// <summary>
/// Aturan tunggal "scanner ini siap atau tidak", dipisah dari UI supaya
/// bisa dites. Dua sinyal:
///   - rawPresent : device-nya tampil di daftar Raw Input Windows saat ini.
///   - btConnected: status koneksi Bluetooth (null = tidak diketahui,
///                  mis. scanner USB atau mapping lama tanpa alamat BT).
///
/// Belum terverifikasi fisik apakah Windows MENGHAPUS device HID dari daftar
/// Raw Input saat scanner Bluetooth putus, atau membiarkannya. Karena itu
/// KEDUA sinyal dipakai: kalau Bluetooth jelas-jelas terputus, scanner
/// dianggap Offline walau device HID masih tercatat.
/// </summary>
public static class ScannerStateResolver
{
    public static ScannerState Resolve(bool rawPresent, bool? btConnected)
    {
        if (btConnected == false) return ScannerState.Offline;
        if (rawPresent) return ScannerState.Ready;
        return btConnected == true ? ScannerState.Connecting : ScannerState.Offline;
    }
}

/// <summary>
/// Mencari device BARU setelah pairing: bandingkan daftar sebelum dan
/// sesudah. Otomatisasi dari langkah manual di README lama ("jalankan
/// --discover, cari device baru bertipe Keyboard").
/// </summary>
public static class DeviceDiff
{
    public static List<DiscoveredDevice> FindNewKeyboards(
        IReadOnlyCollection<string> pathsBefore,
        IEnumerable<DiscoveredDevice> nowDevices,
        ScannerMapConfig config)
    {
        var before = new HashSet<string>(pathsBefore, StringComparer.OrdinalIgnoreCase);
        var mapped = new HashSet<string>(config.Scanners.Select(s => s.DevicePath), StringComparer.OrdinalIgnoreCase);

        return nowDevices
            .Where(d => d.IsKeyboard && !before.Contains(d.DevicePath) && !mapped.Contains(d.DevicePath))
            .ToList();
    }
}

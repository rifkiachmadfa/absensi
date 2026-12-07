namespace ScannerBridge.Models;

/// <summary>
/// Satu Raw Input HID device yang terdeteksi Windows saat ini (hasil
/// enumerasi, bukan config). Dipindah ke Core supaya logika pencocokan
/// mapping bisa dites tanpa Windows.
/// </summary>
public sealed record DiscoveredDevice(
    string DevicePath,
    string VendorId,   // hex, mis. "045E"
    string ProductId,  // hex, mis. "0040"
    uint RawInputType  // 0 = mouse, 1 = keyboard, 2 = HID lain (nilai resmi winuser.h)
)
{
    public const uint TypeMouse = 0;
    public const uint TypeKeyboard = 1;
    public const uint TypeHid = 2;

    public bool IsKeyboard => RawInputType == TypeKeyboard;
}

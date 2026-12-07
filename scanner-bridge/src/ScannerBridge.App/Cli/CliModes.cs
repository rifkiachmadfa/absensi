using ScannerBridge.Discovery;
using ScannerBridge.Logging;
using ScannerBridge.Mapping;
using ScannerBridge.Models;
using ScannerBridge.Networking;
using ScannerBridge.RawInput;

namespace ScannerBridge.Cli;

/// <summary>
/// Mode baris perintah (warisan Phase 2-9), dipertahankan untuk debugging
/// dan untuk PC tanpa UI:
///   --discover                     daftar semua device HID + status mapping
///   --assign N scanner-1 "Nama"    daftarkan device #N (nomor dari --discover)
///   --listen                       cetak hasil scan ke konsol (tanpa WebSocket)
///   --serve                        listener + WebSocket TANPA jendela
///   --help
/// Memakai config yang SAMA dengan aplikasi UI (%LOCALAPPDATA%\ScannerBridge).
///
/// Aplikasi sekarang bertipe WinExe, jadi konsol "dipinjam" dari pemanggil
/// lewat AttachConsole. Dari cmd.exe/PowerShell biasa, output bisa muncul
/// SETELAH prompt kembali (shell tidak menunggu aplikasi GUI). Cara paling
/// mudah: jalankan lewat `dotnet run -- --discover` (lihat README).
/// </summary>
internal static class CliModes
{
    private static readonly string[] Flags = ["--discover", "--assign", "--listen", "--serve", "--help", "-h"];

    public static bool IsCliInvocation(string[] args) => args.Any(a => Flags.Contains(a));

    public static int Run(string[] args)
    {
        NativeMethods.AttachConsole(NativeMethods.ATTACH_PARENT_PROCESS);
        Log.ConsoleEnabled = true;
        Log.MinLevel = LogLevel.Debug;

        if (args.Contains("--discover")) return Discover();
        if (args.Contains("--assign")) return Assign(args);
        if (args.Contains("--listen")) return Listen();
        if (args.Contains("--serve")) return Serve();

        Help();
        return args.Contains("--help") || args.Contains("-h") ? 0 : 1;
    }

    private static void Help()
    {
        Log.Info("Scanner Bridge (mode baris perintah). Tanpa argumen = aplikasi dengan UI.");
        Log.Info("  scanner-bridge.exe --discover");
        Log.Info("  scanner-bridge.exe --assign <nomor Device #> <scannerId> \"<Nama>\"");
        Log.Info("  scanner-bridge.exe --listen");
        Log.Info("  scanner-bridge.exe --serve");
    }

    private static int Discover()
    {
        Log.Info("=== ScannerBridge Hardware Discovery ===");

        List<DiscoveredDevice> devices;
        try
        {
            devices = DiscoveryService.EnumerateAll();
        }
        catch (Exception ex)
        {
            Log.Error($"Gagal enumerasi device: {ex.Message}");
            return 1;
        }

        if (devices.Count == 0)
        {
            Log.Warn("Tidak ada Raw Input device ditemukan. Periksa apakah scanner sudah terpasang.");
            return 0;
        }

        var store = ConfigStore.OpenDefault();
        var statuses = ScannerMappingService.MatchAgainstConfig(devices, store.Current);
        Log.Info($"Ditemukan {devices.Count} device (config: {store.Path}):");

        var i = 0;
        foreach (var s in statuses)
        {
            Console.WriteLine($"--- Device #{i++} ---");
            Console.WriteLine($"  Tipe          : {DiscoveryService.DescribeType(s.Device.RawInputType)}");
            Console.WriteLine($"  VID / PID     : {s.Device.VendorId} / {s.Device.ProductId}");
            Console.WriteLine($"  Device Path   : {s.Device.DevicePath}");
            Console.WriteLine(s.IsAssigned
                ? $"  Status        : Assigned -> {s.AssignedScannerId} ({s.AssignedName})"
                : "  Status        : Unassigned");
            Console.WriteLine();
        }

        Log.Info("Tip: lebih mudah menambah scanner lewat aplikasi (tombol \"Tambah scanner\").");
        return 0;
    }

    private static int Assign(string[] args)
    {
        var idx = Array.IndexOf(args, "--assign");
        if (idx + 3 >= args.Length)
        {
            Log.Error("Pemakaian: scanner-bridge.exe --assign <deviceIndex> <scannerId> \"<Nama>\"");
            return 1;
        }

        if (!int.TryParse(args[idx + 1], out var deviceIndex))
        {
            Log.Error($"deviceIndex harus angka, dapat: '{args[idx + 1]}'");
            return 1;
        }

        var devices = DiscoveryService.EnumerateAll();
        if (deviceIndex < 0 || deviceIndex >= devices.Count)
        {
            Log.Error($"deviceIndex {deviceIndex} di luar jangkauan (0-{devices.Count - 1}). Jalankan --discover dulu: nomor bisa berubah kalau device dicabut/dipasang.");
            return 1;
        }

        var target = devices[deviceIndex];
        var store = ConfigStore.OpenDefault();
        var entry = store.AddOrUpdateScanner(target.DevicePath, args[idx + 3], explicitId: args[idx + 2]);

        Log.Info($"Berhasil assign device #{deviceIndex} -> {entry.Id} (\"{entry.Name}\")");
        Log.Info($"Disimpan ke : {store.Path}");
        return 0;
    }

    private static int Listen()
    {
        var store = ConfigStore.OpenDefault();
        if (store.Current.Scanners.Count == 0)
        {
            Log.Error("Belum ada scanner terdaftar. Jalankan --discover lalu --assign, atau tambah lewat aplikasi.");
            return 1;
        }

        using var listener = new RawInputListener(store);
        listener.ScanCompleted += a => Log.Info($"[SCAN] {a.ScannerId} ({a.ScannerName}) -> \"{a.Text}\" (panjang: {a.Text.Length})");
        listener.UnmappedKeyDown += (h, _) => Log.Debug($"Keystroke dari device yang BELUM di-assign (hDevice={h}) -- diabaikan.");

        Log.Info("Listener aktif. Scan kartu dengan scanner terdaftar. Ctrl+C untuk berhenti.");
        PumpUntilCtrlC();
        return 0;
    }

    private static int Serve()
    {
        var store = ConfigStore.OpenDefault();
        if (store.Current.Scanners.Count == 0)
        {
            Log.Error("Belum ada scanner terdaftar. Jalankan --discover lalu --assign, atau tambah lewat aplikasi.");
            return 1;
        }

        using var listener = new RawInputListener(store);
        // Mode tanpa UI tidak memantau status per-scanner: semua dilaporkan online.
        using var server = new LocalWebSocketServer(store,
            () => store.Current.Scanners.Select(s => new ScannerAnnounce(s.Id, s.Name, true)).ToList());

        try
        {
            server.Start();
        }
        catch (PortInUseException ex)
        {
            Log.Error($"Port {ex.Port} sedang dipakai. Tutup Scanner Bridge lain (atau versi lama) lalu coba lagi.");
            return 1;
        }

        server.OriginBlocked += origin =>
            Log.Warn($"Situs {origin} belum diizinkan. Buka aplikasi Scanner Bridge (UI) untuk mengizinkan, atau tambahkan ke allowedOrigins di {store.Path}.");

        listener.ScanCompleted += a =>
        {
            Log.Info($"[SCAN] {a.ScannerId} ({a.ScannerName}) -> {Log.Mask(a.Text)} ({server.ConnectedClientCount} browser tersambung)");
            _ = server.BroadcastScanAsync(new ScanBroadcast(a.ScannerId, a.ScannerName, a.Text, a.TimestampUtc));
        };

        Log.Info("Listener + server aktif. Ctrl+C untuk berhenti.");
        PumpUntilCtrlC();
        return 0;
    }

    /// <summary>Message loop manual (bukan Application.Run) supaya WM_INPUT terpompa tanpa jendela terlihat.</summary>
    private static void PumpUntilCtrlC()
    {
        var exiting = false;
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            exiting = true;
        };

        while (!exiting)
        {
            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(15);
        }

        Log.Info("Berhenti.");
    }
}

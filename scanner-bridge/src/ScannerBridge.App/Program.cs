using ScannerBridge.Cli;
using ScannerBridge.Hosting;
using ScannerBridge.Logging;
using ScannerBridge.Mapping;
using ScannerBridge.Ui;

namespace ScannerBridge;

/// <summary>
/// Titik masuk. Tanpa argumen (klik ganda) = aplikasi dengan UI + ikon tray.
/// Mode CLI lama (--discover, --assign, --listen, --serve) tetap ada untuk
/// debugging dan instalasi tanpa UI -- lihat Cli/CliModes.cs.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (CliModes.IsCliInvocation(args)) return CliModes.Run(args);
        return RunGui(args);
    }

    private static int RunGui(string[] args)
    {
        using var single = new SingleInstance();
        if (!single.IsFirst)
        {
            single.SignalExisting(); // buka jendela instance yang sudah berjalan, lalu keluar
            return 0;
        }

        Log.ConsoleEnabled = false;
        Log.EnableFileLogging(ConfigPaths.LogDirectory);

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        Application.ThreadException += (_, e) => Log.Error($"Error tak tertangani (UI): {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error($"Error tak tertangani: {e.ExceptionObject}");

        try
        {
            Application.Run(new TrayApplication(startMinimized: args.Contains("--minimized"), single));
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error($"Aplikasi berhenti karena error: {ex}");
            MessageBox.Show(
                "Scanner Bridge berhenti karena kesalahan.\r\n\r\n" + ex.Message +
                "\r\n\r\nFile log ada di: " + ConfigPaths.LogDirectory,
                "Scanner Bridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}

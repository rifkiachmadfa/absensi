using System.Text;

namespace ScannerBridge.Logging;

public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3,
}

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message)
{
    public string LevelLabel => Level switch
    {
        LogLevel.Debug => "DEBUG",
        LogLevel.Info => "INFO",
        LogLevel.Warn => "WARN",
        _ => "ERROR",
    };

    public override string ToString() => $"{Time:yyyy-MM-dd HH:mm:ss} [{LevelLabel}] {Message}";
}

/// <summary>
/// Logger sederhana. Tiga tujuan sekaligus:
///   1. Konsol (hanya untuk mode CLI --discover/--listen/--serve).
///   2. Buffer ring di memori (500 baris terakhir) + event <see cref="Written"/>
///      -- dipakai tab "Aktivitas" di UI.
///   3. File harian di %LOCALAPPDATA%\ScannerBridge\logs -- supaya operator
///      non-teknis bisa mengirim file log ke admin kalau ada masalah.
///
/// ATURAN KERAS (Section U spesifikasi): "Jangan log secret." Logger ini
/// tidak pernah menerima credential/token sesi. Teks hasil scan (qrToken)
/// juga TIDAK ditulis utuh -- gunakan <see cref="Mask"/>.
/// </summary>
public static class Log
{
    private const int MaxBuffered = 500;

    private static readonly object Gate = new();
    private static readonly Queue<LogEntry> Buffer = new();
    private static string? _logDirectory;

    /// <summary>Cetak ke konsol? Aktif untuk CLI, dimatikan oleh mode GUI.</summary>
    public static bool ConsoleEnabled { get; set; } = true;

    /// <summary>Level minimum yang dicatat/ditampilkan.</summary>
    public static LogLevel MinLevel { get; set; } = LogLevel.Info;

    /// <summary>Dipanggil dari thread mana pun -- handler UI wajib marshal ke UI thread sendiri.</summary>
    public static event Action<LogEntry>? Written;

    public static string? CurrentLogFile
    {
        get
        {
            lock (Gate)
            {
                return _logDirectory is null ? null : FilePathFor(DateTime.Now);
            }
        }
    }

    public static void Info(string message) => Write(LogLevel.Info, message);
    public static void Debug(string message) => Write(LogLevel.Debug, message);
    public static void Warn(string message) => Write(LogLevel.Warn, message);
    public static void Error(string message) => Write(LogLevel.Error, message);

    /// <summary>
    /// Samarkan teks scan untuk log: "STD-8F72A91C1234" -> "STD-8F72…(16)".
    /// Cukup untuk debugging, tidak cukup untuk dipakai ulang.
    /// </summary>
    public static string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "(kosong)";
        var visible = Math.Min(8, text.Length / 2);
        return $"{text[..visible]}…({text.Length})";
    }

    public static IReadOnlyList<LogEntry> Snapshot()
    {
        lock (Gate)
        {
            return Buffer.ToArray();
        }
    }

    /// <summary>
    /// Aktifkan penulisan ke file harian di folder ini dan hapus file log
    /// yang lebih tua dari <paramref name="keepDays"/> hari. Tidak pernah
    /// melempar exception -- kegagalan logging tidak boleh menjatuhkan aplikasi.
    /// </summary>
    public static void EnableFileLogging(string directory, int keepDays = 14)
    {
        try
        {
            Directory.CreateDirectory(directory);
            lock (Gate)
            {
                _logDirectory = directory;
            }

            var cutoff = DateTime.Now.AddDays(-keepDays);
            foreach (var file in Directory.EnumerateFiles(directory, "bridge-*.log"))
            {
                try
                {
                    if (File.GetLastWriteTime(file) < cutoff) File.Delete(file);
                }
                catch
                {
                    // file sedang dipakai / tidak bisa dihapus -- abaikan
                }
            }
        }
        catch
        {
            lock (Gate)
            {
                _logDirectory = null;
            }
        }
    }

    private static string FilePathFor(DateTime now) =>
        Path.Combine(_logDirectory!, $"bridge-{now:yyyyMMdd}.log");

    private static void Write(LogLevel level, string message)
    {
        if (level < MinLevel) return;

        var entry = new LogEntry(DateTime.Now, level, message);

        lock (Gate)
        {
            Buffer.Enqueue(entry);
            while (Buffer.Count > MaxBuffered) Buffer.Dequeue();

            if (_logDirectory is not null)
            {
                try
                {
                    File.AppendAllText(FilePathFor(entry.Time), entry + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                    // disk penuh / file terkunci -- abaikan, jangan rekursif log error
                }
            }
        }

        if (ConsoleEnabled)
        {
            try
            {
                Console.WriteLine(entry.ToString());
            }
            catch
            {
                // tidak ada konsol (aplikasi GUI) -- abaikan
            }
        }

        try
        {
            Written?.Invoke(entry);
        }
        catch
        {
            // handler UI yang rusak tidak boleh menjatuhkan logger
        }
    }
}

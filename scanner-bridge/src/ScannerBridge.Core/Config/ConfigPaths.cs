namespace ScannerBridge.Mapping;

/// <summary>
/// Lokasi file milik aplikasi. SEBELUMNYA config dicari di sebelah .exe,
/// yang bermasalah kalau .exe ditaruh di folder yang tidak bisa ditulis
/// (mis. Program Files) -- padahal sekarang aplikasi MENULIS config tiap
/// kali scanner dipasangkan/diganti nama. Sekarang config tinggal di
/// %LOCALAPPDATA%\ScannerBridge (selalu bisa ditulis user biasa, tanpa admin).
///
/// Variabel lingkungan SCANNER_BRIDGE_DATA_DIR menimpa lokasi ini (dipakai
/// tes otomatis dan instalasi portabel).
/// </summary>
public static class ConfigPaths
{
    public const string FileName = "scanner-map.json";
    public const string DataDirEnvVar = "SCANNER_BRIDGE_DATA_DIR";

    public static string DataDirectory
    {
        get
        {
            var overrideDir = Environment.GetEnvironmentVariable(DataDirEnvVar);
            if (!string.IsNullOrWhiteSpace(overrideDir)) return overrideDir;

            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "ScannerBridge");
        }
    }

    public static string ConfigFile => Path.Combine(DataDirectory, FileName);

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>
    /// Config lama (sebelum aplikasi punya UI): config/scanner-map.json di
    /// sebelah .exe atau di folder kerja. Dikembalikan hanya untuk migrasi
    /// sekali jalan -- tidak pernah ditulis balik.
    /// </summary>
    public static string? FindLegacyConfig()
    {
        var besideExe = Path.Combine(AppContext.BaseDirectory, "config", FileName);
        if (File.Exists(besideExe)) return besideExe;

        var inWorkingDir = Path.Combine(Directory.GetCurrentDirectory(), "config", FileName);
        return File.Exists(inWorkingDir) ? inWorkingDir : null;
    }
}

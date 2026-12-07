namespace ScannerBridge.Scanning;

/// <summary>
/// Membedakan "scanner mengirim barcode" dari "orang mengetik di keyboard
/// laptop" -- dipakai saat operator menghubungkan scanner dengan cara
/// "scan satu barcode". Tanpa pemeriksaan ini, mengetik satu huruf saja di
/// keyboard bawaan PC bisa salah didaftarkan sebagai scanner.
///
/// Kriteria (semua harus terpenuhi untuk SATU device):
///   - minimal <see cref="MinKeys"/> tombol dalam satu rentetan,
///   - jeda antar-tombol tidak pernah melebihi <see cref="MaxGapMs"/>
///     (kalau lebih, rentetan dianggap putus dan dihitung ulang),
///   - rata-rata jeda &lt;= <see cref="MaxAverageMs"/>.
/// Manusia mengetik sangat cepat sekalipun ~10 tombol/detik (100 ms), jauh
/// di atas ambang rata-rata 50 ms; scanner mengirim puluhan tombol per detik.
/// Ambang MaxGap sengaja longgar (300 ms) karena Bluetooth Classic HID
/// terdokumentasi punya jitter antar-karakter (lihat README: unit jauh
/// butuh completionTimeoutMs 250 ms).
/// </summary>
public sealed class ScanBurstDetector
{
    private sealed class State
    {
        public int Count;
        public DateTime First;
        public DateTime Last;
    }

    private readonly Dictionary<long, State> _states = [];
    private readonly object _gate = new();

    public int MinKeys { get; }
    public double MaxAverageMs { get; }
    public double MaxGapMs { get; }

    public ScanBurstDetector(int minKeys = 8, double maxAverageMs = 50, double maxGapMs = 300)
    {
        MinKeys = minKeys;
        MaxAverageMs = maxAverageMs;
        MaxGapMs = maxGapMs;
    }

    /// <summary>Catat satu key-down dari device <paramref name="deviceKey"/>. True kalau device ini SEKARANG memenuhi kriteria scanner.</summary>
    public bool Feed(long deviceKey, DateTime utcNow)
    {
        lock (_gate)
        {
            if (!_states.TryGetValue(deviceKey, out var s))
            {
                s = new State();
                _states[deviceKey] = s;
            }

            if (s.Count == 0 || (utcNow - s.Last).TotalMilliseconds > MaxGapMs)
            {
                s.Count = 1;
                s.First = utcNow;
                s.Last = utcNow;
                return false;
            }

            s.Count++;
            s.Last = utcNow;

            if (s.Count < MinKeys) return false;

            var average = (s.Last - s.First).TotalMilliseconds / (s.Count - 1);
            return average <= MaxAverageMs;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _states.Clear();
        }
    }
}

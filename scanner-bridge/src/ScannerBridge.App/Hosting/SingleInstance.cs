namespace ScannerBridge.Hosting;

/// <summary>
/// Hanya satu Scanner Bridge per sesi Windows. Dua instance akan berebut port
/// dan berebut scanner. Kalau guru mengklik ikon lagi, instance yang sudah
/// berjalan diminta membuka jendelanya, bukan memunculkan error.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showSignal;
    private RegisteredWaitHandle? _wait;

    public bool IsFirst { get; }

    public SingleInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, @"Local\ScannerBridge.SingleInstance", out var createdNew);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ScannerBridge.Show");
        IsFirst = createdNew;
    }

    /// <summary>Instance kedua memanggil ini lalu keluar.</summary>
    public void SignalExisting() => _showSignal.Set();

    /// <summary>Instance pertama: panggil <paramref name="onShowRequested"/> (di thread pool) saat ada yang mencoba membuka lagi.</summary>
    public void ListenForShow(Action onShowRequested)
    {
        _wait = ThreadPool.RegisterWaitForSingleObject(
            _showSignal, (_, _) => onShowRequested(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _showSignal.Dispose();
        if (IsFirst)
        {
            try { _mutex.ReleaseMutex(); } catch { /* sudah dilepas */ }
        }
        _mutex.Dispose();
    }
}

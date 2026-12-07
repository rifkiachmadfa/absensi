namespace ScannerBridge.Tests;

/// <summary>Harness minimal: daftar tes, assertion sederhana, ringkasan, exit code.</summary>
internal static class T
{
    private static readonly List<(string Name, string? Error, TimeSpan Time)> Results = [];

    public static async Task Run(string name, Func<Task> body)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await body();
            Results.Add((name, null, sw.Elapsed));
            Console.WriteLine($"  PASS  {name} ({sw.ElapsedMilliseconds} ms)");
        }
        catch (Exception ex)
        {
            Results.Add((name, ex.Message, sw.Elapsed));
            Console.WriteLine($"  FAIL  {name}\n        {ex.GetType().Name}: {ex.Message}");
        }
    }

    public static Task Run(string name, Action body) => Run(name, () =>
    {
        body();
        return Task.CompletedTask;
    });

    public static void True(bool condition, string message)
    {
        if (!condition) throw new Exception("Assertion gagal: " + message);
    }

    public static void Eq<TValue>(TValue expected, TValue actual, string? message = null)
    {
        if (!EqualityComparer<TValue>.Default.Equals(expected, actual))
            throw new Exception($"{message ?? "Nilai tidak sama"}: diharapkan <{expected}>, dapat <{actual}>");
    }

    public static async Task Throws<TException>(Func<Task> body, string message) where TException : Exception
    {
        try
        {
            await body();
        }
        catch (TException)
        {
            return;
        }
        throw new Exception($"Diharapkan {typeof(TException).Name}: {message}");
    }

    public static int Summary()
    {
        var failed = Results.Count(r => r.Error is not null);
        Console.WriteLine();
        Console.WriteLine($"{Results.Count - failed}/{Results.Count} tes lulus.");
        return failed == 0 ? 0 : 1;
    }

    public static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sb-tests-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }
}

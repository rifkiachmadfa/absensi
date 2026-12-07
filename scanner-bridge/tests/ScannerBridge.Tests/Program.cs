using ScannerBridge.Logging;
using ScannerBridge.Tests;

Log.ConsoleEnabled = false; // output tes tidak dicampur log aplikasi
Environment.SetEnvironmentVariable("SCANNER_BRIDGE_DATA_DIR", Path.Combine(Path.GetTempPath(), "sb-tests-data"));

await ConfigTests.RunAll();
await LogicTests.RunAll();
await WebSocketTests.RunAll();

return T.Summary();

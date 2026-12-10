using System.Diagnostics;
using GHelper.Helpers;

public static class Logger
{
    public static string appPath = Environment.GetFolderPath(ProcessHelper.IsRunningAsSystem() ? Environment.SpecialFolder.CommonApplicationData : Environment.SpecialFolder.ApplicationData) + "\\GHelper";
    public static string logFile = appPath + "\\log.txt";

    private static readonly Random _random = new Random();
    private static readonly object _lock = new object();
    private static StreamWriter? _writer;
    private static int _lineCount;
    private const int MaxLines = 2000;
    private static bool _initialized;

    private static void EnsureInitialized()
    {
        if (_initialized) return;
        try
        {
            if (!Directory.Exists(appPath)) Directory.CreateDirectory(appPath);
            // Append mode — opens file once and keeps it open
            _writer = new StreamWriter(logFile, true) { AutoFlush = false };
            _initialized = true;
        }
        catch { /* silent fail — logging shouldn't crash the app */ }
    }

    public static void WriteLine(string logMessage)
    {
        Debug.WriteLine($"{DateTime.Now}: {logMessage}");

        lock (_lock)
        {
            EnsureInitialized();

            if (_writer != null)
            {
                try
                {
                    _writer.WriteLine($"{DateTime.Now}: {logMessage}");
                    _lineCount++;

                    // Flush periodically instead of every line to reduce disk I/O
                    if (_lineCount % 50 == 0)
                    {
                        _writer.Flush();
                    }

                    // Check cleanup threshold
                    if (_lineCount >= MaxLines * 2)
                    {
                        _writer.Dispose();
                        _writer = null;
                        _initialized = false;
                        Cleanup();
                        EnsureInitialized();
                    }
                }
                catch { /* silent fail */ }
            }
        }
    }

    public static void Cleanup()
    {
        try
        {
            if (!File.Exists(logFile)) return;
            var file = File.ReadAllLines(logFile);
            int skip = Math.Max(0, file.Length - MaxLines);
            if (skip > 0)
            {
                File.WriteAllLines(logFile, file.Skip(skip).ToArray());
            }
        }
        catch { }
    }

    /// <summary>
    /// Flush and close the log writer. Call on app exit.
    /// </summary>
    public static void FlushAndClose()
    {
        lock (_lock)
        {
            try
            {
                _writer?.Flush();
                _writer?.Dispose();
                _writer = null;
                _initialized = false;
            }
            catch { }
        }
    }
}
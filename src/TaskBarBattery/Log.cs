namespace TaskBarBattery;

/// <summary>Off by default. Run with --log to write %TEMP%\TaskBarBattery.log.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    public static string? FilePath { get; private set; }

    public static void Enable() => FilePath = Path.Combine(Path.GetTempPath(), "TaskBarBattery.log");

    public static void Write(string message)
    {
        if (FilePath is null) return;
        try
        {
            lock (Gate) File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
        }
        catch { /* logging must never break the app */ }
    }
}

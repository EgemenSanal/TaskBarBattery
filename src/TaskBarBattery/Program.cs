using TaskBarBattery;
using TaskBarBattery.Tray;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool Has(string flag) => args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

        if (Has("--log")) Log.Enable();
        if (Has("--diagnose")) return Diagnostics.Run();

        // One instance per user session.
        using var mutex = new Mutex(initiallyOwned: true, @"Local\TaskBarBattery.SingleInstance", out bool isFirst);
        if (!isFirst) return 0;

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Unhandled: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write($"Unobserved: {e.Exception}"); e.SetObserved(); };

        Log.Write("TaskBarBattery starting");
        return new TrayApp().Run();
    }
}

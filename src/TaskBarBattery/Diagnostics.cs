using System.Text;
using TaskBarBattery.Devices;
using TaskBarBattery.Tray;
using Windows.Devices.Enumeration;
using static TaskBarBattery.Interop.Native;

namespace TaskBarBattery;

/// <summary>
/// TaskBarBattery.exe --diagnose
/// Writes everything Windows reports about Bluetooth devices and battery properties to
/// %TEMP%\TaskBarBattery-diagnostics.txt and opens it. Contains device names only; nothing is sent anywhere.
/// </summary>
internal static class Diagnostics
{
    private const string InstanceIdKey = "System.Devices.DeviceInstanceId";

    public static int Run()
    {
        var sb = new StringBuilder();
        sb.AppendLine("TaskBarBattery diagnostics");
        sb.AppendLine($"Time:    {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Version: {typeof(Diagnostics).Assembly.GetName().Version}");
        sb.AppendLine($"OS:      {Environment.OSVersion.VersionString}");
        sb.AppendLine();

        Section(sb, "1. Paired Bluetooth endpoints (Classic + LE)", () =>
        {
            var list = BluetoothBatteryProvider.FindAll(BluetoothBatteryProvider.AepSelector,
                BluetoothBatteryProvider.AepProperties, BluetoothBatteryProvider.AepPropertiesMinimal,
                DeviceInformationKind.AssociationEndpoint).GetAwaiter().GetResult();
            sb.AppendLine($"Count: {list.Count}");
            foreach (var di in list)
            {
                sb.AppendLine($"- {di.Name}");
                sb.AppendLine($"    Id: {di.Id}");
                foreach (var kv in di.Properties.OrderBy(k => k.Key))
                    sb.AppendLine($"    {kv.Key} = {Format(kv.Value)}");
            }
        });

        Section(sb, "2. Device nodes with a Bluetooth battery level, plus all Bluetooth/HID nodes", () =>
        {
            string[] props = { BluetoothBatteryProvider.BatteryLevelKey, BluetoothBatteryProvider.ContainerIdKey, InstanceIdKey };
            var list = BluetoothBatteryProvider.FindAll(BluetoothBatteryProvider.NodeSelector, props, null,
                DeviceInformationKind.Device).GetAwaiter().GetResult();
            sb.AppendLine($"Present device nodes scanned: {list.Count}");
            int withBattery = 0;
            foreach (var di in list)
            {
                di.Properties.TryGetValue(BluetoothBatteryProvider.BatteryLevelKey, out var battery);
                di.Properties.TryGetValue(InstanceIdKey, out var instance);
                string inst = instance as string ?? "";
                bool interesting = battery is not null
                    || inst.StartsWith("BTH", StringComparison.OrdinalIgnoreCase)
                    || inst.StartsWith("HID", StringComparison.OrdinalIgnoreCase);
                if (!interesting) continue;
                if (battery is not null) withBattery++;
                di.Properties.TryGetValue(BluetoothBatteryProvider.ContainerIdKey, out var container);
                sb.AppendLine($"- {di.Name}");
                sb.AppendLine($"    Instance:  {inst}");
                sb.AppendLine($"    Container: {Format(container)}");
                sb.AppendLine($"    Battery:   {Format(battery)}");
            }
            sb.AppendLine($"Nodes reporting battery: {withBattery}");
        });

        Section(sb, "3. What TaskBarBattery would show", () =>
        {
            using var provider = new BluetoothBatteryProvider();
            provider.RefreshAsync().GetAwaiter().GetResult();
            var devices = provider.GetDevices();
            if (devices.Count == 0) sb.AppendLine("(no connected devices)");
            foreach (var d in devices)
                sb.AppendLine($"- {d.Name} | {d.Kind} | {(d.BatteryPercent is int p ? p + "%" : "not reported")} | key {d.Key}");
        });

        Section(sb, "4. Icon rendering self-test", () =>
        {
            foreach (int size in new[] { 16, 20, 24, 32 })
                foreach (var style in new[] { IconStyle.Percentage, IconStyle.DevicePicture })
                {
                    IntPtr h = IconRenderer.Render(new IconVisual(DeviceKind.Mouse, 85, style, size, false, false));
                    sb.AppendLine($"size {size,2} {style,-13}: {(h != IntPtr.Zero ? "OK" : "FAILED")}");
                    if (h != IntPtr.Zero) DestroyIcon(h);
                }
        });

        string path = Path.Combine(Path.GetTempPath(), "TaskBarBattery-diagnostics.txt");
        File.WriteAllText(path, sb.ToString());
        ShellExecuteW(IntPtr.Zero, "open", path, null, null, 1);
        return 0;
    }

    private static void Section(StringBuilder sb, string title, Action body)
    {
        sb.AppendLine($"== {title} ==");
        try { body(); }
        catch (Exception ex) { sb.AppendLine($"ERROR: {ex}"); }
        sb.AppendLine();
    }

    private static string Format(object? v) => v switch
    {
        null => "(none)",
        string s => $"\"{s}\"",
        Array a => "[" + string.Join(", ", a.Cast<object?>().Select(Format)) + "]",
        _ => $"{v} ({v.GetType().Name})",
    };
}

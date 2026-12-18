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

        Section(sb, "4. HID interfaces (USB receivers, Bluetooth HID) and standard battery usages", () =>
        {
            string aqs = $"System.Devices.InterfaceClassGuid:=\"{Interop.Hid.InterfaceClassGuid}\" AND System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True";
            var list = DeviceInformation.FindAllAsync(aqs, Array.Empty<string>(), DeviceInformationKind.DeviceInterface).AsTask().GetAwaiter().GetResult();
            sb.AppendLine($"HID interfaces: {list.Count}");
            int battery = 0;
            foreach (var di in list.OrderBy(d => d.Id, StringComparer.OrdinalIgnoreCase))
            {
                string ids = VidPid(di.Id);
                Interop.Hid.Descriptor? d = null;
                try { d = Interop.Hid.Read(di.Id); } catch (Exception ex) { sb.AppendLine($"- {ids} read error: {ex.Message}"); continue; }
                if (d is null) { sb.AppendLine($"- {ids} {di.Name}: could not open"); continue; }

                var batt = d.Values.Where(Interop.Hid.IsBatteryUsage).ToList();
                battery += batt.Count > 0 ? 1 : 0;
                sb.AppendLine($"- {ids} | top usage {d.UsagePage:X4}:{d.Usage:X4} | \"{d.Product ?? di.Name}\" | values {d.Values.Count} | battery usage: {(batt.Count > 0 ? "YES" : "no")}");
                foreach (var v in batt)
                    sb.AppendLine($"    {v.Type} report {v.ReportId}: page {v.UsagePage:X2} usage {v.UsageMin:X2}-{v.UsageMax:X2} range {v.LogicalMin}..{v.LogicalMax}");
            }
            sb.AppendLine($"Interfaces with a standard battery usage: {battery}");
        });

        Section(sb, "4b. Standard HID battery readings", () =>
        {
            using var hid = new HidBatteryProvider();
            hid.ScanOnceAsync().GetAwaiter().GetResult();
            var devices = hid.GetDevices();
            if (devices.Count == 0) sb.AppendLine("(no device answered with a standard HID battery level)");
            foreach (var d in devices)
                sb.AppendLine($"- {d.Name} | {d.Kind} | {d.BatteryPercent}%");
        });

        Section(sb, "5. Tray icon registrations (taskbar visibility)", () =>
        {
            using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            if (root is null) { sb.AppendLine("(key not present)"); return; }
            foreach (var name in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(name);
                if (k?.GetValue("ExecutablePath") is string path && path.EndsWith("\\TaskBarBattery.exe", StringComparison.OrdinalIgnoreCase))
                    sb.AppendLine($"- {name}: UID={Format(k.GetValue("UID"))} IsPromoted={Format(k.GetValue("IsPromoted"))} Path={path}");
            }
            sb.AppendLine($"Already promoted by TaskBarBattery: {string.Join(", ", AppSettings.PromotedIconIds)}");
        });

        Section(sb, "6. Icon rendering self-test", () =>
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

    /// <summary>"VID_xxxx PID_xxxx" from an interface path, without the rest (which holds serials / addresses).</summary>
    private static string VidPid(string path)
    {
        var m = System.Text.RegularExpressions.Regex.Match(path, @"VID[_&]?(?:02)?([0-9A-Fa-f]{4})[&_]PID[_&]?([0-9A-Fa-f]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? $"VID_{m.Groups[1].Value.ToUpperInvariant()} PID_{m.Groups[2].Value.ToUpperInvariant()}" : "(built-in)";
    }

    private static string Format(object? v) => v switch
    {
        null => "(none)",
        string s => $"\"{s}\"",
        Array a => "[" + string.Join(", ", a.Cast<object?>().Select(Format)) + "]",
        _ => $"{v} ({v.GetType().Name})",
    };
}

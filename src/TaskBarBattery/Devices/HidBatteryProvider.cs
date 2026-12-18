using TaskBarBattery.Interop;
using Windows.Devices.Enumeration;

namespace TaskBarBattery.Devices;

/// <summary>
/// Battery levels from any HID device (USB 2.4 GHz receivers, wired, Bluetooth HID) that reports them
/// through the standard HID battery usages. Brand-neutral: no vendor protocols.
///
/// Plug/unplug is event-driven (DeviceWatcher on HID interfaces). The level is read when a device
/// appears and on every refresh (tray: every 5 minutes, and on Refresh).
/// </summary>
internal sealed class HidBatteryProvider : IBatteryProvider
{
    private const string ContainerIdKey = "System.Devices.ContainerId";
    private static readonly Guid LocalMachineContainer = new("00000000-0000-0000-ffff-ffffffffffff");
    private static readonly string[] Properties = { ContainerIdKey };

    public static string InterfaceSelector =>
        $"System.Devices.InterfaceClassGuid:=\"{Hid.InterfaceClassGuid}\" AND System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True";

    private sealed class Interface
    {
        public required string Id;
        public required string Container;
        public required string? Name;
        public required ushort UsagePage;
        public required ushort Usage;
        public required bool HasBattery;
        public int? Percent;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Interface> _interfaces = new(StringComparer.OrdinalIgnoreCase);
    private DeviceWatcher? _watcher;
    private volatile bool _disposed;

    public string Name => "HID battery";
    public event Action? Changed;

    public void Start()
    {
        _watcher = DeviceInformation.CreateWatcher(InterfaceSelector, Properties, DeviceInformationKind.DeviceInterface);
        _watcher.Added += (_, di) => Task.Run(() => OnAdded(di));
        _watcher.Updated += (_, _) => { };
        _watcher.Removed += (_, u) =>
        {
            bool hadBattery;
            lock (_gate) hadBattery = _interfaces.Remove(u.Id, out var i) && i.HasBattery;
            if (hadBattery) RaiseChanged();
        };
        _watcher.Stopped += (w, args) =>
        {
            if (_disposed) return;
            Log.Write($"HID watcher stopped ({w.Status}); restarting in 5 s");
            Task.Delay(5000).ContinueWith(t =>
            {
                if (_disposed) return;
                try { lock (_gate) _interfaces.Clear(); w.Start(); }
                catch (Exception ex) { Log.Write($"HID watcher restart failed: {ex}"); }
            }, TaskScheduler.Default);
        };
        _watcher.Start();
    }

    public async Task RefreshAsync()
    {
        List<Interface> battery;
        lock (_gate) battery = _interfaces.Values.Where(i => i.HasBattery).ToList();
        if (battery.Count == 0) return;
        bool changed = false;
        await Task.Run(() =>
        {
            foreach (var i in battery) changed |= ReadLevel(i);
        }).ConfigureAwait(false);
        if (changed) RaiseChanged();
    }

    /// <summary>One-off scan without a watcher (used by --diagnose).</summary>
    public async Task ScanOnceAsync()
    {
        var list = await DeviceInformation.FindAllAsync(InterfaceSelector, Properties, DeviceInformationKind.DeviceInterface).AsTask().ConfigureAwait(false);
        foreach (var di in list) OnAdded(di);
    }

    public IReadOnlyList<PeripheralDevice> GetDevices()
    {
        lock (_gate)
        {
            var result = new List<PeripheralDevice>();
            foreach (var group in _interfaces.Values.GroupBy(i => i.Container))
            {
                var withLevel = group.Where(i => i.HasBattery && i.Percent is not null).ToList();
                if (withLevel.Count == 0) continue;

                string name = withLevel.Select(i => i.Name).Concat(group.Select(i => i.Name))
                    .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "USB wireless device";
                result.Add(new PeripheralDevice(group.Key, name, Classify(name, group), withLevel[0].Percent, Name));
            }
            return result;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        try
        {
            if (_watcher is { Status: DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted }) _watcher.Stop();
        }
        catch { /* shutting down */ }
    }

    // ---------------------------------------------------------------------

    private void OnAdded(DeviceInformation di)
    {
        if (_disposed) return;
        try
        {
            Guid? container = di.Properties.TryGetValue(ContainerIdKey, out var c) && c is Guid g ? g : null;
            if (container == LocalMachineContainer) return; // built-in laptop hardware, not a peripheral

            var d = Hid.Read(di.Id);
            if (d is null) return;

            var i = new Interface
            {
                Id = di.Id,
                Container = container?.ToString("N") ?? "hid-" + di.Id,
                Name = string.IsNullOrWhiteSpace(d.Product) ? null : d.Product.Trim(),
                UsagePage = d.UsagePage,
                Usage = d.Usage,
                HasBattery = d.Values.Any(Hid.IsBatteryUsage),
            };
            lock (_gate) _interfaces[di.Id] = i;

            if (i.HasBattery)
            {
                Log.Write($"HID battery usage found: '{i.Name}' ({i.UsagePage:X4}:{i.Usage:X4})");
                ReadLevel(i);
                RaiseChanged();
            }
        }
        catch (Exception ex)
        {
            Log.Write($"HID inspect failed: {ex.Message}");
        }
    }

    /// <summary>Returns true if the level changed.</summary>
    private bool ReadLevel(Interface i)
    {
        int? percent;
        try { percent = Hid.ReadBatteryPercent(i.Id); }
        catch (Exception ex)
        {
            Log.Write($"HID battery read failed for '{i.Name}': {ex.Message}");
            percent = null;
        }
        lock (_gate)
        {
            if (i.Percent == percent) return false;
            i.Percent = percent;
            return true;
        }
    }

    /// <summary>Name first; otherwise what kind of input the device's other HID collections provide.</summary>
    private static DeviceKind Classify(string name, IEnumerable<Interface> group)
    {
        var byName = DeviceClassifier.Classify(name, null, null);
        if (byName != DeviceKind.Unknown) return byName;

        var usages = group.Select(i => (i.UsagePage, i.Usage)).ToHashSet();
        if (usages.Contains((0x01, 0x04)) || usages.Contains((0x01, 0x05))) return DeviceKind.Controller; // joystick / gamepad
        if (usages.Contains((0x01, 0x02)) && !usages.Contains((0x01, 0x06))) return DeviceKind.Mouse;
        if (usages.Contains((0x01, 0x06)) && !usages.Contains((0x01, 0x02))) return DeviceKind.Keyboard;
        if (usages.Contains((0x0C, 0x01)) && usages.Count <= 2) return DeviceKind.Headset; // consumer control only: typical headset
        return DeviceKind.Unknown;
    }

    private void RaiseChanged()
    {
        if (_disposed) return;
        try { Changed?.Invoke(); } catch (Exception ex) { Log.Write($"Changed handler: {ex}"); }
    }
}

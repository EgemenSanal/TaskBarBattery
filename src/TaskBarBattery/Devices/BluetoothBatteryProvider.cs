using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace TaskBarBattery.Devices;

/// <summary>
/// Reads the battery level Windows itself already collects for Bluetooth devices
/// (the value shown in Settings > Bluetooth &amp; devices).
///
/// Two event-driven watchers, joined on the Windows device container id:
///  1. Paired Bluetooth (Classic + LE) association endpoints: name, connected state, Class of Device.
///  2. PnP device nodes: the Bluetooth battery-level device property.
/// </summary>
internal sealed class BluetoothBatteryProvider : IBatteryProvider
{
    // DEVPKEY used by Windows for the Bluetooth battery level (byte, 0-100).
    public const string BatteryLevelKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    public const string ContainerIdKey = "System.Devices.ContainerId";
    public const string AepIsConnectedKey = "System.Devices.Aep.IsConnected";
    public const string AepContainerIdKey = "System.Devices.Aep.ContainerId";
    public const string AepCodMajorKey = "System.Devices.Aep.Bluetooth.Cod.Major";
    public const string AepCodMinorKey = "System.Devices.Aep.Bluetooth.Cod.Minor";

    public static readonly string[] AepProperties = { AepIsConnectedKey, AepContainerIdKey, AepCodMajorKey, AepCodMinorKey };
    public static readonly string[] AepPropertiesMinimal = { AepIsConnectedKey, AepContainerIdKey };
    public static readonly string[] NodeProperties = { BatteryLevelKey, ContainerIdKey };
    public const string NodeSelector = "System.Devices.Present:=System.StructuredQueryType.Boolean#True";

    public static string AepSelector =>
        $"({BluetoothDevice.GetDeviceSelectorFromPairingState(true)}) OR ({BluetoothLEDevice.GetDeviceSelectorFromPairingState(true)})";

    private sealed class NodeState
    {
        public Guid? Container;
        public int? Battery;
        public string? Name;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, DeviceInformation> _endpoints = new();
    private readonly Dictionary<string, NodeState> _nodes = new();
    private DeviceWatcher? _aepWatcher;
    private DeviceWatcher? _nodeWatcher;
    private volatile bool _disposed;

    public string Name => "Windows battery reporting";
    private static readonly Guid LocalMachineContainer = new("00000000-0000-0000-ffff-ffffffffffff");
    public event Action? Changed;

    public void Start()
    {
        _aepWatcher = CreateWatcher(AepSelector, AepProperties, AepPropertiesMinimal, DeviceInformationKind.AssociationEndpoint);
        _aepWatcher.Added += (_, di) => { lock (_gate) _endpoints[di.Id] = di; RaiseChanged(); };
        _aepWatcher.Updated += (_, u) =>
        {
            lock (_gate) { if (_endpoints.TryGetValue(u.Id, out var di)) di.Update(u); }
            RaiseChanged();
        };
        _aepWatcher.Removed += (_, u) => { lock (_gate) _endpoints.Remove(u.Id); RaiseChanged(); };
        _aepWatcher.EnumerationCompleted += (_, _) => RaiseChanged();
        _aepWatcher.Stopped += (w, _) => RestartLater(w, () => { lock (_gate) _endpoints.Clear(); });

        _nodeWatcher = CreateWatcher(NodeSelector, NodeProperties, null, DeviceInformationKind.Device);
        _nodeWatcher.Added += (_, di) => { if (StoreNode(di.Id, di.Properties, isNew: true, di.Name)) RaiseChanged(); };
        _nodeWatcher.Updated += (_, u) => { if (StoreNode(u.Id, u.Properties, isNew: false, null)) RaiseChanged(); };
        _nodeWatcher.Removed += (_, u) =>
        {
            bool hadBattery;
            lock (_gate) hadBattery = _nodes.Remove(u.Id, out var s) && s.Battery is not null;
            if (hadBattery) RaiseChanged();
        };
        _nodeWatcher.EnumerationCompleted += (_, _) => RaiseChanged();
        _nodeWatcher.Stopped += (w, _) => RestartLater(w, () => { lock (_gate) _nodes.Clear(); });

        _aepWatcher.Start();
        _nodeWatcher.Start();
    }

    /// <summary>Full re-read; a safety net in case a watcher misses a change.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            var aeps = await FindAll(AepSelector, AepProperties, AepPropertiesMinimal, DeviceInformationKind.AssociationEndpoint).ConfigureAwait(false);
            var nodes = await FindAll(NodeSelector, NodeProperties, null, DeviceInformationKind.Device).ConfigureAwait(false);
            lock (_gate)
            {
                _endpoints.Clear();
                foreach (var di in aeps) _endpoints[di.Id] = di;
                _nodes.Clear();
            }
            foreach (var di in nodes) StoreNode(di.Id, di.Properties, isNew: true, di.Name);
            RaiseChanged();
        }
        catch (Exception ex)
        {
            Log.Write($"Bluetooth refresh failed: {ex}");
        }
    }

    public IReadOnlyList<PeripheralDevice> GetDevices()
    {
        lock (_gate)
        {
            var batteryByContainer = new Dictionary<Guid, int>();
            foreach (var n in _nodes.Values)
                if (n.Container is Guid c && n.Battery is int b)
                    batteryByContainer[c] = b;

            var result = new List<PeripheralDevice>();
            foreach (var group in _endpoints.Values.GroupBy(di => ReadGuid(Prop(di.Properties, AepContainerIdKey))?.ToString("N") ?? di.Id))
            {
                bool connected = group.Any(di => Prop(di.Properties, AepIsConnectedKey) is true);
                if (!connected) continue;

                string name = group.Select(di => di.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "Bluetooth device";
                int? major = group.Select(di => ReadInt(Prop(di.Properties, AepCodMajorKey))).FirstOrDefault(v => v is not null);
                int? minor = group.Select(di => ReadInt(Prop(di.Properties, AepCodMinorKey))).FirstOrDefault(v => v is not null);

                int? battery = Guid.TryParseExact(group.Key, "N", out var container) && batteryByContainer.TryGetValue(container, out var b) ? b : null;

                result.Add(new PeripheralDevice(group.Key, name, DeviceClassifier.Classify(name, major, minor), battery, Name));
            }

            // Devices that aren't paired Bluetooth endpoints but for which Windows still reports a level
            // (a present device node carries it, so the device is attached).
            var endpointContainers = _endpoints.Values
                .Select(di => ReadGuid(Prop(di.Properties, AepContainerIdKey)))
                .Where(g => g is not null).Select(g => g!.Value).ToHashSet();
            foreach (var n in _nodes.Values)
            {
                if (n.Container is not Guid c || n.Battery is not int b) continue;
                if (c == LocalMachineContainer || endpointContainers.Contains(c)) continue;
                string key = c.ToString("N");
                if (result.Any(d => d.Key == key)) continue;
                string name = n.Name ?? "Wireless device";
                result.Add(new PeripheralDevice(key, name, DeviceClassifier.Classify(name, null, null), b, Name));
            }
            return result;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var w in new[] { _aepWatcher, _nodeWatcher })
        {
            try
            {
                if (w is { Status: DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted }) w.Stop();
            }
            catch { /* shutting down */ }
        }
    }

    // ---------------------------------------------------------------------

    /// <summary>Returns true when the change affects a battery value.</summary>
    private bool StoreNode(string id, IReadOnlyDictionary<string, object> props, bool isNew, string? name)
    {
        lock (_gate)
        {
            if (!_nodes.TryGetValue(id, out var s))
            {
                s = new NodeState();
                _nodes[id] = s;
            }
            if (props.TryGetValue(ContainerIdKey, out var c) && ReadGuid(c) is Guid g) s.Container = g;
            if (!string.IsNullOrWhiteSpace(name)) s.Name = name;

            int? before = s.Battery;
            if (props.TryGetValue(BatteryLevelKey, out var v)) s.Battery = ReadBattery(v);
            else if (isNew) s.Battery = null;
            return s.Battery != before;
        }
    }

    private void RaiseChanged()
    {
        if (_disposed) return;
        try { Changed?.Invoke(); } catch (Exception ex) { Log.Write($"Changed handler: {ex}"); }
    }

    private void RestartLater(DeviceWatcher watcher, Action clear)
    {
        if (_disposed) return;
        Log.Write($"Watcher stopped ({watcher.Status}); restarting in 5 s");
        _ = Task.Delay(5000).ContinueWith(_ =>
        {
            if (_disposed) return;
            try { clear(); watcher.Start(); }
            catch (Exception ex) { Log.Write($"Watcher restart failed: {ex}"); }
        }, TaskScheduler.Default);
    }

    /// <summary>Creates a watcher; if Windows rejects an optional property name, retries with the minimal set.</summary>
    private static DeviceWatcher CreateWatcher(string aqs, string[] props, string[]? fallback, DeviceInformationKind kind)
    {
        try { return DeviceInformation.CreateWatcher(aqs, props, kind); }
        catch (Exception ex) when (fallback is not null)
        {
            Log.Write($"CreateWatcher with full properties failed ({ex.Message}); using minimal set");
            return DeviceInformation.CreateWatcher(aqs, fallback, kind);
        }
    }

    internal static async Task<IReadOnlyList<DeviceInformation>> FindAll(string aqs, string[] props, string[]? fallback, DeviceInformationKind kind)
    {
        try { return await DeviceInformation.FindAllAsync(aqs, props, kind).AsTask().ConfigureAwait(false); }
        catch (Exception) when (fallback is not null)
        {
            return await DeviceInformation.FindAllAsync(aqs, fallback, kind).AsTask().ConfigureAwait(false);
        }
    }

    private static object? Prop(IReadOnlyDictionary<string, object> props, string key) =>
        props.TryGetValue(key, out var v) ? v : null;

    internal static Guid? ReadGuid(object? v) => v switch
    {
        Guid g => g,
        string s when Guid.TryParse(s, out var g) => g,
        _ => null,
    };

    internal static int? ReadInt(object? v)
    {
        try { return v is null ? null : Convert.ToInt32(v); }
        catch { return null; }
    }

    /// <summary>Only accept a real 0-100 value; anything else means "not reported".</summary>
    internal static int? ReadBattery(object? v) => ReadInt(v) is int b && b is >= 0 and <= 100 ? b : null;
}

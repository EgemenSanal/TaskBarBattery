namespace TaskBarBattery.Devices;

/// <summary>Merges all providers into one device list. Earlier providers win on battery values.</summary>
internal sealed class DeviceMonitor : IDisposable
{
    private readonly IBatteryProvider[] _providers;

    public DeviceMonitor(params IBatteryProvider[] providers) => _providers = providers;

    public event Action? Changed;

    public void Start()
    {
        foreach (var p in _providers)
        {
            p.Changed += () => Changed?.Invoke();
            try { p.Start(); }
            catch (Exception ex) { Log.Write($"Provider '{p.Name}' failed to start: {ex}"); }
        }
    }

    public Task RefreshAsync() => Task.WhenAll(_providers.Select(p => p.RefreshAsync()));

    public IReadOnlyList<PeripheralDevice> GetDevices()
    {
        var byKey = new Dictionary<string, PeripheralDevice>();
        foreach (var p in _providers)
        {
            IReadOnlyList<PeripheralDevice> list;
            try { list = p.GetDevices(); }
            catch (Exception ex) { Log.Write($"Provider '{p.Name}' GetDevices: {ex}"); continue; }

            foreach (var d in list)
            {
                if (!byKey.TryGetValue(d.Key, out var existing))
                    byKey[d.Key] = d;
                else if (existing.BatteryPercent is null && d.BatteryPercent is not null)
                    byKey[d.Key] = existing with { BatteryPercent = d.BatteryPercent, Source = d.Source };
            }
        }
        return byKey.Values
            .OrderBy(d => d.Kind)
            .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public void Dispose()
    {
        foreach (var p in _providers) p.Dispose();
    }
}

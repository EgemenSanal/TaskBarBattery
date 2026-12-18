namespace TaskBarBattery.Devices;

internal enum DeviceKind { Unknown, Mouse, Keyboard, Headphones, Headset, Controller, Speaker, Pen, Phone }

/// <summary>A connected peripheral. BatteryPercent is null when the device does not report a level.</summary>
internal sealed record PeripheralDevice(
    string Key,           // stable identity (Windows device container id)
    string Name,
    DeviceKind Kind,
    int? BatteryPercent,
    string Source,        // which provider produced the battery value
    string? Note = null); // extra status shown to the user, e.g. "charging"

/// <summary>A source of devices and battery levels. Add new ones (GATT, gamepads, vendor SDKs) by implementing this.</summary>
internal interface IBatteryProvider : IDisposable
{
    string Name { get; }

    /// <summary>Raised from any thread when devices or levels may have changed.</summary>
    event Action? Changed;

    void Start();
    Task RefreshAsync();
    IReadOnlyList<PeripheralDevice> GetDevices();
}

internal static class DeviceKindText
{
    public static string Label(DeviceKind kind) => kind switch
    {
        DeviceKind.Mouse => "Mouse",
        DeviceKind.Keyboard => "Keyboard",
        DeviceKind.Headphones => "Headphones",
        DeviceKind.Headset => "Headset",
        DeviceKind.Controller => "Controller",
        DeviceKind.Speaker => "Speaker",
        DeviceKind.Pen => "Pen",
        DeviceKind.Phone => "Phone",
        _ => "Device",
    };
}

namespace TaskBarBattery.Devices;

/// <summary>Works out a device type from its Bluetooth Class of Device, falling back to its name.</summary>
internal static class DeviceClassifier
{
    // Bluetooth Class of Device major classes.
    private const int MajorPhone = 2, MajorAudioVideo = 4, MajorPeripheral = 5;

    public static DeviceKind Classify(string name, int? codMajor, int? codMinor)
    {
        var fromCod = FromClassOfDevice(codMajor, codMinor);
        return fromCod != DeviceKind.Unknown ? fromCod : FromName(name);
    }

    private static DeviceKind FromClassOfDevice(int? major, int? minor)
    {
        if (major is null) return DeviceKind.Unknown;
        int m = minor ?? 0;
        switch (major.Value)
        {
            case MajorPhone:
                return DeviceKind.Phone;
            case MajorAudioVideo:
                return m switch
                {
                    1 or 2 => DeviceKind.Headset,      // wearable headset / hands-free
                    6 => DeviceKind.Headphones,
                    5 or 7 => DeviceKind.Speaker,      // loudspeaker / portable audio
                    _ => DeviceKind.Unknown,
                };
            case MajorPeripheral:
                // Minor (6 bits): bits 4-5 keyboard/pointing, bits 0-3 sub-type.
                int sub = m & 0x0F;
                if (sub is 1 or 2) return DeviceKind.Controller; // joystick / gamepad
                if (sub == 5) return DeviceKind.Pen;           // digitizer tablet
                return (m & 0x30) switch
                {
                    0x10 => DeviceKind.Keyboard,
                    0x20 => DeviceKind.Mouse,
                    0x30 => DeviceKind.Keyboard,               // combo keyboard + pointing
                    _ => DeviceKind.Unknown,
                };
            default:
                return DeviceKind.Unknown;
        }
    }

    private static readonly (DeviceKind Kind, string[] Words)[] NameRules =
    {
        (DeviceKind.Controller, new[] { "controller", "gamepad", "xbox", "dualsense", "dualshock", "joy-con", "8bitdo" }),
        (DeviceKind.Mouse,      new[] { "mouse", "mx master", "mx anywhere", "trackball", "trackpad", "mx ergo" }),
        (DeviceKind.Keyboard,   new[] { "keyboard", "keys", "mx mechanical", "k380", "k780", "keychron" }),
        (DeviceKind.Headset,    new[] { "headset" }),
        (DeviceKind.Headphones, new[] { "headphone", "buds", "airpods", "earbuds", "wh-", "wf-", "quietcomfort", "qc ", "beats", "soundcore", "jabra", "momentum" }),
        (DeviceKind.Speaker,    new[] { "speaker", "soundlink", "boombox" }),
        (DeviceKind.Pen,        new[] { "pen", "stylus" }),
        (DeviceKind.Phone,      new[] { "iphone", "galaxy s", "pixel ", "phone" }),
    };

    private static DeviceKind FromName(string name)
    {
        string n = name.ToLowerInvariant();
        foreach (var (kind, words) in NameRules)
            foreach (var w in words)
                if (n.Contains(w)) return kind;
        return DeviceKind.Unknown;
    }
}

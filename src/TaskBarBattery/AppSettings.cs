using Microsoft.Win32;

namespace TaskBarBattery;

internal enum IconStyle { Percentage = 0, DevicePicture = 1 }

/// <summary>Tiny settings store in HKCU\Software\TaskBarBattery. No files.</summary>
internal static class AppSettings
{
    private const string KeyPath = @"Software\TaskBarBattery";

    public static IconStyle IconStyle
    {
        get => ReadInt("IconStyle", 0) == 1 ? IconStyle.DevicePicture : IconStyle.Percentage;
        set => WriteInt("IconStyle", (int)value);
    }

    public static bool FirstRunDone
    {
        get => ReadInt("FirstRunDone", 0) == 1;
        set => WriteInt("FirstRunDone", value ? 1 : 0);
    }

    private static int ReadInt(string name, int fallback)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue(name) is int v ? v : fallback;
        }
        catch { return fallback; }
    }

    private static void WriteInt(string name, int value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
            key.SetValue(name, value, RegistryValueKind.DWord);
        }
        catch (Exception ex) { Log.Write($"Settings write failed: {ex}"); }
    }

    /// <summary>True when the taskbar uses the light theme (affects icon foreground color).</summary>
    public static bool TaskbarIsLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int v && v != 0;
        }
        catch { return false; }
    }
}

# TaskBarBattery

Shows the battery level of your wireless peripherals as icons in the Windows 11 notification area (system tray), one icon per device.

- **Percentage style** (default): the number itself, colored green (70–100%), yellow (30–69%) or red (0–29%).
- **Device picture style**: a mouse/keyboard/headphones/controller symbol with a colored battery bar.
- Hover an icon for the device name and exact level; click it for the menu (connected devices, Refresh, Icon style, Show icons on taskbar…, Start with Windows, Exit).
- Event-driven: updates when Windows reports a change; a full re-read every 5 minutes is only a safety net.
- No window, no admin rights, no network access, no telemetry. Settings live in `HKCU\Software\TaskBarBattery`.

## Build (macOS, Apple Silicon)

```sh
brew install --cask dotnet-sdk     # once
./build.sh                         # -> dist/TaskBarBattery.exe
```

`build.sh` runs:

```sh
dotnet publish src/TaskBarBattery/TaskBarBattery.csproj -c Release -r win-x64 --self-contained true -o dist
```

Output: one self-contained `TaskBarBattery.exe` (~11 MB, Windows x64). No .NET install needed on Windows.

The app is plain Win32 + Windows Runtime APIs called from C# (.NET 10). It uses no WPF or WinForms, so cross-compiling from macOS is fully supported (`EnableWindowsTargeting`).

## Install on Windows 11

1. Create `%LOCALAPPDATA%\Programs\TaskBarBattery\` and copy `TaskBarBattery.exe` there.
   Keep it in a fixed place: Windows remembers which tray icons you chose to show *per exe path*.
2. Double-click it. Nothing opens; icons appear in the tray (possibly behind the **^** arrow).
   The first time, SmartScreen may say "Windows protected your PC" because the exe is unsigned: **More info → Run anyway**.
3. Click any TaskBarBattery icon → **Show icons on taskbar…** → turn on the TaskBarBattery entries under *Other system tray icons*. (Or drag icons from the ^ overflow onto the taskbar.)
4. "Start with Windows" is enabled automatically on first launch (`HKCU\…\Run`). Toggle it from the menu.

**Uninstall:** untick *Start with Windows*, choose *Exit*, delete the folder, and optionally the `HKCU\Software\TaskBarBattery` registry key.

## Troubleshooting

| Command | Purpose |
|---|---|
| `TaskBarBattery.exe --diagnose` | Writes `%TEMP%\TaskBarBattery-diagnostics.txt` listing everything Windows reports about your Bluetooth devices and battery properties, then opens it. |
| `TaskBarBattery.exe --log` | Runs normally and writes `%TEMP%\TaskBarBattery.log`. |

> **Privacy:** the diagnostics file contains your device names and their Bluetooth hardware addresses (inside the `Id` / `Instance` lines). Nothing is sent anywhere by the app. If you share the file publicly, e.g. in a GitHub issue, replace the addresses (12 hex digits such as `a1b2c3d4e5f6` or `a1:b2:c3:d4:e5:f6`) with `xx` first.

If a device shows "battery not reported", check *Settings → Bluetooth & devices*. If Windows doesn't show a percentage there either, see [docs/COMPATIBILITY.md](docs/COMPATIBILITY.md).

## Project layout

```
src/TaskBarBattery/
  Program.cs                 entry, single instance, --diagnose / --log
  Tray/TrayApp.cs            hidden window, message loop, menu, icon sync
  Tray/TrayIcon.cs           one Shell_NotifyIcon icon
  Tray/IconRenderer.cs       draws icons (GDI, 4x supersampled, DPI-aware)
  Devices/IBatteryProvider   plug-in interface (PeripheralDevice.cs)
  Devices/BluetoothBatteryProvider.cs   Windows' own Bluetooth battery level
  Devices/DeviceMonitor.cs   merges providers
  Devices/DeviceClassifier.cs Class-of-Device / name → mouse, keyboard, …
  Startup/StartupManager.cs  HKCU Run key
  AppSettings.cs, Log.cs, Diagnostics.cs, Interop/Native.cs
```

## License

[MIT](LICENSE)

using System.Runtime.InteropServices;
using TaskBarBattery.Devices;
using TaskBarBattery.Startup;
using static TaskBarBattery.Interop.Native;

namespace TaskBarBattery.Tray;

/// <summary>
/// Owns a hidden window (needed to receive tray callbacks and the TaskbarCreated broadcast;
/// message-only windows do not get broadcasts), one tray icon per device with a battery level,
/// and the context menu.
/// </summary>
internal sealed class TrayApp
{
    private const uint WM_TRAY = WM_APP + 1;
    private const uint WM_DEVICES_CHANGED = WM_APP + 2;
    private const ushort AppIconId = 1;
    private static readonly UIntPtr RefreshTimerId = 1;
    private static readonly UIntPtr PromoteTimerId = 2;
    private const uint RefreshIntervalMs = 5 * 60 * 1000; // safety net only; updates are event-driven

    private const int CmdRefresh = 1, CmdStartup = 2, CmdStylePercent = 3, CmdStyleDevice = 4, CmdTaskbarSettings = 5, CmdExit = 6, CmdAutoShow = 7;

    private readonly DeviceMonitor _monitor = new(new BluetoothBatteryProvider(), new HidBatteryProvider());
    private readonly Dictionary<string, TrayIcon> _icons = new();
    private IReadOnlyList<PeripheralDevice> _devices = Array.Empty<PeripheralDevice>();
    private TrayIcon? _appIcon;
    private WndProc? _wndProc; // keep the delegate alive
    private IntPtr _hwnd;
    private uint _taskbarCreated;
    private int _changePending;
    private bool _balloonPending;
    private bool _promotePending;
    private int _promoteAttempts;

    public int Run()
    {
        TryEnableDarkMenus();
        CreateWindow();
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");

        if (!AppSettings.FirstRunDone)
        {
            StartupManager.SetEnabled(true);
            _balloonPending = true;
            AppSettings.FirstRunDone = true;
        }
        else
        {
            StartupManager.RepairPathIfEnabled();
        }

        _monitor.Changed += OnMonitorChanged;
        _monitor.Start();
        SetTimer(_hwnd, RefreshTimerId, RefreshIntervalMs, IntPtr.Zero);
        SyncIcons();

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        Shutdown();
        return 0;
    }

    // ---- Window ------------------------------------------------------------

    private void CreateWindow()
    {
        _wndProc = WindowProc;
        IntPtr hInstance = GetModuleHandleW(null);
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            lpszClassName = "TaskBarBattery.Hidden",
        };
        if (RegisterClassExW(ref wc) == 0)
            throw new InvalidOperationException($"RegisterClassEx failed ({Marshal.GetLastPInvokeError()})");

        // Never shown. Positioned at 0,0 so its DPI is the primary monitor's (where the tray lives).
        _hwnd = CreateWindowExW(WS_EX_TOOLWINDOW, wc.lpszClassName, "TaskBarBattery", WS_OVERLAPPED,
            0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWindowEx failed ({Marshal.GetLastPInvokeError()})");
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch (msg)
            {
                case WM_TRAY:
                    uint evt = (uint)(lParam.ToInt64() & 0xFFFF);
                    if (evt is WM_CONTEXTMENU or NIN_SELECT or NIN_KEYSELECT)
                        ShowMenu();
                    return IntPtr.Zero;

                case WM_DEVICES_CHANGED:
                    Interlocked.Exchange(ref _changePending, 0);
                    SyncIcons();
                    return IntPtr.Zero;

                case WM_TIMER:
                    if ((nuint)wParam == PromoteTimerId) PromoteIcons();
                    else _ = _monitor.RefreshAsync();
                    return IntPtr.Zero;

                case WM_SETTINGCHANGE:
                case WM_DISPLAYCHANGE:
                case WM_DPICHANGED:
                    SyncIcons(); // theme / scaling may have changed; only re-renders what differs
                    break;

                case WM_DESTROY:
                    PostQuitMessage(0);
                    return IntPtr.Zero;
            }

            if (msg == _taskbarCreated && _taskbarCreated != 0)
            {
                foreach (var icon in _icons.Values) icon.ReAdd();
                _appIcon?.ReAdd();
                return IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"WindowProc 0x{msg:X}: {ex}");
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    /// <summary>Called on watcher threads. Coalesces bursts into one UI-thread update.</summary>
    private void OnMonitorChanged()
    {
        if (Interlocked.Exchange(ref _changePending, 1) == 0)
            PostMessageW(_hwnd, WM_DEVICES_CHANGED, IntPtr.Zero, IntPtr.Zero);
    }

    // ---- Icons -------------------------------------------------------------

    private void SyncIcons()
    {
        _devices = _monitor.GetDevices();
        int size = IconSize();
        bool light = AppSettings.TaskbarIsLight();
        var style = AppSettings.IconStyle;

        var withBattery = _devices.Where(d => d.BatteryPercent is not null).ToList();
        var keep = new HashSet<string>();
        foreach (var d in withBattery)
        {
            keep.Add(d.Key);
            if (!_icons.TryGetValue(d.Key, out var icon))
            {
                icon = new TrayIcon(_hwnd, AllocateId(d.Key), WM_TRAY);
                _icons[d.Key] = icon;
                Log.Write($"Icon {icon.Id} added for '{d.Name}' ({d.Kind})");
            }
            icon.Update(new IconVisual(d.Kind, d.BatteryPercent, style, size, light, false), Tooltip(d));
        }

        foreach (var key in _icons.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            _icons[key].Dispose();
            _icons.Remove(key);
        }

        // The plain TaskBarBattery icon only appears when there is nothing else to click.
        if (_icons.Count == 0)
        {
            _appIcon ??= new TrayIcon(_hwnd, AppIconId, WM_TRAY);
            string tip = _devices.Count == 0
                ? "TaskBarBattery\nNo connected Bluetooth devices"
                : "TaskBarBattery\nConnected devices don't report battery";
            _appIcon.Update(new IconVisual(DeviceKind.Unknown, null, style, size, light, true), tip);
        }
        else if (_appIcon is not null)
        {
            _appIcon.Dispose();
            _appIcon = null;
        }

        SchedulePromotion();

        if (_balloonPending)
        {
            var first = _icons.Values.FirstOrDefault() ?? _appIcon;
            if (first is not null)
            {
                first.ShowBalloon("TaskBarBattery is running",
                    "Battery levels of your wireless devices now appear in the taskbar. Click an icon for options.");
                _balloonPending = false;
            }
        }
    }

    // ---- Taskbar visibility -------------------------------------------------

    private IEnumerable<TrayIcon> AllIcons() =>
        _appIcon is null ? _icons.Values : _icons.Values.Append(_appIcon);

    /// <summary>Explorer registers a new icon shortly after NIM_ADD, so promote a moment later.</summary>
    private void SchedulePromotion()
    {
        if (!AppSettings.AutoShowIcons || _promotePending) return;
        var done = AppSettings.PromotedIconIds;
        if (AllIcons().All(i => done.Contains(i.Id))) return;
        _promotePending = true;
        _promoteAttempts = 0;
        SetTimer(_hwnd, PromoteTimerId, 1500, IntPtr.Zero);
    }

    private void PromoteIcons()
    {
        KillTimer(_hwnd, PromoteTimerId);
        var icons = AllIcons().ToList();
        var promoted = TrayPromotion.PromoteNew(icons.Select(i => i.Id).ToList(), out var missing);
        foreach (var icon in icons.Where(i => promoted.Contains(i.Id)))
            icon.Recreate(); // make Explorer apply the new setting now

        if (missing.Count > 0 && ++_promoteAttempts < 5)
        {
            SetTimer(_hwnd, PromoteTimerId, 2000, IntPtr.Zero); // not registered yet; try again
            return;
        }
        if (missing.Count > 0) Log.Write($"Icons never registered for promotion: {string.Join(", ", missing)}");
        _promotePending = false;
    }

    /// <summary>Stable 16-bit id per device, so Windows remembers its visibility setting.</summary>
    private ushort AllocateId(string key)
    {
        uint h = 2166136261;
        foreach (char c in key) h = (h ^ c) * 16777619;
        ushort id = (ushort)(2 + h % 65000);
        var used = _icons.Values.Select(i => i.Id).ToHashSet();
        while (used.Contains(id) || id == AppIconId) id = (ushort)(id >= 65001 ? 2 : id + 1);
        return id;
    }

    private int IconSize()
    {
        uint dpi = GetDpiForWindow(_hwnd);
        if (dpi == 0) dpi = 96;
        int size = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
        return size > 0 ? size : 16;
    }

    private static string Tooltip(PeripheralDevice d) =>
        $"{d.Name}\n{DeviceKindText.Label(d.Kind)} · " +
        (d.BatteryPercent is int p ? $"{p}%" : "battery level not reported") +
        (d.Note is null ? "" : $" · {d.Note}");

    // ---- Menu --------------------------------------------------------------

    private void ShowMenu()
    {
        IntPtr menu = CreatePopupMenu();
        IntPtr styleMenu = CreatePopupMenu();
        try
        {
            AppendMenuW(menu, MF_STRING | MF_GRAYED, 0, "Connected devices");
            if (_devices.Count == 0)
            {
                AppendMenuW(menu, MF_STRING | MF_GRAYED, 0, "    None found");
            }
            foreach (var d in _devices)
            {
                string level = (d.BatteryPercent is int p ? $"{p}%" : "battery not reported") + (d.Note is null ? "" : $" ({d.Note})");
                string text = $"    {d.Name} ({DeviceKindText.Label(d.Kind)})\t{level}".Replace("&", "&&");
                AppendMenuW(menu, MF_STRING, 0, text);
            }

            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, CmdRefresh, "Refresh");

            var style = AppSettings.IconStyle;
            AppendMenuW(styleMenu, MF_STRING | MFT_RADIOCHECK | (style == IconStyle.Percentage ? MF_CHECKED : 0), CmdStylePercent, "Percentage");
            AppendMenuW(styleMenu, MF_STRING | MFT_RADIOCHECK | (style == IconStyle.DevicePicture ? MF_CHECKED : 0), CmdStyleDevice, "Device picture with bar");
            AppendMenuW(menu, MF_STRING | MF_POPUP, (UIntPtr)(ulong)styleMenu, "Icon style");

            AppendMenuW(menu, MF_STRING | (AppSettings.AutoShowIcons ? MF_CHECKED : 0), CmdAutoShow, "Show new device icons on taskbar");
            AppendMenuW(menu, MF_STRING, CmdTaskbarSettings, "Taskbar icon settings…");
            AppendMenuW(menu, MF_STRING | (StartupManager.IsEnabled ? MF_CHECKED : 0), CmdStartup, "Start with Windows");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, CmdExit, "Exit");

            GetCursorPos(out var pt);
            SetForegroundWindow(_hwnd); // required so the menu closes when clicking elsewhere
            int cmd = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            Execute(cmd);
        }
        finally
        {
            DestroyMenu(menu); // also destroys the attached submenu
        }
    }

    private void Execute(int cmd)
    {
        switch (cmd)
        {
            case CmdRefresh:
                _ = _monitor.RefreshAsync();
                break;
            case CmdStartup:
                StartupManager.SetEnabled(!StartupManager.IsEnabled);
                break;
            case CmdStylePercent:
                AppSettings.IconStyle = IconStyle.Percentage;
                SyncIcons();
                break;
            case CmdStyleDevice:
                AppSettings.IconStyle = IconStyle.DevicePicture;
                SyncIcons();
                break;
            case CmdAutoShow:
                AppSettings.AutoShowIcons = !AppSettings.AutoShowIcons;
                SchedulePromotion();
                break;
            case CmdTaskbarSettings:
                ShellExecuteW(IntPtr.Zero, "open", "ms-settings:taskbar", null, null, 1);
                break;
            case CmdExit:
                Shutdown(); // remove icons while the window still exists
                DestroyWindow(_hwnd);
                break;
        }
    }

    private bool _shutDown;

    private void Shutdown()
    {
        if (_shutDown) return;
        _shutDown = true;
        KillTimer(_hwnd, RefreshTimerId);
        KillTimer(_hwnd, PromoteTimerId);
        _monitor.Changed -= OnMonitorChanged;
        _monitor.Dispose();
        foreach (var icon in _icons.Values) icon.Dispose();
        _icons.Clear();
        _appIcon?.Dispose();
        _appIcon = null;
    }
}

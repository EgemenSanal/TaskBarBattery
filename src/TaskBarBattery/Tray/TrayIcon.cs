using System.Runtime.InteropServices;
using static TaskBarBattery.Interop.Native;

namespace TaskBarBattery.Tray;

/// <summary>
/// One notification-area icon. Identified by (window, uID) rather than a GUID, so Windows
/// remembers the user's "show on taskbar" choice per uID while the exe path stays the same.
/// uID must fit in 16 bits: NOTIFYICON_VERSION_4 reports it in HIWORD(lParam).
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly IntPtr _hwnd;
    private readonly uint _callbackMessage;
    private IntPtr _hIcon;
    private IconVisual? _visual;
    private string _tip = "";
    private bool _added;

    public TrayIcon(IntPtr hwnd, ushort id, uint callbackMessage)
    {
        _hwnd = hwnd;
        Id = id;
        _callbackMessage = callbackMessage;
    }

    public ushort Id { get; }

    public void Update(IconVisual visual, string tip)
    {
        IntPtr oldIcon = IntPtr.Zero;
        bool changed = false;

        if (_visual != visual)
        {
            oldIcon = _hIcon;
            _hIcon = IconRenderer.Render(visual);
            _visual = visual;
            changed = true;
        }
        if (_tip != tip)
        {
            _tip = tip;
            changed = true;
        }

        if (!_added) Add();
        else if (changed) Send(NIM_MODIFY, NIF_ICON | NIF_TIP | NIF_SHOWTIP);

        if (oldIcon != IntPtr.Zero) DestroyIcon(oldIcon);
    }

    /// <summary>Call after Explorer restarts (TaskbarCreated): the shell has forgotten every icon.</summary>
    public void ReAdd()
    {
        _added = false;
        Add();
    }

    /// <summary>Remove and add again so Explorer re-reads this icon's visibility setting.</summary>
    public void Recreate()
    {
        if (_added)
        {
            var d = NewData(0);
            Shell_NotifyIconW(NIM_DELETE, ref d);
        }
        _added = false;
        Add();
    }

    public void ShowBalloon(string title, string text)
    {
        if (!_added) return;
        var d = NewData(NIF_INFO);
        d.szInfoTitle = Truncate(title, 63);
        d.szInfo = Truncate(text, 255);
        d.dwInfoFlags = NIIF_INFO | NIIF_NOSOUND;
        Shell_NotifyIconW(NIM_MODIFY, ref d);
    }

    private void Add()
    {
        if (_hIcon == IntPtr.Zero) return;
        var d = NewData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        _added = Shell_NotifyIconW(NIM_ADD, ref d);
        if (_added)
        {
            var v = NewData(0);
            v.uVersion = NOTIFYICON_VERSION_4;
            Shell_NotifyIconW(NIM_SETVERSION, ref v);
        }
        else
        {
            Log.Write($"NIM_ADD failed for icon {Id} (error {Marshal.GetLastPInvokeError()})");
        }
    }

    private void Send(uint message, uint flags)
    {
        var d = NewData(flags);
        if (!Shell_NotifyIconW(message, ref d))
        {
            // Icon vanished (e.g. Explorer restarted before we saw TaskbarCreated): add it back.
            _added = false;
            Add();
        }
    }

    private NOTIFYICONDATAW NewData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = Id,
        uFlags = flags,
        uCallbackMessage = _callbackMessage,
        hIcon = _hIcon,
        szTip = Truncate(_tip, 127),
        szInfo = "",
        szInfoTitle = "",
    };

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public void Dispose()
    {
        if (_added)
        {
            var d = NewData(0);
            Shell_NotifyIconW(NIM_DELETE, ref d);
            _added = false;
        }
        if (_hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
    }
}

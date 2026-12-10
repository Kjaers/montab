using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.App;

/// <summary>
/// The Windows taskbar, for "Hide the Windows taskbar": its windows (one per display that
/// shows it), its auto-hide state, and opening Start without it.
/// </summary>
internal static unsafe class Taskbar
{
    const string PrimaryClass = "Shell_TrayWnd";
    const string SecondaryClass = "Shell_SecondaryTrayWnd";
    const uint AbsAutoHide = 0x1;           // ABS_AUTOHIDE
    const uint ScTaskList = 0xF130;         // SC_TASKLIST: the taskbar opens Start

    /// <summary>The taskbar windows: the main one and one per extra display that shows it.</summary>
    public static List<HWND> Windows()
    {
        var bars = new List<HWND>();
        var main = PInvoke.FindWindowEx(default, default, PrimaryClass, null);
        if (main != default)
            bars.Add(main);
        HWND next = default;
        while ((next = PInvoke.FindWindowEx(default, next, SecondaryClass, null)) != default)
            bars.Add(next);
        return bars;
    }

    public static bool IsTaskbar(HWND hwnd)
    {
        Span<char> buffer = stackalloc char[32];
        fixed (char* p = buffer)
        {
            int length = PInvoke.GetClassName(hwnd, p, buffer.Length);
            var name = buffer[..Math.Max(0, length)];
            return name.SequenceEqual(PrimaryClass) || name.SequenceEqual(SecondaryClass);
        }
    }

    /// <summary>Hide or show every taskbar window. Asynchronous: Explorer's thread does it.</summary>
    public static void SetVisible(bool visible)
    {
        foreach (var bar in Windows())
            PInvoke.ShowWindowAsync(bar, visible ? SHOW_WINDOW_CMD.SW_SHOWNA : SHOW_WINDOW_CMD.SW_HIDE);
    }

    /// <summary>
    /// The taskbar's "Automatically hide" setting (the same as in Windows Settings). A hidden
    /// taskbar that isn't auto-hide still keeps its strip of the screen reserved.
    /// </summary>
    public static bool AutoHide
    {
        get => (State() & AbsAutoHide) != 0;
        set
        {
            uint state = State();
            var abd = new APPBARDATA
            {
                cbSize = (uint)sizeof(APPBARDATA),
                hWnd = PInvoke.FindWindowEx(default, default, PrimaryClass, null),
                lParam = (nint)(value ? state | AbsAutoHide : state & ~AbsAutoHide),
            };
            PInvoke.SHAppBarMessage(PInvoke.ABM_SETSTATE, ref abd);
        }
    }

    static uint State()
    {
        var abd = new APPBARDATA { cbSize = (uint)sizeof(APPBARDATA) };
        return (uint)PInvoke.SHAppBarMessage(PInvoke.ABM_GETSTATE, ref abd);
    }

    /// <summary>
    /// Open Start, also while the taskbar is hidden: the taskbar's own "task list" command
    /// (posted, so it works even when an elevated window has focus, unlike a faked Win key).
    /// </summary>
    public static void OpenStart()
    {
        var main = PInvoke.FindWindowEx(default, default, PrimaryClass, null);
        if (main != default)
            PInvoke.PostMessage(main, PInvoke.WM_SYSCOMMAND, new WPARAM(ScTaskList), default);
    }
}

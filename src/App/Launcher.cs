using Montab.Config;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.App;

/// <summary>
/// The footer's launch buttons: a new default-browser window and a new File Explorer window.
/// Neither program lets us say which screen a new window goes to, so the host waits for the
/// window to appear and then moves it (<see cref="MoveToMonitor"/>).
/// </summary>
internal static unsafe class Launcher
{
    const uint AsfwAny = unchecked((uint)-1); // ASFW_ANY

    /// <summary>
    /// Starts a new window of the default browser. Returns the program name to wait for
    /// (exe without ".exe"), or null if there's no default browser or it didn't start.
    /// </summary>
    public static string? StartBrowserWindow()
    {
        string? exe = DefaultBrowser();
        if (exe is null)
            return null;
        string name = GroupSettings.NormalizeApp(exe);
        return Start(exe, NewWindowArgs(name)) ? name : null;
    }

    /// <summary>Starts a new File Explorer window (opens on Home / This PC, as configured).</summary>
    public static bool StartExplorerWindow() => Start("explorer.exe", null);

    /// <summary>
    /// Asking a running browser for a new window takes a command-line switch, and the two
    /// browser families spell it differently. Unknown browsers are just started: most open
    /// a window anyway.
    /// </summary>
    static string? NewWindowArgs(string exeName) => exeName.ToLowerInvariant() switch
    {
        "firefox" or "librewolf" or "waterfox" or "floorp" or "zen" or "mullvadbrowser" or "thunderbird"
            => "-new-window",
        "chrome" or "msedge" or "brave" or "vivaldi" or "opera" or "launcher" or "chromium" or "yandex"
            or "thorium" or "arc" => "--new-window",
        _ => null,
    };

    /// <summary>Full path of the program that opens https links.</summary>
    static string? DefaultBrowser()
    {
        Span<char> buffer = stackalloc char[1024];
        foreach (string scheme in (ReadOnlySpan<string>)["https", "http"])
        {
            uint length = (uint)buffer.Length;
            var hr = PInvoke.AssocQueryString(ASSOCF.ASSOCF_IS_PROTOCOL, ASSOCSTR.ASSOCSTR_EXECUTABLE,
                scheme, "open", buffer, ref length);
            if (hr.Succeeded && length > 1)
                return new string(buffer[..((int)length - 1)]);
        }
        return null;
    }

    static bool Start(string file, string? args)
    {
        // The panel never takes focus, so the new window would open behind the current one
        // (Explorer's window is even made by another, already running process): let it come forward
        PInvoke.AllowSetForegroundWindow(AsfwAny);
        nint result = (nint)PInvoke.ShellExecute(default, "open", file, args, null,
            SHOW_WINDOW_CMD.SW_SHOWNORMAL).Value;
        return result > 32;
    }

    /// <summary>
    /// Put a window on the given monitor: centred in its work area at its own size (shrunk to
    /// fit), or maximized there if it was maximized. Nothing happens if it is already there.
    /// </summary>
    public static void MoveToMonitor(HWND hwnd, HMONITOR target)
    {
        if (PInvoke.MonitorFromWindow(hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST) == target)
            return;
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (!PInvoke.GetMonitorInfo(target, ref mi))
            return;
        var work = mi.rcWork;

        var placement = new WINDOWPLACEMENT { length = (uint)sizeof(WINDOWPLACEMENT) };
        if (!PInvoke.GetWindowPlacement(hwnd, ref placement))
            return;

        if (PInvoke.IsZoomed(hwnd))
        {
            // The restored rect lives in workspace coordinates (relative to the primary
            // monitor's work area); maximizing goes to the monitor that rect is on
            var primary = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
            var primaryMonitor = PInvoke.MonitorFromPoint(default, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTOPRIMARY);
            if (!PInvoke.GetMonitorInfo(primaryMonitor, ref primary))
                return;
            var normal = placement.rcNormalPosition;
            var centred = Centre(normal.right - normal.left, normal.bottom - normal.top, work);
            placement.rcNormalPosition = new RECT
            {
                left = centred.left - primary.rcWork.left,
                top = centred.top - primary.rcWork.top,
                right = centred.right - primary.rcWork.left,
                bottom = centred.bottom - primary.rcWork.top,
            };
            placement.showCmd = SHOW_WINDOW_CMD.SW_SHOWMAXIMIZED;
            placement.flags = 0;
            PInvoke.SetWindowPlacement(hwnd, in placement);
            return;
        }

        if (!PInvoke.GetWindowRect(hwnd, out RECT r))
            return;
        var rect = Centre(r.right - r.left, r.bottom - r.top, work);
        PInvoke.SetWindowPos(hwnd, default, rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top,
            SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    static RECT Centre(int width, int height, RECT area)
    {
        width = Math.Min(width, area.right - area.left);
        height = Math.Min(height, area.bottom - area.top);
        int left = area.left + (area.right - area.left - width) / 2;
        int top = area.top + (area.bottom - area.top - height) / 2;
        return new RECT { left = left, top = top, right = left + width, bottom = top + height };
    }
}

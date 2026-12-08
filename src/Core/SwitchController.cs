using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.Core;

/// <summary>
/// Switching the foreground window with an MRU activation history: a click on the
/// already active window (and focus after hiding) goes to the most recently used
/// open window; windows hidden as strips are excluded by a filter.
/// </summary>
internal sealed class SwitchController
{
    const byte VkMenu = 0x12; // VK_MENU (Alt)
    const int MaxHistory = 32;

    readonly List<HWND> _history = []; // head: the most recent foreground window

    /// <summary>Filter for automatic switch targets (the panel excludes strips: minimized/hidden).</summary>
    public Func<HWND, bool>? IsEligibleTarget { get; set; }

    public void OnForegroundChanged(HWND hwnd)
    {
        if (hwnd == default)
            return;
        _history.Remove(hwnd);
        _history.Insert(0, hwnd);
        if (_history.Count > MaxHistory)
            _history.RemoveAt(_history.Count - 1);
    }

    public void Activate(HWND target) => ActivateCore(target);

    /// <summary>
    /// Activates the most recent open window in the history, skipping the given one,
    /// closed windows and anything the filter rejects (hidden strips).
    /// </summary>
    public void ActivateMostRecentExcept(HWND except)
    {
        foreach (var hwnd in _history)
        {
            if (hwnd == except || !PInvoke.IsWindow(hwnd))
                continue;
            if (IsEligibleTarget is { } eligible && !eligible(hwnd))
                continue;
            ActivateCore(hwnd);
            return;
        }
    }

    void ActivateCore(HWND goal)
    {
        if (PInvoke.IsIconic(goal))
            PInvoke.ShowWindow(goal, SHOW_WINDOW_CMD.SW_RESTORE);

        if (!PInvoke.SetForegroundWindow(goal))
        {
            // The panel doesn't activate (WS_EX_NOACTIVATE), so the system may
            // hold the foreground lock. A simulated Alt press lifts it.
            PInvoke.keybd_event(VkMenu, 0, 0, 0);
            PInvoke.keybd_event(VkMenu, 0, KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP, 0);
            PInvoke.SetForegroundWindow(goal);
        }
    }

    /// <summary>
    /// Is the foreground a shell flyout (Start, search, notification centre, tray
    /// overflow)? While one is open it keeps the foreground from a panel that
    /// never activates: the window we try to focus only flashes.
    /// </summary>
    public static unsafe bool ShellFlyoutHasForeground()
    {
        HWND foreground = PInvoke.GetForegroundWindow();
        if (foreground == default)
            return false;
        Span<char> buffer = stackalloc char[64];
        fixed (char* p = buffer)
        {
            int length = PInvoke.GetClassName(foreground, p, buffer.Length);
            if (length <= 0)
                return false;
            var name = buffer[..length];
            return name.SequenceEqual("Windows.UI.Core.CoreWindow")
                || name.SequenceEqual("TopLevelWindowForOverflowXamlIsland")
                || name.SequenceEqual("XamlExplorerHostIslandWindow");
        }
    }
}

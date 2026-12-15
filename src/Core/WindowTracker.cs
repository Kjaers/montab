using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.Core;

/// <summary>
/// Keeps the list of top-level windows without polling: an initial EnumWindows
/// with the alt-tab filter, then only WinEvent hooks (out-of-context: the
/// callbacks arrive on our thread through the message loop).
/// </summary>
internal sealed unsafe class WindowTracker : IDisposable
{
    static WindowTracker? s_instance;
    static readonly List<HWND> s_enumScratch = [];

    readonly List<WindowItem> _items = [];
    readonly Dictionary<HWND, WindowItem> _byHwnd = [];
    readonly List<HWINEVENTHOOK> _hooks = [];

    public IReadOnlyList<WindowItem> Items => _items;
    public HWND ForegroundWindow { get; private set; }

    /// <summary>Whether newly seen windows start expanded (live preview) or as rows.</summary>
    public bool ExpandByDefault { get; set; }

    /// <summary>Expand or collapse every tracked window at once.</summary>
    public void SetAllExpanded(bool expanded)
    {
        foreach (var item in _items)
            item.Expanded = expanded;
        Changed?.Invoke();
    }

    /// <summary>Something in the list or its state changed: relayout and repaint needed.</summary>
    public event Action? Changed;

    /// <summary>The foreground window changed (for the switch history).</summary>
    public event Action<HWND>? ForegroundChanged;

    /// <summary>A window joined the list after start (startup windows are in <see cref="Items"/>).</summary>
    public event Action<WindowItem>? Added;

    /// <summary>A top-level window was destroyed (listed or not: most are hidden before they go).</summary>
    public event Action<HWND>? Destroyed;

    /// <summary>Any top-level window was shown (listed or not), e.g. the taskbar coming back.</summary>
    public event Action<HWND>? Shown;

    /// <summary>A listed window's title changed.</summary>
    public event Action<WindowItem>? TitleChanged;

    public void Start()
    {
        s_instance = this;

        Hook(PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND);
        Hook(PInvoke.EVENT_SYSTEM_MINIMIZESTART, PInvoke.EVENT_SYSTEM_MINIMIZEEND);
        // 0x8001..0x8003: DESTROY, SHOW, HIDE as one range
        Hook(PInvoke.EVENT_OBJECT_DESTROY, PInvoke.EVENT_OBJECT_HIDE);
        Hook(PInvoke.EVENT_OBJECT_NAMECHANGE, PInvoke.EVENT_OBJECT_NAMECHANGE);
        // 0x8017..0x8018: CLOAKED, UNCLOAKED (UWP, virtual desktops)
        Hook(PInvoke.EVENT_OBJECT_CLOAKED, PInvoke.EVENT_OBJECT_UNCLOAKED);
        // Resizing the source changes the tile's aspect
        Hook(PInvoke.EVENT_OBJECT_LOCATIONCHANGE, PInvoke.EVENT_OBJECT_LOCATIONCHANGE);

        s_enumScratch.Clear();
        PInvoke.EnumWindows(&EnumWindowsProc, default);
        // EnumWindows goes from the top of the z-order ("newest first"); the list has two sections:
        // live previews on top, minimized strips below.
        var strips = new List<WindowItem>();
        foreach (var hwnd in s_enumScratch)
        {
            if (!IsAppWindow(hwnd))
                continue;
            var item = CreateItem(hwnd);
            if (item.IsMinimized)
                strips.Add(item);
            else
                _items.Add(item);
        }
        _items.AddRange(strips);
        foreach (var item in _items)
            _byHwnd[item.Hwnd] = item;

        ForegroundWindow = PInvoke.GetForegroundWindow();
        Changed?.Invoke();
    }

    void Hook(uint eventMin, uint eventMax)
    {
        var hook = PInvoke.SetWinEventHook(
            eventMin, eventMax, default, &WinEventProc, 0, 0,
            PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS);
        if (hook != default)
            _hooks.Add(hook);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static BOOL EnumWindowsProc(HWND hwnd, LPARAM lParam)
    {
        s_enumScratch.Add(hwnd);
        return true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static void WinEventProc(
        HWINEVENTHOOK hook, uint ev, HWND hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            s_instance?.OnWinEvent(ev, hwnd, idObject, idChild);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WinEventProc exception: {ex}");
        }
    }

    void OnWinEvent(uint ev, HWND hwnd, int idObject, int idChild)
    {
        // Only the windows themselves (OBJID_WINDOW == 0), not child accessibility objects.
        if (idObject != 0 || idChild != 0 || hwnd == default)
            return;

        switch (ev)
        {
            case PInvoke.EVENT_SYSTEM_FOREGROUND:
                // DeleteTab is usually called after the window is shown, and there's no event for it:
                // check again when the window comes to the foreground.
                if (_byHwnd.ContainsKey(hwnd) && IsTaskbarDeleted(hwnd))
                    Remove(hwnd);
                if (ForegroundWindow != hwnd)
                {
                    ForegroundWindow = hwnd;
                    ForegroundChanged?.Invoke(hwnd);
                    Changed?.Invoke();
                }
                break;

            case PInvoke.EVENT_OBJECT_SHOW:
            case PInvoke.EVENT_OBJECT_UNCLOAKED:
                if (ev == PInvoke.EVENT_OBJECT_SHOW)
                    Shown?.Invoke(hwnd);
                TryAdd(hwnd);
                break;

            case PInvoke.EVENT_OBJECT_NAMECHANGE:
                if (_byHwnd.TryGetValue(hwnd, out var tracked))
                {
                    string title = GetWindowText(hwnd);
                    if (title.Length > 0 && title != tracked.Title)
                    {
                        tracked.Title = title;
                        RefreshIcon(tracked);
                        TitleChanged?.Invoke(tracked);
                        Changed?.Invoke();
                    }
                }
                else
                {
                    // Many apps set the title only after showing the window:
                    // only now does it pass the filter.
                    TryAdd(hwnd);
                }
                break;

            case PInvoke.EVENT_OBJECT_HIDE:
            case PInvoke.EVENT_OBJECT_CLOAKED:
                Remove(hwnd);
                break;

            case PInvoke.EVENT_OBJECT_DESTROY:
                Remove(hwnd);
                // Most windows are hidden first and destroyed later, when they're no longer listed
                Destroyed?.Invoke(hwnd);
                break;

            case PInvoke.EVENT_SYSTEM_MINIMIZESTART:
                SetMinimized(hwnd, true);
                break;

            case PInvoke.EVENT_SYSTEM_MINIMIZEEND:
                SetMinimized(hwnd, false);
                break;

            case PInvoke.EVENT_OBJECT_LOCATIONCHANGE:
                if (_byHwnd.TryGetValue(hwnd, out var moved) && !moved.IsMinimized)
                {
                    // Dragging a window to another display moves its tile to the other panel
                    bool dirty = UpdateAspect(moved);
                    dirty |= UpdateMonitor(moved);
                    if (dirty)
                        Changed?.Invoke();
                }
                break;
        }
    }

    /// <summary>Moving an item by hand (drag-reorder).</summary>
    public void Move(WindowItem item, int newIndex)
    {
        int oldIndex = _items.IndexOf(item);
        if (oldIndex < 0)
            return;
        newIndex = Math.Clamp(newIndex, 0, _items.Count - 1);
        if (newIndex == oldIndex)
            return;

        _items.RemoveAt(oldIndex);
        _items.Insert(newIndex, item);
        Changed?.Invoke();
    }

    public int IndexOf(WindowItem item) => _items.IndexOf(item);

    void TryAdd(HWND hwnd)
    {
        if (_byHwnd.ContainsKey(hwnd) || !IsAppWindow(hwnd))
            return;

        var item = CreateItem(hwnd);
        // New live windows go on top; new minimized ones first among the strips
        _items.Insert(item.IsMinimized ? StripBoundary() : 0, item);
        _byHwnd[hwnd] = item;
        Added?.Invoke(item);
        Changed?.Invoke();
    }

    /// <summary>Index of the first strip: the boundary between the live and minimized sections.</summary>
    int StripBoundary()
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].IsMinimized)
                return i;
        }
        return _items.Count;
    }

    public bool TryGet(HWND hwnd, out WindowItem item) => _byHwnd.TryGetValue(hwnd, out item!);

    void Remove(HWND hwnd)
    {
        if (!_byHwnd.Remove(hwnd, out var item))
            return;

        _items.Remove(item);
        DestroyOwnedIcon(item);
        Changed?.Invoke();
    }

    void SetMinimized(HWND hwnd, bool minimized)
    {
        if (_byHwnd.TryGetValue(hwnd, out var item) && item.IsMinimized != minimized)
        {
            item.IsMinimized = minimized;
            item.MinimizedExpanded = false; // a peek at a minimized window lasts until it changes state
            if (!minimized)
            {
                UpdateAspect(item); // by MINIMIZEEND the window is already in its final geometry
                UpdateMonitor(item);
            }
            // The row keeps its place: an order arranged by dragging survives minimize/restore
            Changed?.Invoke();
        }
    }

    /// <summary>Recompute every window's display: after a display configuration change.</summary>
    public void RefreshMonitors()
    {
        bool dirty = false;
        foreach (var item in _items)
            dirty |= UpdateMonitor(item);
        if (dirty)
            Changed?.Invoke();
    }

    WindowItem CreateItem(HWND hwnd)
    {
        var source = IconLoader.CurrentIcon(hwnd);
        var item = new WindowItem
        {
            Hwnd = hwnd,
            Title = GetWindowText(hwnd),
            ExeName = Montab.Config.GroupSettings.NormalizeApp(IconLoader.GetProcessImagePath(hwnd)),
            Icon = IconLoader.OwnedIcon(hwnd, source),
            IconSource = source,
            IsMinimized = PInvoke.IsIconic(hwnd),
            Expanded = ExpandByDefault,
        };
        UpdateAspect(item);
        UpdateMonitor(item);
        return item;
    }

    /// <summary>true: the window moved to another display.</summary>
    static bool UpdateMonitor(WindowItem item)
    {
        var monitor = MonitorOf(item.Hwnd);
        if (monitor == item.Monitor)
            return false;
        item.Monitor = monitor;
        return true;
    }

    static HMONITOR MonitorOf(HWND hwnd)
    {
        // A minimized window physically moves to (-32000,-32000): its display is
        // the one it will be restored on (rcNormalPosition).
        if (PInvoke.IsIconic(hwnd))
        {
            var placement = new WINDOWPLACEMENT { length = (uint)sizeof(WINDOWPLACEMENT) };
            if (PInvoke.GetWindowPlacement(hwnd, ref placement))
                return PInvoke.MonitorFromRect(in placement.rcNormalPosition, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        }

        return PInvoke.MonitorFromWindow(hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
    }

    /// <summary>true: the source's aspect changed noticeably.</summary>
    static bool UpdateAspect(WindowItem item)
    {
        // A minimized window's client area is the ~160×28 "iconic" strip
        if (PInvoke.IsIconic(item.Hwnd))
            return false;
        if (!PInvoke.GetClientRect(item.Hwnd, out RECT rc))
            return false;
        int w = rc.right - rc.left, h = rc.bottom - rc.top;
        if (w <= 0 || h <= 0)
            return false;

        double aspect = (double)w / h;
        // The transitional geometry of a restore gives wild proportions: ignore it
        if (aspect is < 0.2 or > 4.5)
            return false;
        if (Math.Abs(aspect - item.Aspect) < 0.01)
            return false;

        item.Aspect = aspect;
        return true;
    }

    /// <summary>The classic alt-tab filter, plus weeding out cloaked windows and popup notifications.</summary>
    static bool IsAppWindow(HWND hwnd)
    {
        if (!PInvoke.IsWindowVisible(hwnd))
            return false;
        if (PInvoke.GetWindowTextLength(hwnd) == 0)
            return false;

        var exStyle = (WINDOW_EX_STYLE)unchecked((uint)PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE));
        if ((exStyle & WINDOW_EX_STYLE.WS_EX_TOOLWINDOW) != 0 && (exStyle & WINDOW_EX_STYLE.WS_EX_APPWINDOW) == 0)
            return false;

        if (IsNotification(hwnd, exStyle))
            return false;
        if (IsTaskbarDeleted(hwnd) || IsShellCoreWindow(hwnd))
            return false;

        // The alt-tab rule (Raymond Chen): an owned chain is shown as its root owner.
        if ((exStyle & WINDOW_EX_STYLE.WS_EX_APPWINDOW) == 0)
        {
            HWND walk = default;
            HWND probe = PInvoke.GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_ROOTOWNER);
            while (probe != walk)
            {
                walk = probe;
                probe = PInvoke.GetLastActivePopup(walk);
                if (PInvoke.IsWindowVisible(probe))
                    break;
            }
            if (walk != hwnd)
                return false;
        }

        // Cloaked: suspended UWP apps, windows on other virtual desktops.
        int cloaked = 0;
        PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(int));
        return cloaked == 0;
    }

    /// <summary>
    /// The window was removed from the taskbar with ITaskbarList::DeleteTab: the shell marks it
    /// with an undocumented window prop and hides it from Alt+Tab by the same prop. The styles
    /// don't show it (example: a popup WPF window of KOMPAS-3D).
    /// </summary>
    static bool IsTaskbarDeleted(HWND hwnd) => PInvoke.GetProp(hwnd, "ITaskList_Deleted") != default;

    /// <summary>
    /// A "bare" CoreWindow is shell infrastructure (Start, search, the input panel):
    /// it got into the list on UNCLOAKED when opened. UWP apps are represented by
    /// the ApplicationFrameWindow host, so the class is excluded entirely.
    /// </summary>
    static bool IsShellCoreWindow(HWND hwnd)
    {
        Span<char> buffer = stackalloc char[64];
        fixed (char* p = buffer)
        {
            int length = PInvoke.GetClassName(hwnd, p, buffer.Length);
            return length > 0 && buffer[..length].SequenceEqual("Windows.UI.Core.CoreWindow");
        }
    }

    /// <summary>
    /// A popup notification (toast, messenger banner, OSD), not a working window.
    /// The signs are deliberately conservative, since losing a real window is worse than an extra tab:
    /// either the window never activates, or it has no frame, no buttons and
    /// no caption with a system menu, AND it is noticeably smaller than the display (otherwise it's
    /// a borderless fullscreen window, which is exactly what games and players make).
    /// </summary>
    static bool IsNotification(HWND hwnd, WINDOW_EX_STYLE exStyle)
    {
        if ((exStyle & WINDOW_EX_STYLE.WS_EX_NOACTIVATE) != 0)
            return true;

        var style = (WINDOW_STYLE)unchecked((uint)PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE));
        const WINDOW_STYLE frameBits =
            WINDOW_STYLE.WS_THICKFRAME | WINDOW_STYLE.WS_MINIMIZEBOX | WINDOW_STYLE.WS_MAXIMIZEBOX |
            WINDOW_STYLE.WS_SYSMENU;
        if ((style & frameBits) != 0 || (style & WINDOW_STYLE.WS_CAPTION) == WINDOW_STYLE.WS_CAPTION)
            return false;

        return IsSmallerThanHalfMonitor(hwnd);
    }

    static bool IsSmallerThanHalfMonitor(HWND hwnd)
    {
        if (!PInvoke.GetWindowRect(hwnd, out RECT rc))
            return false;

        var monitor = PInvoke.MonitorFromWindow(hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (!PInvoke.GetMonitorInfo(monitor, ref mi))
            return false;

        return (rc.right - rc.left) * 2 < mi.rcMonitor.right - mi.rcMonitor.left
            && (rc.bottom - rc.top) * 2 < mi.rcMonitor.bottom - mi.rcMonitor.top;
    }

    static string GetWindowText(HWND hwnd)
    {
        Span<char> buffer = stackalloc char[512];
        fixed (char* p = buffer)
        {
            int length = PInvoke.GetWindowText(hwnd, p, buffer.Length);
            return length > 0 ? new string(buffer[..length]) : "";
        }
    }

    static void DestroyOwnedIcon(WindowItem item)
    {
        if (item.Icon != default)
        {
            PInvoke.DestroyIcon(item.Icon);
            item.Icon = default;
        }
    }

    /// <summary>
    /// Take a new copy if the window shows another icon now (Explorer per folder, KeePass when
    /// locked, …). Checked when the title changes, which these changes come with. true: changed.
    /// </summary>
    static bool RefreshIcon(WindowItem item)
    {
        var source = IconLoader.CurrentIcon(item.Hwnd);
        if (source == default || source == item.IconSource)
            return false;
        var copy = IconLoader.OwnedIcon(item.Hwnd, source);
        if (copy == default)
            return false;
        DestroyOwnedIcon(item);
        item.Icon = copy;
        item.IconSource = source;
        return true;
    }

    public void Dispose()
    {
        foreach (var hook in _hooks)
            PInvoke.UnhookWinEvent(hook);
        _hooks.Clear();

        foreach (var item in _items)
            DestroyOwnedIcon(item);

        if (s_instance == this)
            s_instance = null;
    }
}

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Montab.Config;
using Montab.Core;
using Montab.Thumbs;
using Montab.UI;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.App;

/// <summary>
/// The panel window of one display: a borderless WS_POPUP docked through AppBar,
/// not activated by clicks (WS_EX_NOACTIVATE), hidden from alt-tab.
/// Its list holds only the windows on its own display.
/// </summary>
internal sealed unsafe class PanelWindow
{
    const string ClassName = "montab.panel";
    const int GripLogicalPx = 6;

    const uint CmdDockLeft = 1;
    const uint CmdDockRight = 2;
    const uint CmdExit = 3;
    const uint CmdAutostart = 4;
    const uint CmdHide = 5;
    const uint CmdSettings = 6;

    const nuint HoverZoomTimerId = 2;
    /// <summary>Repaints the clock in the taskbar strip at each minute change.</summary>
    const nuint ClockTimerId = 3;
    const double HoverZoomFactor = 5.0;
    const nint MK_SHIFT = 0x0004;
    const nint MK_CONTROL = 0x0008;

    /// <summary>RightPressed: right button down on a window — a drag reorders it, a click toggles its preview.</summary>
    enum PressState { None, Pressed, RightPressed, Dragging, PanelDrag }

    static bool s_classRegistered;
    static readonly HWND TopmostAnchor = new(-1); // HWND_TOPMOST
    static readonly HWND BottomAnchor = new(1);   // HWND_BOTTOM

    // System cursors are shared: loaded once, never freed
    static readonly HCURSOR ArrowCursor = PInvoke.LoadCursor(default, PInvoke.IDC_ARROW);
    static readonly HCURSOR SizeWECursor = PInvoke.LoadCursor(default, PInvoke.IDC_SIZEWE);
    static readonly HCURSOR SizeNSCursor = PInvoke.LoadCursor(default, PInvoke.IDC_SIZENS);
    static readonly HCURSOR SizeAllCursor = PInvoke.LoadCursor(default, PInvoke.IDC_SIZEALL);

    readonly PanelHost _host;
    readonly MonitorSettings _mon;
    readonly WindowTracker _tracker;
    readonly SwitchController _switch;
    readonly LayoutEngine _layout = new();
    readonly Renderer _renderer = new();
    /// <summary>Windows on this display; the list is reused between frames.</summary>
    readonly List<WindowItem> _mine = [];
    IReadOnlyList<LayoutItem> _layoutItems = [];
    int _scrollOffset;

    DisplayInfo _display;
    HWND _hwnd;
    AppBar? _appBar;
    ThumbnailManager? _thumbs;
    ScrollBarWindow? _scrollbar;
    bool _pointerNearby;
    bool _updatingPosition;
    bool _resizing;

    // Content sizes use the effective DPI = monitor DPI × UI scale from settings;
    // the resize grip and click tolerances stay at monitor DPI.
    uint _systemDpi = 96;
    uint _dpi = 96;
    int _gripPx, _headerPx, _footerPx, _dragThresholdPx, _repeatRadiusPx, _wheelStepPx;
    FooterButton _footerHover;
    /// <summary>Height of the bottom auto-hide taskbar's slot: painted background, no content.</summary>
    int _bottomInsetPx;
    /// <summary>Item under the pointer — its title stays readable under screen share protection.</summary>
    WindowItem? _hoverItem;

    readonly GroupBuilder _grouper = new();
    /// <summary>Groups as shown in the last frame (order matters for "move up/down").</summary>
    IReadOnlyList<PanelGroup> _groups = [];
    GroupSettings? _hoverHeader;
    /// <summary>Group of the pressed item: drag-reorder stays inside it.</summary>
    GroupSettings? _pressGroup;
    /// <summary>The current reorder drag was started with the right button (ends on its release).</summary>
    bool _dragWithRight;

    const uint CmdGroupUp = 10;
    const uint CmdGroupDown = 11;
    const uint CmdGroupToggle = 12;
    const uint CmdGroupEdit = 13;
    const uint CmdRename = 20;
    const uint CmdRemoveName = 21;
    const uint CmdOpenDirectory = 22;
    const uint CmdNewInstance = 23;
    const uint CmdClose = 24;

    int _closeClickTick;
    int _closeClickX, _closeClickY;

    PressState _press;
    WindowItem? _pressItem;
    WindowItem? _hoverClose;
    int _pressX, _pressY;

    // Hover magnifier: resting over a preview without clicking turns on a temporary zoom+pan
    WindowItem? _hoverZoomItem;
    WindowItem? _hoverCandidate;
    double _savedZoom = 1, _savedCenterX = 0.5, _savedCenterY = 0.5;

    public PanelWindow(PanelHost host, MonitorSettings settings)
    {
        _host = host;
        _mon = settings;
        _tracker = host.Tracker;
        _switch = host.Switch;
    }

    public HWND Handle => _hwnd;

    public string Device => _display.Device;

    public HMONITOR Monitor => _display.Handle;

    public DisplayInfo Display => _display;

    public MonitorSettings MonitorSettings => _mon;

    /// <summary>The monitor's DPI (without the UI scale) — the settings flyout sizes itself by it.</summary>
    public uint SystemDpi => _systemDpi;

    public bool TryGetScreenRect(out RECT rect) => PInvoke.GetWindowRect(_hwnd, out rect);

    /// <summary>Empty strip at the panel's bottom kept for an auto-hide taskbar (pixels).</summary>
    public int BottomInset => _bottomInsetPx;

    HINSTANCE _hInstance;

    public void Create(HINSTANCE hInstance, DisplayInfo display)
    {
        _hInstance = hInstance;
        _display = display;
        EnsureClass(hInstance);

        _hwnd = PInvoke.CreateWindowEx(
            WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_NOACTIVATE | WINDOW_EX_STYLE.WS_EX_TOPMOST,
            ClassName,
            "montab",
            WINDOW_STYLE.WS_POPUP,
            0, 0, 200, 200,
            default, default, hInstance, WindowRef.Pin(this));

        if (_hwnd == default)
            throw new InvalidOperationException("CreateWindowExW failed");

        SetDpi(PInvoke.GetDpiForWindow(_hwnd));
        _scrollbar = new ScrollBarWindow(this, _hwnd, hInstance);
        _appBar = new AppBar(_hwnd, PInvoke.RegisterWindowMessage("montab.appbar"));
        _appBar.Register();
        UpdatePosition();
        PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);

        _thumbs = new ThumbnailManager(_hwnd);
    }

    static void EnsureClass(HINSTANCE hInstance)
    {
        if (s_classRegistered)
            return;

        fixed (char* className = ClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                style = WNDCLASS_STYLES.CS_HREDRAW | WNDCLASS_STYLES.CS_VREDRAW,
                lpfnWndProc = &StaticWndProc,
                hInstance = hInstance,
                hCursor = ArrowCursor,
                // No hbrBackground: WM_ERASEBKGND is suppressed, Renderer paints all of the background
                lpszClassName = className,
            };
            if (PInvoke.RegisterClassEx(&wc) == 0)
                throw new InvalidOperationException("RegisterClassEx failed");
        }

        s_classRegistered = true;
    }

    /// <summary>The panel goes away (display disconnected, or turned off in the tray).</summary>
    public void Destroy()
    {
        if (_hwnd != default)
            PInvoke.DestroyWindow(_hwnd);
    }

    /// <summary>The display moved or changed resolution: renegotiate the strip.</summary>
    public void SetDisplay(DisplayInfo display)
    {
        _display = display;
        UpdatePosition();
    }

    /// <summary>
    /// The display's work area creeps under the panel: the shell lost our strip
    /// (resume from hibernation, work area reset). During a resize the overlap is expected.
    /// </summary>
    public bool IsWorkAreaBroken()
    {
        if (_hwnd == default || _resizing || !PInvoke.GetWindowRect(_hwnd, out RECT wnd))
            return false;
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (!PInvoke.GetMonitorInfo(_display.Handle, ref mi))
            return false;
        return Math.Min(wnd.right, mi.rcWork.right) > Math.Max(wnd.left, mi.rcWork.left);
    }

    /// <summary>Register the appbar from scratch: the shell forgot about it.</summary>
    public void ReregisterAppBar()
    {
        if (_appBar is null)
            return;
        _appBar.Unregister();
        _appBar.Register();
        UpdatePosition();
    }

    /// <summary>The panel's settings were changed elsewhere (tray menu): place it again.</summary>
    public void Relayout() => UpdatePosition();

    public void Invalidate()
    {
        if (_hwnd != default)
            PInvoke.InvalidateRect(_hwnd, null, false);
    }

    /// <summary>
    /// The panel never activates (WS_EX_NOACTIVATE) — except while a shell flyout
    /// (Start, search…) is open: that keeps the foreground from a no-activate window,
    /// and the window we focus only flashes. Clicking an activatable window closes the
    /// flyout properly, so the style is dropped for that time. WM_MOUSEACTIVATE still
    /// answers MA_NOACTIVATE: the panel itself never takes focus.
    /// </summary>
    public void UpdateActivatable()
    {
        if (_hwnd == default)
            return;
        bool flyout = SwitchController.ShellFlyoutHasForeground();
        if (_activatable && !flyout)
            _flyoutClosedTick = Environment.TickCount64;
        _activatable = flyout;
        SetNoActivate(!flyout);
    }

    bool _activatable;     // WS_EX_NOACTIVATE dropped: a shell flyout has the foreground
    long _flyoutClosedTick;
    bool _pressOverFlyout; // this click closed a flyout (see OnClick)

    void SetNoActivate(bool on)
    {
        var style = (WINDOW_EX_STYLE)unchecked((uint)PInvoke.GetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE));
        var wanted = on ? style | WINDOW_EX_STYLE.WS_EX_NOACTIVATE : style & ~WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
        if (wanted != style)
            PInvoke.SetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)(uint)wanted);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static LRESULT StaticWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        // An exception escaping into a native frame kills the process under AOT with no diagnostics.
        try
        {
            if (msg == PInvoke.WM_NCCREATE)
                WindowRef.Bind(hwnd, lParam);

            var self = WindowRef.Get(hwnd) as PanelWindow;
            var result = self?.HandleMessage(hwnd, msg, wParam, lParam)
                ?? PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);

            if (msg == PInvoke.WM_NCDESTROY)
                WindowRef.Release(hwnd);
            return result;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WndProc exception: {ex}");
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }
    }

    LRESULT HandleMessage(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (_appBar is not null && msg == _appBar.CallbackMessage)
        {
            switch ((uint)wParam.Value)
            {
                case PInvoke.ABN_POSCHANGED:
                    UpdatePosition();
                    break;
                case PInvoke.ABN_FULLSCREENAPP:
                    // A fullscreen app: go to the bottom of the z-order, then come back.
                    SetFullscreenApp(lParam.Value != 0);
                    break;
            }
            return new LRESULT(0);
        }

        switch (msg)
        {
            case PInvoke.WM_NCCREATE:
                _hwnd = hwnd;
                break;

            case PInvoke.WM_PAINT:
                // Everything lives above the auto-hide taskbar's slot; the slot itself is
                // just painted background (the taskbar slides over it)
                var client = ContentRect();
                _groups = _grouper.Build(CollectMine(), _host.Settings);
                _layoutItems = _layout.Compute(_groups, client, _dpi, _scrollOffset);
                int maxScroll = Math.Max(0, _layout.TotalHeight - (client.bottom - client.top));
                if (_scrollOffset > maxScroll)
                {
                    _scrollOffset = maxScroll;
                    _layoutItems = _layout.Compute(_groups, client, _dpi, _scrollOffset);
                }
                var viewport = client with { top = client.top + _headerPx, bottom = client.bottom - _footerPx };
                // A minimized preview learns its real proportions only from DWM — lay out again
                if (_thumbs?.Sync(_layoutItems, viewport, _tracker.ForegroundWindow) == true)
                    PInvoke.InvalidateRect(hwnd, null, false);
                (string? clockTime, string? clockDate) = ClockShown ? Clock.Now() : (null, null);
                _renderer.Paint(hwnd, _layoutItems, _tracker.ForegroundWindow, _dpi, _hoverClose,
                    _press == PressState.Dragging ? _pressItem : null, _footerHover,
                    _host.Settings.ScreenShareProtection, _hoverItem, _layout.Headers, _hoverHeader, _bottomInsetPx,
                    clockTime, clockDate);
                _scrollbar?.Update(_layout.TotalHeight, client.bottom - client.top, _scrollOffset, _pointerNearby);
                return new LRESULT(0);

            case PInvoke.WM_MOUSEWHEEL:
                int delta = (short)((wParam.Value >> 16) & 0xFFFF);
                if (((nint)wParam.Value & MK_CONTROL) != 0)
                    CtrlZoom(delta);
                else
                    Scroll(-delta);
                return new LRESULT(0);

            case PInvoke.WM_ERASEBKGND:
                return new LRESULT(1); // everything is drawn in WM_PAINT, double-buffered

            case PInvoke.WM_SETCURSOR:
                if ((lParam.Value & 0xFFFF) == PInvoke.HTCLIENT)
                {
                    var cur = GetCursorClientPos();
                    if (IsInGrip(cur.X))
                    {
                        PInvoke.SetCursor(SizeWECursor);
                        return new LRESULT(1);
                    }
                    if (cur.Y < _headerPx)
                    {
                        PInvoke.SetCursor(SizeAllCursor);
                        return new LRESULT(1);
                    }
                    // Active hover magnifier, or Ctrl over a zoomed preview: pan mode
                    bool ctrlHeld = (PInvoke.GetKeyState(0x11 /* VK_CONTROL */) & 0x8000) != 0;
                    if (HitTest(cur.X, cur.Y) is { IsStrip: false } hover
                        && Inside(hover.Preview, cur.X, cur.Y)
                        && (hover.Window == _hoverZoomItem || (ctrlHeld && hover.Window.Zoom > 1.001)))
                    {
                        PInvoke.SetCursor(SizeAllCursor);
                        return new LRESULT(1);
                    }
                }
                break;

            case PInvoke.WM_MOUSEACTIVATE:
                return new LRESULT((nint)PInvoke.MA_NOACTIVATE); // see UpdateActivatable

            case PInvoke.WM_LBUTTONDOWN:
                // The press closes the flyout, and Start hands the foreground straight back
                // to the window it covered — possibly before or after we hear about it
                _pressOverFlyout = _activatable || Environment.TickCount64 - _flyoutClosedTick < 500;
                if (IsInGrip(GetXLParam(lParam)))
                {
                    _resizing = true;
                    // A fullscreen app may have pushed the panel down: bring it back up
                    PInvoke.SetWindowPos(hwnd, ZAnchor(), 0, 0, 0, 0,
                        SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                        SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
                    PInvoke.SetCapture(hwnd);
                    return new LRESULT(0);
                }
                OnPress(GetXLParam(lParam), GetYLParam(lParam), ((nint)wParam.Value & MK_CONTROL) != 0);
                return new LRESULT(0);

            case PInvoke.WM_MOUSEMOVE:
                PointerSeen();
                if (_resizing)
                {
                    PInvoke.GetCursorPos(out System.Drawing.Point screen);
                    ResizeToScreenX(screen.X);
                    return new LRESULT(0);
                }
                OnMove(GetXLParam(lParam), GetYLParam(lParam), ((nint)wParam.Value & MK_CONTROL) != 0);
                break;

            case PInvoke.WM_LBUTTONUP:
                if (_resizing)
                {
                    PInvoke.ReleaseCapture(); // WM_CAPTURECHANGED finishes the resize
                }
                else if (_press == PressState.Dragging)
                {
                    EndPress();
                }
                else if (_press == PressState.PanelDrag)
                {
                    EndPress();
                    DropPanel();
                }
                else
                {
                    EndPress();
                    OnClick(GetXLParam(lParam), GetYLParam(lParam),
                        ((nint)wParam.Value & MK_CONTROL) != 0, ((nint)wParam.Value & MK_SHIFT) != 0);
                }
                UpdateActivatable(); // the click may have closed a flyout without a new foreground
                return new LRESULT(0);

            case PInvoke.WM_MBUTTONUP:
                OnMiddleClick(GetXLParam(lParam), GetYLParam(lParam));
                return new LRESULT(0);

            case PInvoke.WM_RBUTTONDOWN:
                OnRightPress(GetXLParam(lParam), GetYLParam(lParam));
                return new LRESULT(0);

            case PInvoke.WM_RBUTTONUP:
                if (_press == PressState.Dragging && _dragWithRight)
                {
                    EndPress(); // right-drag reorder finished — no click action
                    return new LRESULT(0);
                }
                if (_press == PressState.RightPressed)
                    EndPress();
                OnRightClick(GetXLParam(lParam), GetYLParam(lParam), ((nint)wParam.Value & MK_SHIFT) != 0);
                return new LRESULT(0);

            case PInvoke.WM_TIMER:
                if (wParam.Value == HoverZoomTimerId)
                {
                    PInvoke.KillTimer(hwnd, HoverZoomTimerId);
                    TryBeginHoverZoom();
                }
                else if (wParam.Value == ClockTimerId)
                {
                    UpdateClock(); // repaint and re-arm for the next minute change
                }
                break;

            case PInvoke.WM_MOUSELEAVE:
                CancelHoverZoom();
                PointerMaybeGone();
                if (_hoverClose is not null || _footerHover != FooterButton.None || _hoverItem is not null
                    || _hoverHeader is not null)
                {
                    _hoverClose = null;
                    _footerHover = FooterButton.None;
                    _hoverHeader = null;
                    _hoverItem = null; // pointer left: every title blurred again
                    PInvoke.InvalidateRect(hwnd, null, false);
                }
                break;

            case PInvoke.WM_CAPTURECHANGED:
                if (_resizing)
                {
                    // Talk to the shell once, at the end of the drag (or when it's cut short):
                    // the work area and maximized windows settle at the final width.
                    _resizing = false;
                    UpdatePosition();
                    _host.Save();
                }
                _press = PressState.None;
                _pressItem = null;
                break;

            case PInvoke.WM_DPICHANGED:
                SetDpi((uint)(wParam.Value & 0xFFFF));
                UpdatePosition();
                return new LRESULT(0);

            case PInvoke.WM_CLOSE:
                // External request to quit (taskkill, end of session): the whole app goes;
                // a single panel can be hidden from its own menu or from the tray.
                _host.Exit();
                return new LRESULT(0);

            case PInvoke.WM_DESTROY:
                _host.OnPanelDestroyed(this);
                _scrollbar?.Destroy();
                _thumbs?.Dispose();
                _renderer.Dispose();
                _appBar?.Unregister();
                _hwnd = default;
                return new LRESULT(0);
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    #region Positioning

    /// <summary>
    /// A fullscreen app is in front on this monitor (the shell said so, or we are bringing
    /// one up): the panel waits at the bottom of the z-order instead of covering it.
    /// </summary>
    bool _fullscreenApp;

    void SetFullscreenApp(bool on)
    {
        _fullscreenApp = on;
        PInvoke.SetWindowPos(_hwnd, on ? BottomAnchor : ZAnchor(),
            0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    /// <summary>The window covers this panel's whole monitor (fullscreen, not just maximized).</summary>
    bool CoversMonitor(HWND hwnd)
    {
        if (!PInvoke.GetWindowRect(hwnd, out RECT r))
            return false;
        var m = _display.Rect;
        // Chromium shrinks a fullscreen window it isn't showing in front by a pixel (so the
        // taskbar may come over it): allow that slack
        const int slack = 2;
        return r.left <= m.left + slack && r.top <= m.top + slack &&
               r.right >= m.right - slack && r.bottom >= m.bottom - slack;
    }

    /// <summary>
    /// Focus moved. The shell's "fullscreen app gone" notice is the usual way back up; this
    /// also covers a fullscreen app we lowered the panel for that the shell never reported.
    /// </summary>
    public void OnForegroundChanged(HWND foreground)
    {
        if (_fullscreenApp && _hwnd != default && !CoversMonitor(foreground)
            && PInvoke.MonitorFromWindow(foreground, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONULL) == _display.Handle)
            SetFullscreenApp(false);
    }

    /// <summary>Renegotiates the appbar strip and puts the window in the resulting rect.</summary>
    void UpdatePosition()
    {
        if (_updatingPosition || _appBar is null || _hwnd == default)
            return;
        _updatingPosition = true;
        try
        {
            // The shell says "position changed" on every fullscreen switch and every taskbar
            // show/hide; usually nothing changed for us. Re-reserving the same strip and
            // re-placing the window then only makes the window coming to the front flicker.
            PInvoke.GetWindowRect(_hwnd, out RECT current);
            var rc = _appBar.SetPos(_mon.Edge, PanelBand(), PanelWidth(), current);
            bool moved = rc.left != current.left || rc.top != current.top ||
                         rc.right != current.right || rc.bottom != current.bottom;
            // MoveWindow isn't enough: the WS_EX_TOPMOST bit can drift out of step
            // with the actual z-position, so topmost is reasserted on every placement
            // (but never over a fullscreen app)
            PInvoke.SetWindowPos(_hwnd, _fullscreenApp ? BottomAnchor : ZAnchor(),
                rc.left, rc.top, rc.right - rc.left, rc.bottom - rc.top,
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                (moved ? 0 : SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE));
            UpdateBottomInset(rc);
            UpdateClock(); // the strip may have appeared or gone
            SetDpi(PInvoke.GetDpiForWindow(_hwnd));
            _scrollbar?.Layout(rc, _dpi, _mon.Edge == DockEdge.Right, _headerPx, _footerPx + _bottomInsetPx);
        }
        finally
        {
            _updatingPosition = false;
        }
    }

    void ResizeToScreenX(int screenX)
    {
        int monitorWidth = _display.Width;
        if (monitorWidth <= 0)
            return;

        int widthPx = _mon.Edge == DockEdge.Left
            ? screenX - _display.Rect.left
            : _display.Rect.right - screenX;

        double pct = Math.Clamp(widthPx * 100.0 / monitorWidth, Settings.MinWidthPercent, Settings.MaxWidthPercent);
        if (Math.Abs(pct - _mon.WidthPercent) < 0.05)
            return;

        _mon.WidthPercent = pct;
        DragSetSize();
    }

    /// <summary>
    /// Monitor strip the panel may occupy: full monitor width, vertically the work area.
    /// An auto-hide taskbar takes no work area: at the bottom the panel still runs to the
    /// edge, keeps the taskbar's slot empty (<see cref="UpdateBottomInset"/>) and sits just
    /// beneath the taskbar in z-order (<see cref="ZAnchor"/>), so the taskbar slides over
    /// plain panel background. At the top the slot is simply left out.
    /// </summary>
    RECT PanelBand()
    {
        var monitor = _display.Rect;
        var band = monitor;
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (PInvoke.GetMonitorInfo(_display.Handle, ref mi) && mi.rcWork.bottom > mi.rcWork.top)
        {
            band.top = mi.rcWork.top;
            band.bottom = mi.rcWork.bottom;
        }

        band.top = Math.Max(band.top, monitor.top + AutoHideBarThickness(PInvoke.ABE_TOP));
        if (band.bottom <= band.top)
            band = monitor; // never collapse the panel because of odd shell geometry
        return band;
    }

    /// <summary>The auto-hide taskbar on the given top/bottom edge of this monitor; default if none.</summary>
    HWND AutoHideBar(uint edge)
    {
        if (_host.Settings.HideTaskbar)
            return default; // hidden for good: it takes no slot and anchors nothing
        var abd = new Windows.Win32.UI.Shell.APPBARDATA
        {
            cbSize = (uint)sizeof(Windows.Win32.UI.Shell.APPBARDATA),
            uEdge = edge,
            rc = _display.Rect,
        };
        nuint bar = PInvoke.SHAppBarMessage(PInvoke.ABM_GETAUTOHIDEBAREX, ref abd);
        if (bar != 0)
            return new HWND((nint)bar);

        // Some Windows builds stop answering that query although the taskbar does auto-hide:
        // find it by its own window, on this monitor, along the asked edge
        if (!Taskbar.AutoHide)
            return default;
        foreach (var taskbar in Taskbar.Windows())
        {
            if (PInvoke.GetWindowRect(taskbar, out RECT r) &&
                PInvoke.MonitorFromRect(in r, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST) == _display.Handle &&
                EdgeOf(r) == edge)
                return taskbar;
        }
        return default;
    }

    /// <summary>Which edge of this monitor a (possibly slid-out) taskbar belongs to.</summary>
    uint EdgeOf(RECT bar)
    {
        var m = _display.Rect;
        if (bar.right - bar.left >= bar.bottom - bar.top)
            return (bar.top + bar.bottom) / 2 > (m.top + m.bottom) / 2 ? PInvoke.ABE_BOTTOM : PInvoke.ABE_TOP;
        return (bar.left + bar.right) / 2 > (m.left + m.right) / 2 ? PInvoke.ABE_RIGHT : PInvoke.ABE_LEFT;
    }

    /// <summary>Height of an auto-hide taskbar on the given top/bottom edge of this monitor; 0 if none.</summary>
    int AutoHideBarThickness(uint edge)
    {
        var bar = AutoHideBar(edge);
        if (bar == default || !PInvoke.GetWindowRect(bar, out RECT r))
            return 0;
        // The hidden bar keeps its full size (it's just moved mostly off-screen); cap the
        // thickness so a misreported rect can't swallow the panel
        return Math.Clamp(r.bottom - r.top, 0, _display.Height / 4);
    }

    /// <summary>
    /// Where the panel goes in z-order: directly beneath this monitor's bottom auto-hide
    /// taskbar if there is one (still above every normal window), so the taskbar slides
    /// over the panel instead of under it; otherwise simply topmost.
    /// </summary>
    HWND ZAnchor()
    {
        var bar = AutoHideBar(PInvoke.ABE_BOTTOM);
        // While a fullscreen window is on the monitor the shell drops the taskbar out of
        // the topmost band (it can sink to the very bottom); following it there would bury
        // the panel under ordinary windows
        bool barTopmost = bar != default &&
            ((WINDOW_EX_STYLE)unchecked((uint)PInvoke.GetWindowLongPtr(bar, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE))
                & WINDOW_EX_STYLE.WS_EX_TOPMOST) != 0;
        return barTopmost && bar != _hwnd ? bar : TopmostAnchor;
    }

    /// <summary>The clock is on and there is an auto-hide taskbar strip to show it in.</summary>
    bool ClockShown => _host.Settings.ShowClock && _bottomInsetPx > 0;

    /// <summary>
    /// Redraw the clock and keep a timer that fires right after each minute change — only
    /// while it is shown, so a panel without the strip (or with the clock off) wakes nobody.
    /// </summary>
    public void UpdateClock()
    {
        if (_hwnd == default)
            return;
        if (ClockShown)
            PInvoke.SetTimer(_hwnd, ClockTimerId, Clock.MillisecondsToNextMinute(), null);
        else
            PInvoke.KillTimer(_hwnd, ClockTimerId);
        PInvoke.InvalidateRect(_hwnd, null, false);
    }

    /// <summary>Empty strip at the bottom of the panel where a bottom auto-hide taskbar pops up.</summary>
    void UpdateBottomInset(RECT panel) => _bottomInsetPx = BottomSlot(panel);

    /// <summary>
    /// Height of the strip kept at the bottom of the panel: the auto-hide taskbar's slot, or,
    /// with the taskbar hidden, a taskbar-high strip just for the clock (none if the clock is off).
    /// </summary>
    int BottomSlot(RECT panel)
    {
        if (_host.Settings.HideTaskbar)
            return _host.Settings.ShowClock ? LayoutEngine.Scale(HiddenTaskbarClockLogical, SystemDpi) : 0;
        int thickness = AutoHideBarThickness(PInvoke.ABE_BOTTOM);
        return thickness == 0 ? 0 : Math.Max(0, panel.bottom - (_display.Rect.bottom - thickness));
    }

    /// <summary>The clock strip's height with the taskbar hidden: as tall as the taskbar.</summary>
    const int HiddenTaskbarClockLogical = 48;

    /// <summary>
    /// The panel's height no longer matches its strip, or an auto-hide taskbar appeared or
    /// went away (the slot at the bottom changes): it needs to be placed again.
    /// </summary>
    public bool NeedsRefit()
    {
        if (_hwnd == default || _resizing || !PInvoke.GetWindowRect(_hwnd, out RECT wnd))
            return false;
        var band = PanelBand();
        return wnd.top != band.top || wnd.bottom != band.bottom || BottomSlot(wnd) != _bottomInsetPx;
    }

    /// <summary>
    /// Light size change WITHOUT talking to the shell: only while dragging,
    /// so maximized windows don't move and flicker at every step.
    /// </summary>
    void DragSetSize(bool keepZOrder = false)
    {
        var rc = PanelBand();
        int width = PanelWidth();
        if (_mon.Edge == DockEdge.Left)
            rc.right = rc.left + width;
        else
            rc.left = rc.right - width;

        PInvoke.SetWindowPos(_hwnd, ZAnchor(),
            rc.left, rc.top, rc.right - rc.left, rc.bottom - rc.top,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | (keepZOrder ? SET_WINDOW_POS_FLAGS.SWP_NOZORDER : 0));
        // WM_PAINT has low priority and lags behind a stream of WM_MOUSEMOVE:
        // force the repaint right away.
        PInvoke.UpdateWindow(_hwnd);
    }

    /// <summary>Panel width in pixels: a percentage of the display, at least 40px.</summary>
    int PanelWidth()
    {
        double pct = Math.Clamp(_mon.WidthPercent, Settings.MinWidthPercent, Settings.MaxWidthPercent);
        return Math.Max(40, (int)Math.Round(_display.Width * pct / 100.0));
    }

    #endregion

    #region Interaction

    /// <summary>Recompute the cached DPI-dependent sizes (display DPI or UI scale changed).</summary>
    void SetDpi(uint systemDpi)
    {
        _systemDpi = systemDpi;
        _dpi = (uint)Math.Max(1, Math.Round(systemDpi * _host.Settings.UiScale));
        _gripPx = LayoutEngine.Scale(GripLogicalPx, systemDpi);
        _headerPx = LayoutEngine.Scale(LayoutEngine.HeaderLogical, _dpi);
        _footerPx = LayoutEngine.Scale(LayoutEngine.FooterLogical, _dpi);
        _dragThresholdPx = LayoutEngine.Scale(8, systemDpi);
        _repeatRadiusPx = LayoutEngine.Scale(16, systemDpi);
        _wheelStepPx = LayoutEngine.Scale(60, _dpi); // px per wheel notch
    }

    /// <summary>UI scale changed in settings: resize everything in the panel live.</summary>
    public void ApplyUiScale()
    {
        if (_hwnd == default)
            return;
        CancelHoverZoom();
        SetDpi(_systemDpi);
        if (PInvoke.GetWindowRect(_hwnd, out RECT rc))
            _scrollbar?.Layout(rc, _dpi, _mon.Edge == DockEdge.Right, _headerPx, _footerPx + _bottomInsetPx);
        Invalidate();
    }

    /// <summary>Width slider in settings is moving: resize live without shell negotiation.</summary>
    public void PreviewWidth(double percent)
    {
        _resizing = true; // work area is renegotiated once, in CommitWidth
        _mon.WidthPercent = Math.Clamp(percent, Settings.MinWidthPercent, Settings.MaxWidthPercent);
        DragSetSize(keepZOrder: true); // stay beneath the settings flyout while it is dragged
    }

    /// <summary>Width slider released: reserve the final width with the shell and save.</summary>
    public void CommitWidth()
    {
        _resizing = false;
        UpdatePosition();
        _host.Save();
    }

    /// <summary>
    /// Footer — or below it, the auto-hide taskbar's slot. Neither is part of the list, and
    /// neither starts a panel drag.
    /// </summary>
    bool IsInFooter(int clientY) => clientY >= ContentRect().bottom - _footerPx;

    /// <summary>Client area minus the auto-hide taskbar's slot at the bottom.</summary>
    RECT ContentRect()
    {
        PInvoke.GetClientRect(_hwnd, out RECT rc);
        rc.bottom = Math.Max(rc.top, rc.bottom - _bottomInsetPx);
        return rc;
    }

    FooterButton FooterButtonAt(int clientX, int clientY)
    {
        var content = ContentRect();
        if (!IsInFooter(clientY) || clientY >= content.bottom)
            return FooterButton.None; // the taskbar slot below the footer isn't a button
        return LayoutEngine.FooterButtonAt(content, _footerPx, clientX, clientY);
    }

    void UpdateFooterHover(int clientX, int clientY)
    {
        var hover = FooterButtonAt(clientX, clientY);
        if (hover == _footerHover)
            return;
        _footerHover = hover;
        PInvoke.InvalidateRect(_hwnd, null, false);
    }

    void SetHoverItem(WindowItem? item)
    {
        if (item == _hoverItem)
            return;
        _hoverItem = item;
        // Only the blur depends on it — no repaint needed otherwise
        if (_host.Settings.ScreenShareProtection)
            PInvoke.InvalidateRect(_hwnd, null, false);
    }

    /// <summary>This display's windows in the order of the shared list (the list is reused).</summary>
    IReadOnlyList<WindowItem> CollectMine()
    {
        _mine.Clear();
        foreach (var item in _tracker.Items)
        {
            if (item.Monitor == _display.Handle)
                _mine.Add(item);
        }
        return _mine;
    }

    void Scroll(int wheelDelta) => SetScrollOffset(_scrollOffset + wheelDelta * _wheelStepPx / 120);

    /// <summary>Absolute scroll of the list (wheel and scrollbar drag).</summary>
    internal void SetScrollOffset(int offset)
    {
        var client = ContentRect();
        int maxScroll = Math.Max(0, _layout.TotalHeight - (client.bottom - client.top));
        offset = Math.Clamp(offset, 0, maxScroll);

        if (offset == _scrollOffset)
            return;
        CancelHoverZoom(); // the list moves out from under the pointer
        _scrollOffset = offset;
        PInvoke.InvalidateRect(_hwnd, null, false);
    }

    /// <summary>Does a click at this point of the panel hit a close button?</summary>
    internal bool IsOverCloseButton(int x, int y)
        => HitTest(x, y) is { } li && Inside(LayoutEngine.CloseRect(li.Label), x, y);

    /// <summary>The pointer is over the panel (or its scrollbar): show the scrollbar.</summary>
    internal void PointerSeen()
    {
        if (_pointerNearby)
            return;
        _pointerNearby = true;
        _scrollbar?.UpdateVisibility(true);
    }

    /// <summary>The pointer seems to have left; hide the scrollbar only if it's outside the panel window.</summary>
    internal void PointerMaybeGone()
    {
        if (!_pointerNearby)
            return;
        PInvoke.GetCursorPos(out System.Drawing.Point pt);
        PInvoke.GetWindowRect(_hwnd, out RECT wnd);
        if (pt.X >= wnd.left && pt.X < wnd.right && pt.Y >= wnd.top && pt.Y < wnd.bottom)
            return;
        _pointerNearby = false;
        _scrollbar?.UpdateVisibility(false);
    }

    static int GetXLParam(LPARAM lParam) => (short)(lParam.Value & 0xFFFF);

    static int GetYLParam(LPARAM lParam) => (short)((lParam.Value >> 16) & 0xFFFF);

    static bool Inside(RECT r, int x, int y) => x >= r.left && x < r.right && y >= r.top && y < r.bottom;

    LayoutItem? HitTest(int x, int y) => ElementAt(x, y).Item;

    /// <summary>
    /// The row (or group header) at a point. Inside the list there are no dead zones: the
    /// gaps between rows and the side padding belong to the nearest row or header, so a click
    /// that just misses a row still lands on it instead of on "empty panel" (which would open
    /// the panel menu or start dragging the panel). Only the space above the first and below
    /// the last element counts as empty.
    /// </summary>
    (LayoutItem? Item, GroupHeaderLayout? Header) ElementAt(int x, int y)
    {
        // Header and footer are fixed over the list: items scrolled beneath them can't be hit
        if (y < _headerPx || IsInFooter(y))
            return (null, null);

        LayoutItem? nearestItem = null;
        GroupHeaderLayout? nearestHeader = null;
        int best = int.MaxValue;
        int listTop = int.MaxValue, listBottom = int.MinValue;

        foreach (var li in _layoutItems)
        {
            if (Inside(li.Bounds, x, y))
                return (li, null);
            int distance = VerticalDistance(li.Bounds, y);
            if (distance < best)
            {
                best = distance;
                nearestItem = li;
                nearestHeader = null;
            }
            listTop = Math.Min(listTop, li.Bounds.top);
            listBottom = Math.Max(listBottom, li.Bounds.bottom);
        }
        foreach (var header in _layout.Headers)
        {
            if (Inside(header.Bounds, x, y))
                return (null, header);
            int distance = VerticalDistance(header.Bounds, y);
            if (distance < best)
            {
                best = distance;
                nearestItem = null;
                nearestHeader = header;
            }
            listTop = Math.Min(listTop, header.Bounds.top);
            listBottom = Math.Max(listBottom, header.Bounds.bottom);
        }

        if (y < listTop || y >= listBottom)
            return (null, null); // really empty: above the first or below the last row
        return (nearestItem, nearestHeader);
    }

    static int VerticalDistance(RECT r, int y) => y < r.top ? r.top - y : y >= r.bottom ? y - r.bottom + 1 : 0;

    void OnPress(int x, int y, bool ctrl)
    {
        // Footer buttons and group headers act on release and never drag the panel
        if (IsInFooter(y) || HeaderAt(x, y) is not null)
            return;

        // The handle at the top or empty space: drag the whole panel
        if (y < _headerPx || HitTest(x, y) is not { } li)
        {
            _press = PressState.PanelDrag;
            PInvoke.SetCapture(_hwnd);
            PInvoke.SetCursor(SizeAllCursor);
            return;
        }

        // A click must not suddenly turn on the hover magnifier
        ClearHoverCandidate();

        _press = PressState.Pressed;
        _pressItem = li.Window;
        _pressGroup = li.Group;
        _pressX = x;
        _pressY = y;
        PInvoke.SetCapture(_hwnd);
    }

    /// <summary>
    /// Right button down on a window: wait to see whether it becomes a drag (reorder within
    /// its group, or anywhere in the plain list) or stays a click (expand/collapse, on release).
    /// Headers, the footer and empty space keep their right-click menus.
    /// </summary>
    void OnRightPress(int x, int y)
    {
        if (_press != PressState.None || IsInFooter(y) || HeaderAt(x, y) is not null || HitTest(x, y) is not { } li)
            return;

        ClearHoverCandidate();
        _press = PressState.RightPressed;
        _pressItem = li.Window;
        _pressGroup = li.Group;
        _pressX = x;
        _pressY = y;
        PInvoke.SetCapture(_hwnd);
    }

    void OnMove(int x, int y, bool ctrl)
    {
        switch (_press)
        {
            case PressState.Pressed:
            case PressState.RightPressed:
                if (Math.Abs(x - _pressX) > _dragThresholdPx || Math.Abs(y - _pressY) > _dragThresholdPx)
                {
                    _dragWithRight = _press == PressState.RightPressed;
                    CancelHoverZoom();
                    _press = PressState.Dragging;
                    PInvoke.SetCursor(SizeNSCursor);
                    PInvoke.InvalidateRect(_hwnd, null, false); // highlight of the dragged row
                    DragTo(x, y);
                }
                break;

            case PressState.Dragging:
                PInvoke.SetCursor(SizeNSCursor);
                DragTo(x, y);
                break;

            case PressState.PanelDrag:
                PInvoke.SetCursor(SizeAllCursor);
                break;

            case PressState.None:
                // One hit test per move, shared by the magnifier, pan and the close button
                var over = HitTest(x, y);
                if (ctrl)
                {
                    ClearHoverCandidate();
                    CtrlPan(over, x, y);
                }
                else
                {
                    HoverZoomMove(over, x, y);
                }
                UpdateFooterHover(x, y);
                SetHoverItem(over?.Window);
                SetHoverHeader(HeaderAt(x, y)?.Group);
                UpdateCloseHover(over, x, y);
                break;
        }
    }

    /// <summary>
    /// Hover magnifier: resting over a preview turns on a temporary zoom,
    /// moving pans, leaving the preview restores it.
    /// </summary>
    void HoverZoomMove(LayoutItem? over, int x, int y)
    {
        bool overPreview = over is { IsStrip: false } li && Inside(li.Preview, x, y);

        if (_hoverZoomItem is not null)
        {
            if (overPreview && over!.Value.Window == _hoverZoomItem)
            {
                PInvoke.SetCursor(SizeAllCursor);
                SetCenterFromPoint(_hoverZoomItem, x, y);
            }
            else
            {
                CancelHoverZoom();
            }
            return;
        }

        if (overPreview && _host.Settings.HoverMagnifier)
        {
            var item = over!.Value.Window;
            if (_hoverCandidate != item)
            {
                _hoverCandidate = item;
                PInvoke.SetTimer(_hwnd, HoverZoomTimerId, (uint)_host.Settings.HoverMagnifierDelayMs, null);
            }
        }
        else
        {
            ClearHoverCandidate();
        }
    }

    void TryBeginHoverZoom()
    {
        var candidate = _hoverCandidate;
        _hoverCandidate = null;
        if (candidate is null || _press != PressState.None || _hoverZoomItem is not null)
            return;

        // Is the mouse still over the same preview?
        var pt = GetCursorClientPos();
        if (HitTest(pt.X, pt.Y) is not { IsStrip: false } li || li.Window != candidate
            || !Inside(li.Preview, pt.X, pt.Y))
        {
            return;
        }

        _savedZoom = candidate.Zoom;
        _savedCenterX = candidate.CenterX;
        _savedCenterY = candidate.CenterY;
        _hoverZoomItem = candidate;

        // The magnifier is always exactly ×5, regardless of the persistent Ctrl zoom
        candidate.Zoom = HoverZoomFactor;
        PInvoke.SetCursor(SizeAllCursor);
        SetCenterFromPoint(candidate, pt.X, pt.Y);
        PInvoke.InvalidateRect(_hwnd, null, false);
    }

    void CancelHoverZoom()
    {
        ClearHoverCandidate();
        if (_hoverZoomItem is null)
            return;

        _hoverZoomItem.Zoom = _savedZoom;
        _hoverZoomItem.CenterX = _savedCenterX;
        _hoverZoomItem.CenterY = _savedCenterY;
        _hoverZoomItem = null;
        PInvoke.InvalidateRect(_hwnd, null, false);
    }

    void ClearHoverCandidate()
    {
        if (_hoverCandidate is not null)
        {
            _hoverCandidate = null;
            PInvoke.KillTimer(_hwnd, HoverZoomTimerId);
        }
    }

    void UpdateCloseHover(LayoutItem? over, int x, int y)
    {
        WindowItem? hover = null;
        if (over is { } li && Inside(LayoutEngine.CloseRect(li.Label), x, y))
            hover = li.Window;

        if (hover != _hoverClose)
        {
            _hoverClose = hover;
            PInvoke.InvalidateRect(_hwnd, null, false);
        }

        // Always: otherwise WM_MOUSELEAVE never comes, and the hover magnifier or the
        // close button highlight would stick once the mouse leaves the panel.
        var tme = new TRACKMOUSEEVENT
        {
            cbSize = (uint)sizeof(TRACKMOUSEEVENT),
            dwFlags = TRACKMOUSEEVENT_FLAGS.TME_LEAVE,
            hwndTrack = _hwnd,
        };
        PInvoke.TrackMouseEvent(ref tme);
    }

    void DragTo(int x, int y)
    {
        if (_pressItem is null)
            return;
        if (HitTest(x, y) is not { } over || over.Window == _pressItem)
            return;
        // Anywhere within its own group (or the whole plain list) — open and minimized alike
        if (over.Group != _pressGroup)
            return;
        _tracker.Move(_pressItem, _tracker.IndexOf(over.Window));
    }

    void EndPress()
    {
        bool wasDragging = _press == PressState.Dragging;
        _press = PressState.None;
        _pressItem = null;
        PInvoke.ReleaseCapture();
        if (wasDragging)
            PInvoke.InvalidateRect(_hwnd, null, false); // clear the highlight of the dragged row
    }

    /// <summary>
    /// Dropping the panel: on its own display, switch edge by which half of the screen;
    /// on a free other display, move there (an occupied one already has its own panel).
    /// </summary>
    void DropPanel()
    {
        PInvoke.GetCursorPos(out System.Drawing.Point pt);
        var target = PInvoke.MonitorFromPoint(pt, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);

        if (target == _display.Handle)
        {
            SetEdge(pt.X < (_display.Rect.left + _display.Rect.right) / 2 ? DockEdge.Left : DockEdge.Right);
            return;
        }

        _host.MovePanel(this, target, pt.X);
    }

    /// <summary>Centre of the visible area from the pointer position over this window's preview.</summary>
    void SetCenterFromPoint(WindowItem item, int x, int y)
    {
        foreach (var li in _layoutItems)
        {
            if (li.Window != item || li.IsStrip)
                continue;

            var fit = LayoutEngine.FitRect(li.Preview, item.Aspect);
            int w = fit.right - fit.left, h = fit.bottom - fit.top;
            if (w <= 0 || h <= 0)
                return;

            item.CenterX = Math.Clamp((x - fit.left) / (double)w, 0, 1);
            item.CenterY = Math.Clamp((y - fit.top) / (double)h, 0, 1);
            PInvoke.InvalidateRect(_hwnd, null, false);
            return;
        }
    }

    void OnClick(int x, int y, bool ctrl, bool shift)
    {
        switch (FooterButtonAt(x, y))
        {
            case FooterButton.Privacy:
                _host.SetScreenShareProtection(!_host.Settings.ScreenShareProtection);
                return;
            case FooterButton.Settings:
                _host.ToggleSettings(this);
                return;
            case FooterButton.Start:
                Taskbar.OpenStart();
                return;
            case FooterButton.Browser:
                _host.OpenBrowserWindow();
                return;
            case FooterButton.Explorer:
                _host.OpenExplorerWindow();
                return;
        }

        if (HeaderAt(x, y) is { } header)
        {
            _host.ToggleGroupCollapsed(header.Group);
            return;
        }

        if (HitTest(x, y) is not { } li)
            return;

        if (Inside(LayoutEngine.CloseRect(li.Label), x, y))
        {
            CloseFromPanel(li.Window, x, y);
            return;
        }

        if (ctrl)
        {
            // Ctrl+click: reset this preview's zoom & pan
            li.Window.ResetZoom();
            PInvoke.InvalidateRect(_hwnd, null, false);
            return;
        }

        // Every click counts, however fast — no double-click handling: rows stay in place
        // on focus/minimize/restore, so a quick second click lands on what you aimed at.
        // (Only ✕ keeps a repeat guard: closing removes the row and the next one slides up.)
        var item = li.Window;
        // Shift+click minimizes; a plain click on the focused window minimizes it too —
        // unless Start was open: then the window was behind it, and the click means "show it"
        if (shift || (item.Hwnd == _tracker.ForegroundWindow && !_pressOverFlyout))
        {
            if (!item.IsMinimized)
                Minimize(item);
            return;
        }

        // A fullscreen window would come up beneath the panel and only then see it drop
        // away (on the shell's notice): lower the panel first so it never covers it
        if (!item.IsMinimized && CoversMonitor(item.Hwnd))
            SetFullscreenApp(true);

        // Activate restores a minimized window itself (SW_RESTORE)
        _switch.Activate(item.Hwnd);
    }

    /// <summary>
    /// Asks the window to close (as its own ✕ would; it may ask to save). A repeat click at the
    /// same spot is ignored: after a close the list shifts, and what's under the pointer now is
    /// another window — don't close it by accident.
    /// </summary>
    void CloseFromPanel(WindowItem item, int x, int y)
    {
        if (IsRepeatClick(_closeClickTick, _closeClickX, _closeClickY, x, y))
            return;
        _closeClickTick = Environment.TickCount;
        _closeClickX = x;
        _closeClickY = y;
        PInvoke.PostMessage(item.Hwnd, PInvoke.WM_CLOSE, default, default);
    }

    /// <summary>Middle click on a row or preview closes its window, like a browser tab.</summary>
    void OnMiddleClick(int x, int y)
    {
        if (_press != PressState.None || y < _headerPx || IsInFooter(y) || HeaderAt(x, y) is not null
            || HitTest(x, y) is not { } li)
            return;
        CloseFromPanel(li.Window, x, y);
    }

    /// <summary>Right-click on a window: expand it to a live preview or collapse it back to a row.</summary>
    void OnRightClick(int x, int y, bool shift)
    {
        if (HeaderAt(x, y) is { } header)
        {
            ShowGroupMenu(header.Group);
            return;
        }

        // The menu remains on the top handle, the empty part of the list, and the footer
        if (y < _headerPx || HitTest(x, y) is not { } li)
        {
            ShowContextMenu();
            return;
        }

        CancelHoverZoom();
        var item = li.Window;
        if (shift)
        {
            ShowRowMenu(item);
            return;
        }
        // A minimized window shows the last image Windows kept of it; that peek is separate
        // from the open-window choice, so minimizing never turns rows into previews by itself.
        if (item.IsMinimized)
            item.MinimizedExpanded = !item.MinimizedExpanded;
        else
            item.Expanded = !item.Expanded;
        PInvoke.InvalidateRect(_hwnd, null, false);
    }

    /// <summary>System minimize, handing focus to the next window in the history.</summary>
    void Minimize(WindowItem item)
    {
        if (!PInvoke.IsWindow(item.Hwnd))
            return;
        bool wasForeground = item.Hwnd == _tracker.ForegroundWindow;
        PInvoke.ShowWindow(item.Hwnd, SHOW_WINDOW_CMD.SW_SHOWMINNOACTIVE);
        if (wasForeground)
            _switch.ActivateMostRecentExcept(item.Hwnd);
    }

    /// <summary>Second click of the same gesture: within the double-click time (with a margin) and close by.</summary>
    bool IsRepeatClick(int tick, int px, int py, int x, int y)
    {
        int elapsed = Environment.TickCount - tick;
        if (elapsed < 0 || elapsed > (int)PInvoke.GetDoubleClickTime() + 150)
            return false;
        return Math.Abs(x - px) <= _repeatRadiusPx && Math.Abs(y - py) <= _repeatRadiusPx;
    }

    /// <summary>Ctrl+wheel over a preview: persistent zoom ×1..×5.</summary>
    void CtrlZoom(int wheelDelta)
    {
        CancelHoverZoom(); // Ctrl drives the persistent zoom; the magnifier must not interfere
        var pt = GetCursorClientPos();
        if (HitTest(pt.X, pt.Y) is not { IsStrip: false } li || !Inside(li.Preview, pt.X, pt.Y))
            return;

        var item = li.Window;
        double zoom = Math.Clamp(item.Zoom * (wheelDelta > 0 ? 1.25 : 0.8), 1.0, 5.0);
        if (zoom < 1.05)
        {
            item.ResetZoom();
        }
        else
        {
            item.Zoom = zoom;
        }
        PInvoke.InvalidateRect(_hwnd, null, false);
    }

    /// <summary>Ctrl+mouse move over a zoomed preview: centre of the visible area.</summary>
    void CtrlPan(LayoutItem? over, int x, int y)
    {
        if (over is not { IsStrip: false } li || li.Window.Zoom <= 1.001)
            return;
        PInvoke.SetCursor(SizeAllCursor);
        SetCenterFromPoint(li.Window, x, y);
    }

    System.Drawing.Point GetCursorClientPos()
    {
        PInvoke.GetCursorPos(out System.Drawing.Point pt);
        PInvoke.ScreenToClient(_hwnd, ref pt);
        return pt;
    }

    /// <summary>Resize grip zone: a narrow strip along the panel's inner edge.</summary>
    bool IsInGrip(int clientX)
    {
        PInvoke.GetClientRect(_hwnd, out RECT rc);
        return _mon.Edge == DockEdge.Left
            ? clientX >= rc.right - _gripPx
            : clientX <= _gripPx;
    }

    void ShowContextMenu()
    {
        var menu = PInvoke.CreatePopupMenu();
        if (menu == default)
            return;

        try
        {
            var left = MENU_ITEM_FLAGS.MF_STRING | (_mon.Edge == DockEdge.Left ? MENU_ITEM_FLAGS.MF_CHECKED : 0);
            var right = MENU_ITEM_FLAGS.MF_STRING | (_mon.Edge == DockEdge.Right ? MENU_ITEM_FLAGS.MF_CHECKED : 0);
            var autostart = MENU_ITEM_FLAGS.MF_STRING | (Autostart.IsEnabled() ? MENU_ITEM_FLAGS.MF_CHECKED : 0);
            PInvoke.AppendMenu(menu, left, CmdDockLeft, Strings.DockLeft);
            PInvoke.AppendMenu(menu, right, CmdDockRight, Strings.DockRight);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, CmdSettings, Strings.SettingsMenu);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, CmdHide, Strings.HideHere);
            PInvoke.AppendMenu(menu, autostart, CmdAutostart, Strings.Autostart);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, CmdExit, Strings.Exit);

            PInvoke.GetCursorPos(out System.Drawing.Point pt);
            // Classic trick: without it, a menu of a non-activating window doesn't close on a click elsewhere.
            PInvoke.SetForegroundWindow(_hwnd);
            var cmd = PInvoke.TrackPopupMenu(
                menu,
                TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON,
                pt.X, pt.Y, _hwnd, null);
            PInvoke.PostMessage(_hwnd, 0 /* WM_NULL */, default, default);

            switch ((uint)cmd.Value)
            {
                case CmdDockLeft:
                    SetEdge(DockEdge.Left);
                    break;
                case CmdDockRight:
                    SetEdge(DockEdge.Right);
                    break;
                case CmdHide:
                    // Destroys this panel: from here on up the stack, don't touch its fields
                    _host.SetEnabled(_display.Device, false);
                    break;
                case CmdSettings:
                    _host.OpenSettings(this);
                    break;
                case CmdAutostart:
                    Autostart.Toggle();
                    break;
                case CmdExit:
                    _host.Exit();
                    break;
            }
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
        }
    }

    GroupHeaderLayout? HeaderAt(int x, int y) => ElementAt(x, y).Header;

    void SetHoverHeader(GroupSettings? group)
    {
        if (group == _hoverHeader)
            return;
        _hoverHeader = group;
        PInvoke.InvalidateRect(_hwnd, null, false);
    }

    /// <summary>A text box right over the row's title: Enter or clicking elsewhere saves, Esc cancels.</summary>
    void StartRename(WindowItem item)
    {
        foreach (var li in _layoutItems)
        {
            if (li.Window != item)
                continue;
            // Where the title text is drawn: after the icon, up to the close button
            int pad = LayoutEngine.Scale(5, _dpi), icon = LayoutEngine.Scale(14, _dpi);
            var close = LayoutEngine.CloseRect(li.Label);
            var topLeft = new System.Drawing.Point(li.Label.left + 2 * pad + icon - LayoutEngine.Scale(3, _dpi), li.Label.top);
            var bottomRight = new System.Drawing.Point(close.left, li.Label.bottom);
            PInvoke.ClientToScreen(_hwnd, ref topLeft);
            PInvoke.ClientToScreen(_hwnd, ref bottomRight);
            var screen = new RECT { left = topLeft.X, top = topLeft.Y, right = bottomRight.X, bottom = bottomRight.Y };
            RenameBox.Open(_hwnd, _hInstance, screen, _dpi, item.DisplayTitle,
                text => _host.SetWindowName(item, text), _host.RestoreFocus);
            return;
        }
    }

    /// <summary>Shift+right-click on a row: rename; open its file's folder or a new instance; close.</summary>
    void ShowRowMenu(WindowItem item)
    {
        bool named = _host.HasName(item);
        // File Explorer windows are folders already
        bool explorer = string.Equals(item.ExeName, "explorer", StringComparison.OrdinalIgnoreCase);
        bool located = !explorer && WindowLocation.Find(item, thorough: false) is not null;
        var newInstance = Launcher.NewInstanceCommand(item);
        static MENU_ITEM_FLAGS Enabled(bool on) => on ? MENU_ITEM_FLAGS.MF_STRING : MENU_ITEM_FLAGS.MF_STRING | MENU_ITEM_FLAGS.MF_GRAYED;
        var menu = PInvoke.CreatePopupMenu();
        if (menu == default)
            return;
        try
        {
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, CmdRename, Strings.RenameMenu);
            if (named)
                PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, CmdRemoveName, Strings.RemoveName);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
            if (!explorer)
                PInvoke.AppendMenu(menu, Enabled(located), CmdOpenDirectory, Strings.OpenDirectory);
            PInvoke.AppendMenu(menu, Enabled(newInstance is not null), CmdNewInstance, Strings.NewInstance);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, CmdClose, Strings.CloseWindow);

            PInvoke.GetCursorPos(out System.Drawing.Point pt);
            PInvoke.SetForegroundWindow(_hwnd);
            var cmd = PInvoke.TrackPopupMenu(
                menu,
                TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON,
                pt.X, pt.Y, _hwnd, null);
            PInvoke.PostMessage(_hwnd, 0 /* WM_NULL */, default, default);

            switch ((uint)cmd.Value)
            {
                case CmdRename:
                    StartRename(item);
                    break;
                case CmdRemoveName:
                    _host.RemoveWindowName(item);
                    break;
                case CmdOpenDirectory:
                    if (WindowLocation.Find(item, thorough: true) is { } path)
                        Launcher.ShowInExplorer(path);
                    break;
                case CmdNewInstance:
                    if (newInstance is { } command)
                        Launcher.StartNewInstance(command);
                    break;
                case CmdClose:
                    PInvoke.PostMessage(item.Hwnd, PInvoke.WM_CLOSE, default, default);
                    break;
            }
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
        }
    }

    /// <summary>
    /// Right-click on a group header: move it up/down past the neighbouring group shown on
    /// this panel, collapse/expand, or edit it in settings.
    /// </summary>
    void ShowGroupMenu(GroupSettings group)
    {
        GroupSettings? above = null, below = null;
        for (int i = 0; i < _groups.Count; i++)
        {
            if (_groups[i].Group != group)
                continue;
            if (i > 0)
                above = _groups[i - 1].Group;
            if (i + 1 < _groups.Count)
                below = _groups[i + 1].Group;
            break;
        }

        var menu = PInvoke.CreatePopupMenu();
        if (menu == default)
            return;
        try
        {
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING | (above is null ? MENU_ITEM_FLAGS.MF_GRAYED : 0),
                CmdGroupUp, Strings.MoveUp);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING | (below is null ? MENU_ITEM_FLAGS.MF_GRAYED : 0),
                CmdGroupDown, Strings.MoveDown);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, CmdGroupToggle,
                group.Collapsed ? Strings.ExpandGroup : Strings.CollapseGroup);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, CmdGroupEdit,
                group.IsUngrouped ? Strings.GroupSettingsMenu : Strings.EditGroup);

            PInvoke.GetCursorPos(out System.Drawing.Point pt);
            PInvoke.SetForegroundWindow(_hwnd);
            var cmd = PInvoke.TrackPopupMenu(
                menu,
                TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON,
                pt.X, pt.Y, _hwnd, null);
            PInvoke.PostMessage(_hwnd, 0 /* WM_NULL */, default, default);

            switch ((uint)cmd.Value)
            {
                case CmdGroupUp when above is not null:
                    _host.MoveGroup(group, above, before: true);
                    break;
                case CmdGroupDown when below is not null:
                    _host.MoveGroup(group, below, before: false);
                    break;
                case CmdGroupToggle:
                    _host.ToggleGroupCollapsed(group);
                    break;
                case CmdGroupEdit:
                    _host.OpenSettings(this, group.IsUngrouped ? null : group);
                    break;
            }
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
        }
    }

    internal void SetEdge(DockEdge edge)
    {
        if (_mon.Edge == edge)
            return;
        _mon.Edge = edge;
        UpdatePosition();
        _host.Save();
    }

    #endregion
}

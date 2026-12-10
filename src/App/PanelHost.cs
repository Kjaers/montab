using Montab.Config;
using Montab.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace Montab.App;

/// <summary>
/// Owns the application: one window tracker for the whole system, a panel for each
/// enabled display, and the tray icon. Rebuilds the set of panels when the display
/// configuration or the settings change.
/// </summary>
internal sealed unsafe class PanelHost
{
    readonly Settings _settings;
    readonly WindowTracker _tracker = new();
    readonly SwitchController _switch = new();
    readonly List<DisplayInfo> _displays = [];
    readonly Dictionary<string, PanelWindow> _panels = [];
    readonly List<string> _stale = [];
    readonly HINSTANCE _hInstance;
    TrayIcon? _tray;
    /// <summary>Quick "hide all" from the tray: no panels, but the per-display settings are kept.</summary>
    bool _hidden;

    public PanelHost(Settings settings)
    {
        _settings = settings;
        _hInstance = (HINSTANCE)PInvoke.GetModuleHandle(default(string)).Value;
    }

    public Settings Settings => _settings;

    public WindowTracker Tracker => _tracker;

    public SwitchController Switch => _switch;

    /// <summary>The system's displays from left to right: the order of the tray menu items.</summary>
    public IReadOnlyList<DisplayInfo> Displays => _displays;

    /// <summary>All panels are hidden for now (left click on the tray icon).</summary>
    public bool Hidden => _hidden;

    public void Start()
    {
        _tray = new TrayIcon(this, _hInstance);

        _tracker.Changed += OnTrackerChanged;
        _tracker.ForegroundChanged += _switch.OnForegroundChanged;
        _tracker.ForegroundChanged += _ => UpdateActivatable();
        _tracker.ForegroundChanged += OnForegroundChanged;
        _tracker.Added += OnWindowAdded;
        _tracker.Destroyed += OnWindowDestroyed;
        _tracker.Shown += OnWindowShown;
        _tracker.TitleChanged += OnTitleChanged;
        // Automatic switches through the history never go to minimized windows
        _switch.IsEligibleTarget = hwnd => _tracker.TryGet(hwnd, out var item) && !item.IsMinimized;

        ApplyTaskbar();
        RefreshDisplays();
        _tracker.ExpandByDefault = _settings.ExpandByDefault;
        _tracker.Start();
        _switch.OnForegroundChanged(_tracker.ForegroundWindow);
        BindWindowNames();
    }

    /// <summary>Panels accept activation only while a shell flyout has the foreground.</summary>
    void UpdateActivatable()
    {
        foreach (var panel in _panels.Values)
            panel.UpdateActivatable();
    }

    /// <summary>Footer globe: a new window of the default browser.</summary>
    public void OpenBrowserWindow() => Launcher.StartBrowserWindow();

    /// <summary>Footer folder: a new File Explorer window.</summary>
    public void OpenExplorerWindow() => Launcher.StartExplorerWindow();

    void OnForegroundChanged(HWND foreground)
    {
        foreach (var panel in _panels.Values)
            panel.OnForegroundChanged(foreground);
    }

    void OnTrackerChanged()
    {
        foreach (var panel in _panels.Values)
            panel.Invalidate();
    }

    /// <summary>Rebuilds the set of panels for the current displays and settings.</summary>
    public void RefreshDisplays()
    {
        DisplayList.Enumerate(_displays);
        if (_settings.HideTaskbar)
            Taskbar.SetVisible(false); // a newly connected display may bring its own taskbar

        // Display disconnected, its panel turned off, or everything hidden: the window is no longer needed
        _stale.Clear();
        foreach (var (device, _) in _panels)
        {
            if (_hidden || !TryFind(device, out _) || !_settings.For(device).Enabled)
                _stale.Add(device);
        }
        foreach (var device in _stale)
        {
            _panels[device].Destroy();
            _panels.Remove(device);
        }

        foreach (var display in _displays)
        {
            var mon = _settings.For(display.Device);
            if (!mon.Enabled || _hidden)
                continue;

            if (_panels.TryGetValue(display.Device, out var existing))
            {
                existing.SetDisplay(display);
            }
            else
            {
                var panel = new PanelWindow(this, mon);
                panel.Create(_hInstance, display);
                _panels[display.Device] = panel;
            }
        }

        // Windows may have moved along with the changed display geometry
        _tracker.RefreshMonitors();
        _tray?.SyncIcon();
    }

    /// <summary>Explorer restarted and forgot every appbar: register again.</summary>
    public void ReregisterAppBars()
    {
        ApplyTaskbar(); // Explorer restarted: a brand-new taskbar
        foreach (var panel in _panels.Values)
            panel.ReregisterAppBar();
    }

    /// <summary>
    /// Self-healing after hibernation or a work area reset: a panel the work area
    /// has crept under registers again. true: something was fixed.
    /// </summary>
    public bool HealAppBars()
    {
        bool healed = false;
        foreach (var panel in _panels.Values)
        {
            if (panel.IsWorkAreaBroken())
            {
                panel.ReregisterAppBar();
                healed = true;
            }
        }
        return healed;
    }

    /// <summary>
    /// The usable screen area changed (taskbar auto-hide toggled, taskbar resized or moved):
    /// re-place panels whose height no longer fits their strip.
    /// </summary>
    public void RefitPanels()
    {
        foreach (var panel in _panels.Values)
        {
            if (panel.NeedsRefit())
                panel.Relayout();
        }
    }

    /// <summary>
    /// Left click on the tray icon: hide/restore the panels on every display.
    /// The per-display settings are untouched: on restore everything is as it was.
    /// </summary>
    public void ToggleHidden()
    {
        _hidden = !_hidden;
        RefreshDisplays();
    }

    public void SetEnabled(string device, bool enabled)
    {
        var mon = _settings.For(device);
        // Turning a panel on from the menu is an explicit request to show it: lifts "hide all"
        bool unhide = enabled && _hidden;
        if (mon.Enabled == enabled && !unhide)
            return;

        mon.Enabled = enabled;
        _hidden &= !unhide;
        _settings.Save();
        RefreshDisplays();
    }

    public void SetEdge(string device, DockEdge edge)
    {
        var mon = _settings.For(device);
        if (mon.Edge == edge)
            return;
        mon.Edge = edge;
        _settings.Save();
        if (_panels.TryGetValue(device, out var panel))
            panel.Relayout();
    }

    /// <summary>
    /// The panel was dropped on another display: if that one is free, move there;
    /// an occupied one already has its own panel, and there is no reason to touch it.
    /// </summary>
    public void MovePanel(PanelWindow panel, HMONITOR target, int cursorX)
    {
        if (!TryFind(target, out var display))
            return;

        var mon = _settings.For(display.Device);
        if (mon.Enabled)
            return;

        mon.Enabled = true;
        mon.Edge = cursorX < (display.Rect.left + display.Rect.right) / 2 ? DockEdge.Left : DockEdge.Right;
        _settings.For(panel.Device).Enabled = false;
        _settings.Save();
        RefreshDisplays();
    }

    #region Settings (applied live from the settings flyout)

    /// <summary>Default for new windows; also applied to every window open right now.</summary>
    public void SetExpandByDefault(bool expand)
    {
        _settings.ExpandByDefault = expand;
        _tracker.ExpandByDefault = expand;
        _tracker.SetAllExpanded(expand);
        _settings.Save();
    }

    /// <summary>Live while the slider moves; saved by <see cref="Save"/> on release.</summary>
    public void SetUiScale(double scale)
    {
        scale = Math.Clamp(scale, Settings.MinUiScale, Settings.MaxUiScale);
        if (Math.Abs(scale - _settings.UiScale) < 0.001)
            return;
        _settings.UiScale = scale;
        foreach (var panel in _panels.Values)
            panel.ApplyUiScale();
    }

    public void SetHoverMagnifier(bool enabled)
    {
        _settings.HoverMagnifier = enabled;
        _settings.Save();
    }

    /// <summary>Clock in the auto-hide taskbar's strip on/off; every panel redraws and (re)arms its timer.</summary>
    public void SetShowClock(bool show)
    {
        _settings.ShowClock = show;
        _settings.Save();
        foreach (var panel in _panels.Values)
            panel.UpdateClock();
        RefitPanels(); // with the taskbar hidden, the strip exists only for the clock
    }

    /// <summary>Settings toggle: keep the Windows taskbar hidden, or bring it back.</summary>
    public void SetHideTaskbar(bool hide)
    {
        _settings.HideTaskbar = hide;
        ApplyTaskbar();
        _settings.Save();
        foreach (var panel in _panels.Values)
            panel.Relayout(); // the bottom strip and z-order follow the taskbar
    }

    /// <summary>
    /// Hide the taskbar (switching it to auto-hide first, so it reserves no screen space), or
    /// restore it. Run at start, when Explorer restarts and when displays change.
    /// </summary>
    void ApplyTaskbar()
    {
        if (!_settings.HideTaskbar)
        {
            RestoreTaskbar();
            return;
        }
        if (!Taskbar.AutoHide)
        {
            Taskbar.AutoHide = true;
            _settings.TaskbarAutoHideByMontab = true;
            _settings.Save();
        }
        Taskbar.SetVisible(false);
    }

    /// <summary>The taskbar as the user had it: shown, and auto-hide only if they chose it.</summary>
    public void RestoreTaskbar()
    {
        Taskbar.SetVisible(true);
        if (_settings.TaskbarAutoHideByMontab)
        {
            Taskbar.AutoHide = false;
            _settings.TaskbarAutoHideByMontab = false;
            _settings.Save();
        }
    }

    /// <summary>Explorer shows its taskbar again now and then (Win key, notifications): hide it again.</summary>
    void OnWindowShown(HWND hwnd)
    {
        if (_settings.HideTaskbar && Taskbar.IsTaskbar(hwnd))
            PInvoke.ShowWindowAsync(hwnd, Windows.Win32.UI.WindowsAndMessaging.SHOW_WINDOW_CMD.SW_HIDE);
    }

    /// <summary>Portable mode on/off; false if the new location couldn't be written.</summary>
    public bool SetPortable(bool portable) => _settings.SetPortable(portable);

    /// <summary>Live while the slider moves (read when the next hover starts); saved on release.</summary>
    public void SetMagnifierDelay(int milliseconds)
        => _settings.HoverMagnifierDelayMs = Math.Clamp(milliseconds, Settings.MinMagnifierDelayMs, Settings.MaxMagnifierDelayMs);

    /// <summary>Footer eye button or the settings toggle: blur window titles on every panel.</summary>
    public void SetScreenShareProtection(bool enabled)
    {
        _settings.ScreenShareProtection = enabled;
        _settings.Save();
        foreach (var panel in _panels.Values)
            panel.Invalidate();
        _settingsWindow?.Refresh();
    }

    #endregion

    #region Groups

    public void SetGrouping(bool enabled)
    {
        _settings.Grouping = enabled;
        GroupsChanged();
    }

    public void ToggleGroupCollapsed(GroupSettings group)
    {
        group.Collapsed = !group.Collapsed;
        GroupsChanged();
    }

    /// <summary>Priority change: place the group just before or after a neighbouring group.</summary>
    public void MoveGroup(GroupSettings group, GroupSettings neighbour, bool before)
    {
        var groups = _settings.Groups;
        if (group == neighbour || !groups.Remove(group))
            return;
        int index = groups.IndexOf(neighbour);
        if (index < 0)
            index = groups.Count;
        else if (!before)
            index++;
        groups.Insert(index, group);
        GroupsChanged();
    }

    /// <summary>New empty group, placed just above Ungrouped.</summary>
    public GroupSettings AddGroup()
    {
        var group = new GroupSettings { Name = Strings.NewGroup };
        int index = _settings.Groups.FindIndex(static g => g.IsUngrouped);
        _settings.Groups.Insert(index < 0 ? _settings.Groups.Count : index, group);
        GroupsChanged();
        return group;
    }

    public void DeleteGroup(GroupSettings group)
    {
        if (group.IsUngrouped)
            return; // the catch-all always exists
        _settings.Groups.Remove(group);
        GroupsChanged();
    }


    #region Window names

    /// <summary>Names attached to open windows.</summary>
    readonly Dictionary<HWND, WindowName> _named = [];
    /// <summary>Explorer windows whose folder to look up once the current event is handled.</summary>
    readonly HashSet<HWND> _folderChecks = [];
    /// <summary>Lookups that failed (Explorer busy) are retried a few times.</summary>
    int _folderRetries;
    const int MaxFolderRetries = 5;
    const uint FolderCheckDelayMs = 400;

    const string ExplorerApp = "explorer";

    static bool IsExplorer(WindowItem item) => string.Equals(item.ExeName, ExplorerApp, StringComparison.OrdinalIgnoreCase);

    public bool HasName(WindowItem item) => _named.ContainsKey(item.Hwnd);

    /// <summary>
    /// At start: reattach saved names to windows still open (montab was restarted), and drop
    /// the ones whose window is gone, except Explorer ones, which wait for their folder.
    /// </summary>
    void BindWindowNames()
    {
        bool changed = false;
        for (int i = _settings.WindowNames.Count - 1; i >= 0; i--)
        {
            var name = _settings.WindowNames[i];
            var hwnd = new HWND((nint)name.Hwnd);
            if (name.Hwnd != 0 && _tracker.TryGet(hwnd, out var item) && SameWindow(name, hwnd))
            {
                Attach(item, name);
                if (IsExplorer(item))
                    CheckFolderLater(item.Hwnd); // it may have moved on while montab was closed
                continue;
            }
            if (name.Hwnd != 0)
            {
                name.Hwnd = 0;
                changed = true;
            }
            if (name.Folder.Length == 0)
            {
                _settings.WindowNames.RemoveAt(i);
                changed = true;
            }
        }
        if (changed)
            _settings.Save();
        if (HasWaitingFolders())
        {
            foreach (var item in _tracker.Items)
            {
                if (IsExplorer(item) && !_named.ContainsKey(item.Hwnd))
                    CheckFolderLater(item.Hwnd);
            }
        }
    }

    /// <summary>The same window as when it was named: same process, started at the same moment.</summary>
    static bool SameWindow(WindowName name, HWND hwnd)
    {
        var (pid, started) = ProcessOf(hwnd);
        return pid == name.ProcessId && started == name.ProcessStart;
    }

    static (uint Pid, long Started) ProcessOf(HWND hwnd)
    {
        uint pid = 0;
        PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        if (pid == 0)
            return (0, 0);
        var process = PInvoke.OpenProcess(Windows.Win32.System.Threading.PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == default)
            return (pid, 0);
        try
        {
            if (!PInvoke.GetProcessTimes(process, out var created, out _, out _, out _))
                return (pid, 0);
            return (pid, (long)(((ulong)(uint)created.dwHighDateTime << 32) | (uint)created.dwLowDateTime));
        }
        finally
        {
            PInvoke.CloseHandle(process);
        }
    }

    void Attach(WindowItem item, WindowName name)
    {
        var (pid, started) = ProcessOf(item.Hwnd);
        name.Hwnd = (nint)item.Hwnd.Value;
        name.ProcessId = pid;
        name.ProcessStart = started;
        _named[item.Hwnd] = name;
        item.CustomName = name.Name;
    }

    bool HasWaitingFolders()
    {
        foreach (var name in _settings.WindowNames)
        {
            if (name.Hwnd == 0 && name.Folder.Length > 0)
                return true;
        }
        return false;
    }

    /// <summary>Rename (the row's text box): a name for this window, or none if empty.</summary>
    public void SetWindowName(WindowItem item, string text)
    {
        text = text.Trim();
        if (text.Length == 0 || text == item.Title)
        {
            RemoveWindowName(item);
            return;
        }
        if (_named.TryGetValue(item.Hwnd, out var name))
        {
            name.Name = text;
        }
        else
        {
            name = new WindowName { Name = text };
            _settings.WindowNames.Add(name);
            Attach(item, name);
        }
        if (IsExplorer(item))
            CheckFolderLater(item.Hwnd); // remember its folder for after a restart
        item.CustomName = text;
        NamesChanged();
    }

    public void RemoveWindowName(WindowItem item)
    {
        if (!_named.Remove(item.Hwnd, out var name))
            return;
        _settings.WindowNames.Remove(name);
        item.CustomName = null;
        NamesChanged();
    }

    void NamesChanged()
    {
        _settings.Save();
        foreach (var panel in _panels.Values)
            panel.Invalidate();
    }

    void OnWindowAdded(WindowItem item)
    {
        // Back from hidden/cloaked (another virtual desktop): it keeps its name
        if (_named.TryGetValue(item.Hwnd, out var name))
            item.CustomName = name.Name;
        else if (IsExplorer(item) && HasWaitingFolders())
            CheckFolderLater(item.Hwnd);
    }

    /// <summary>
    /// A window closed (only hiding or cloaking it keeps the name attached). An Explorer name
    /// stays with its folder, waiting for a window that shows it; any other name goes.
    /// </summary>
    void OnWindowDestroyed(HWND hwnd)
    {
        if (!_named.Remove(hwnd, out var name))
            return;
        name.Hwnd = 0;
        if (name.Folder.Length == 0)
            _settings.WindowNames.Remove(name);
        _settings.Save();
    }

    void OnTitleChanged(WindowItem item)
    {
        // An Explorer window's title follows its folder: keep the remembered folder current,
        // or see whether it now shows a folder that has a name waiting
        if (IsExplorer(item) && (_named.ContainsKey(item.Hwnd) || HasWaitingFolders()))
            CheckFolderLater(item.Hwnd);
    }

    /// <summary>
    /// Asking Explorer is a cross-process call during which our message loop runs, so it
    /// never happens inside an event handler: it is queued and run from the tray window.
    /// </summary>
    void CheckFolderLater(HWND hwnd)
    {
        _folderChecks.Add(hwnd);
        _folderRetries = 0;
        _tray?.ScheduleDeferred(FolderCheckDelayMs);
    }

    /// <summary>Queued Explorer folder lookups (see <see cref="CheckFolderLater"/>).</summary>
    public void RunDeferred()
    {
        if (_folderChecks.Count == 0)
            return;
        var windows = new HWND[_folderChecks.Count];
        _folderChecks.CopyTo(windows);
        _folderChecks.Clear();
        var failed = new List<HWND>();

        bool changed = false;
        foreach (var hwnd in windows)
        {
            if (!_tracker.TryGet(hwnd, out var item))
                continue;
            string? folder = ExplorerFolders.ActiveFolder(hwnd);
            if (folder is null)
            {
                failed.Add(hwnd);
                continue;
            }
            if (_named.TryGetValue(hwnd, out var name))
            {
                if (name.Folder != folder)
                {
                    name.Folder = folder;
                    changed = true;
                }
                continue;
            }
            foreach (var waiting in _settings.WindowNames)
            {
                if (waiting.Hwnd == 0 && string.Equals(waiting.Folder, folder, StringComparison.OrdinalIgnoreCase))
                {
                    Attach(item, waiting);
                    changed = true;
                    break;
                }
            }
        }
        if (changed)
            NamesChanged();

        if (failed.Count > 0 && _folderRetries < MaxFolderRetries)
        {
            _folderRetries++;
            foreach (var hwnd in failed)
                _folderChecks.Add(hwnd);
            _tray?.ScheduleDeferred(FolderCheckDelayMs * 2);
        }
    }

    #endregion

    /// <summary>Any group edit: save and redraw every panel (and the flyout's summary rows).</summary>
    public void GroupsChanged()
    {
        _settings.Save();
        foreach (var panel in _panels.Values)
            panel.Invalidate();
        _settingsWindow?.Refresh();
    }

    #endregion

    #region Settings flyout

    SettingsWindow? _settingsWindow;

    /// <summary>Cog click: open the flyout for this panel, or close it if it is already open there.</summary>
    public void ToggleSettings(PanelWindow panel)
    {
        if (_settingsWindow is { } open && open.Panel == panel)
        {
            CloseSettings();
            return;
        }
        OpenSettings(panel);
    }

    /// <param name="group">Open straight on this group's page (right-click → Edit group…).</param>
    public void OpenSettings(PanelWindow panel, GroupSettings? group = null)
    {
        CloseSettings();
        _settingsWindow = new SettingsWindow(this, panel, _hInstance, group);
    }

    /// <summary>From the tray: the panel on the monitor under the cursor, else any panel.</summary>
    public void OpenSettingsNearCursor()
    {
        PInvoke.GetCursorPos(out System.Drawing.Point pt);
        var monitor = PInvoke.MonitorFromPoint(pt, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        PanelWindow? target = null;
        foreach (var panel in _panels.Values)
        {
            target ??= panel;
            if (panel.Monitor == monitor)
            {
                target = panel;
                break;
            }
        }
        if (target is not null)
            OpenSettings(target);
    }

    /// <summary>Settings need a panel to sit next to; none while all are hidden or disabled.</summary>
    public bool HasPanels => _panels.Count > 0;

    void CloseSettings()
    {
        _settingsWindow?.Close();
        _settingsWindow = null;
    }

    /// <summary>Give focus back to the last app window the user was in (the tracker's foreground).</summary>
    public void RestoreFocus()
    {
        var window = _tracker.ForegroundWindow;
        if (window != default && PInvoke.IsWindow(window) && !PInvoke.IsIconic(window))
            _switch.Activate(window);
    }

    /// <summary>The flyout destroyed itself (Esc, ✕, lost focus).</summary>
    public void OnSettingsClosed(SettingsWindow window)
    {
        if (_settingsWindow == window)
            _settingsWindow = null;
    }

    /// <summary>A panel is going away: a flyout attached to it goes too.</summary>
    public void OnPanelDestroyed(PanelWindow panel)
    {
        if (_settingsWindow is { } open && open.Panel == panel)
            CloseSettings();
    }

    #endregion

    public void Save() => _settings.Save();

    public void Exit()
    {
        if (_settings.HideTaskbar)
            RestoreTaskbar(); // the setting stays on: hidden again when montab next starts
        _settings.Save();
        CloseSettings();

        foreach (var panel in _panels.Values)
            panel.Destroy();
        _panels.Clear();

        _tray?.Dispose();
        _tray = null;
        _tracker.Dispose();
        PInvoke.PostQuitMessage(0);
    }

    bool TryFind(string device, out DisplayInfo display)
    {
        foreach (var candidate in _displays)
        {
            if (candidate.Device == device)
            {
                display = candidate;
                return true;
            }
        }
        display = default;
        return false;
    }

    bool TryFind(HMONITOR handle, out DisplayInfo display)
    {
        foreach (var candidate in _displays)
        {
            if (candidate.Handle == handle)
            {
                display = candidate;
                return true;
            }
        }
        display = default;
        return false;
    }
}

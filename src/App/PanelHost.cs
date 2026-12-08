using Montab.Config;
using Montab.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace Montab.App;

/// <summary>
/// Владелец приложения: один трекер окон на всю систему, по панели на каждый
/// включённый монитор и иконка в трее. Пересобирает набор панелей, когда
/// меняется конфигурация дисплеев или настройки.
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
    /// <summary>Быстрое «скрыть всё» из трея: панелей нет, но настройки мониторов целы.</summary>
    bool _hidden;

    public PanelHost(Settings settings)
    {
        _settings = settings;
        _hInstance = (HINSTANCE)PInvoke.GetModuleHandle(default(string)).Value;
    }

    public Settings Settings => _settings;

    public WindowTracker Tracker => _tracker;

    public SwitchController Switch => _switch;

    /// <summary>Мониторы системы слева направо — порядок пунктов в меню трея.</summary>
    public IReadOnlyList<DisplayInfo> Displays => _displays;

    /// <summary>Все панели временно скрыты (левый клик по иконке в трее).</summary>
    public bool Hidden => _hidden;

    public void Start()
    {
        _tray = new TrayIcon(this, _hInstance);

        _tracker.Changed += OnTrackerChanged;
        _tracker.ForegroundChanged += _switch.OnForegroundChanged;
        _tracker.ForegroundChanged += _ => UpdateActivatable();
        _tracker.ForegroundChanged += OnForegroundChanged;
        _tracker.Added += OnWindowAdded;
        // Автопереходы по истории не идут в свёрнутые окна
        _switch.IsEligibleTarget = hwnd => _tracker.TryGet(hwnd, out var item) && !item.IsMinimized;

        RefreshDisplays();
        _tracker.ExpandByDefault = _settings.ExpandByDefault;
        _tracker.Start();
        _switch.OnForegroundChanged(_tracker.ForegroundWindow);
    }

    /// <summary>Panels accept activation only while a shell flyout has the foreground.</summary>
    void UpdateActivatable()
    {
        foreach (var panel in _panels.Values)
            panel.UpdateActivatable();
    }

    /// <summary>A window we launched from a footer button and still have to bring to its panel's screen.</summary>
    (string ExeName, HMONITOR Monitor, long Deadline)? _awaited;

    /// <summary>Footer globe: a new window of the default browser, on this panel's screen.</summary>
    public void OpenBrowserWindow(PanelWindow panel)
    {
        if (Launcher.StartBrowserWindow() is { } exeName)
            Await(exeName, panel);
    }

    /// <summary>Footer folder: a new File Explorer window, on this panel's screen.</summary>
    public void OpenExplorerWindow(PanelWindow panel)
    {
        if (Launcher.StartExplorerWindow())
            Await("explorer", panel);
    }

    void Await(string exeName, PanelWindow panel) =>
        // Browsers can take a while to start cold; after that, a window of theirs is not ours to move
        _awaited = (exeName, panel.Monitor, Environment.TickCount64 + 15_000);

    void OnWindowAdded(WindowItem item)
    {
        if (_awaited is not { } awaited)
            return;
        if (Environment.TickCount64 > awaited.Deadline)
        {
            _awaited = null;
            return;
        }
        if (!string.Equals(item.ExeName, awaited.ExeName, StringComparison.OrdinalIgnoreCase))
            return;
        _awaited = null;
        Launcher.MoveToMonitor(item.Hwnd, awaited.Monitor);
        _switch.Activate(item.Hwnd);
    }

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

    /// <summary>Пересобирает набор панелей под текущие мониторы и настройки.</summary>
    public void RefreshDisplays()
    {
        DisplayList.Enumerate(_displays);

        // Монитор отключили, панель на нём выключили или скрыли всё — окно больше не нужно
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

        // Окна могли переехать вместе с изменившейся геометрией дисплеев
        _tracker.RefreshMonitors();
        _tray?.SyncIcon();
    }

    /// <summary>Explorer перезапустился и забыл все appbar'ы — регистрируемся заново.</summary>
    public void ReregisterAppBars()
    {
        foreach (var panel in _panels.Values)
            panel.ReregisterAppBar();
    }

    /// <summary>
    /// Самолечение после гибернации/сброса work area: панель, под которую
    /// залезла рабочая область, регистрируется заново. true — что-то чинили.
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
    /// Левый клик по иконке в трее: убрать/вернуть панели на всех мониторах.
    /// Настройки мониторов не трогаются — при возврате всё как было.
    /// </summary>
    public void ToggleHidden()
    {
        _hidden = !_hidden;
        RefreshDisplays();
    }

    public void SetEnabled(string device, bool enabled)
    {
        var mon = _settings.For(device);
        // Включение панели из меню — явная просьба её показать, снимает «скрыть всё»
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
    /// Панель бросили на другой монитор: если он свободен — переезжаем туда,
    /// у занятого своя панель уже есть, и трогать её незачем.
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

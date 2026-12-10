using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Montab.Config;
using Montab.UI;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.App;

/// <summary>
/// Settings flyout, opened from the cog at the bottom of a panel (or a menu) next to that
/// panel. It stays exactly where it opened until it closes; switching pages only changes its
/// height, growing upward from the same bottom edge. Custom-drawn GDI in the panel's dark
/// style, plus native EDIT controls for text. Every change applies live and is saved.
/// Closes on Esc, ✕, or when another window gets focus.
/// Pages: the main page, and one page per group (name, threshold, programs).
/// </summary>
internal sealed unsafe class SettingsWindow
{
    const string ClassName = "montab.settings";

    // Logical sizes at 96 DPI. The flyout follows the monitor DPI but not the UI scale,
    // so it doesn't resize under the cursor while the scale slider is being dragged.
    const int WidthLogical = 300;
    const int PadLogical = 16;
    const int TitleLogical = 44;
    const int SectionLogical = 34;
    const int RowLogical = 38;
    const int SliderRowLogical = 58;
    const int GapToPanelLogical = 8;
    const int SwitchWidthLogical = 40;
    const int SwitchHeightLogical = 20;
    const int SegmentWidthLogical = 64;
    const int SegmentHeightLogical = 26;
    const int TrackHeightLogical = 4;
    const int KnobLogical = 16;
    const int FieldHeightLogical = 28;
    const int EditHeightLogical = 18;
    const int ChipHeightLogical = 24;
    const int StepButtonLogical = 26;
    const int StepValueLogical = 40;
    const int AddButtonWidthLogical = 72;
    const int LabelColumnLogical = 90;

    const nuint VkEscape = 0x1B;
    const nuint VkReturn = 0x0D;
    const uint EnChange = 0x0300;
    const uint EsAutoHScroll = 0x0080;
    const uint EmSetSel = 0x00B1;
    static readonly HWND TopmostAnchor = new(-1); // HWND_TOPMOST

    // COLORREF = 0x00BBGGRR
    static readonly COLORREF Background = new(0x00202020);
    static readonly COLORREF BorderColor = new(0x00454545);
    static readonly COLORREF TextColor = new(0x00E8E8E8);
    static readonly COLORREF TextDim = new(0x00999999);
    static readonly COLORREF Accent = new(0x00D47800);      // #0078D4
    static readonly COLORREF ControlFill = new(0x00383838);
    static readonly COLORREF ControlEdge = new(0x00808080);
    static readonly COLORREF KnobOff = new(0x00C8C8C8);
    static readonly COLORREF White = new(0x00FFFFFF);
    static readonly COLORREF CloseHover = new(0x002311E8); // #E81123
    static readonly COLORREF HoverFill = new(0x002E2E2E);
    static readonly COLORREF EditFill = new(0x00151515);
    static readonly COLORREF DangerText = new(0x006B6BFF); // #FF6B6B

    #region Rows

    abstract class Row
    {
        public RECT Bounds;
    }

    sealed class SectionRow(string title) : Row
    {
        public readonly string Title = title;
    }

    sealed class ToggleRow(string label, Func<bool> get, Action<bool> set) : Row
    {
        public readonly string Label = label;
        public readonly Func<bool> Get = get;
        public readonly Action<bool> Set = set;
    }

    sealed class ChoiceRow(string label, string[] options, Func<int> get, Action<int> set) : Row
    {
        public readonly string Label = label;
        public readonly string[] Options = options;
        public readonly Func<int> Get = get;
        public readonly Action<int> Set = set;
    }

    /// <summary>Change runs live while dragging; Commit once on release (save, shell negotiation).</summary>
    sealed class SliderRow(string label, double min, double max, double step,
        Func<double> get, Action<double> change, Action commit, Func<double, string> format) : Row
    {
        public readonly string Label = label;
        public readonly double Min = min, Max = max, Step = step;
        public readonly Func<double> Get = get;
        public readonly Action<double> Change = change;
        public readonly Action Commit = commit;
        public readonly Func<double, string> Format = format;

        public double ValueAt(double fraction)
        {
            double raw = Min + fraction * (Max - Min);
            double snapped = Min + Math.Round((raw - Min) / Step) * Step;
            return Math.Clamp(snapped, Min, Max);
        }

        public double FractionOf(double value) => Math.Clamp((value - Min) / (Max - Min), 0, 1);
    }

    /// <summary>Wrapped explanatory text; may change (status lines) and may be an error (red).</summary>
    sealed class HintRow(Func<string> text, Func<bool>? isError = null) : Row
    {
        public readonly Func<string> Text = text;
        public readonly Func<bool>? IsError = isError;
    }

    /// <summary>Clickable row: navigation (› chevron), an action, or a destructive action (red).</summary>
    sealed class LinkRow(Func<string> label, Func<string>? detail, Action click, bool chevron = false, bool danger = false) : Row
    {
        public readonly Func<string> Label = label;
        public readonly Func<string>? Detail = detail;
        public readonly Action Click = click;
        public readonly bool Chevron = chevron;
        public readonly bool Danger = danger;
    }

    /// <summary>Whole number with − / + buttons.</summary>
    sealed class StepperRow(string label, int min, int max, Func<int> get, Action<int> set) : Row
    {
        public readonly string Label = label;
        public readonly int Min = min, Max = max;
        public readonly Func<int> Get = get;
        public readonly Action<int> Set = set;
    }

    /// <summary>Single-line text field (native EDIT child): label on the left, field on the right.</summary>
    sealed class EditRow(string label, Func<string> get, Action<string> changed) : Row
    {
        public readonly string Label = label;
        public readonly Func<string> Get = get;
        public readonly Action<string> Changed = changed;
        public HWND Edit;
    }

    /// <summary>Text field + Add button: type a program name, press Enter or Add.</summary>
    sealed class AddRow(Action<string> add) : Row
    {
        public readonly Action<string> Add = add;
        public HWND Edit;
    }

    /// <summary>Program names as removable chips, wrapped over as many lines as needed.</summary>
    sealed class ChipsRow(Func<List<string>> get, Action<string> remove) : Row
    {
        public readonly Func<List<string>> Get = get;
        public readonly Action<string> Remove = remove;
        public readonly List<(RECT Box, RECT RemoveBox, string App)> Chips = [];
    }

    #endregion

    static bool s_classRegistered;
    /// <summary>The open flyout, for <see cref="PreTranslate"/> (at most one exists).</summary>
    static SettingsWindow? s_open;

    readonly PanelHost _host;
    readonly PanelWindow _panel;
    readonly HINSTANCE _hInstance;
    readonly List<Row> _rows = [];
    /// <summary>null: the main page; a <see cref="GroupSettings"/> or <see cref="WindowName"/>: its page.</summary>
    object? _page;
    HWND _hwnd;
    uint _dpi;
    HFONT _font, _titleFont, _smallFont;
    HBRUSH _editBrush;
    RECT _closeRect;
    bool _closeHover;
    Row? _hoverRow;
    SliderRow? _dragging;
    /// <summary>The last portable-mode switch couldn't write its file — the status line says so.</summary>
    bool _portableFailed;
    // Where the flyout opened: x and the bottom edge stay fixed until it closes
    int _x, _bottom, _width;
    // Scrolling when the rows don't fit the screen: offset, full content height, window height
    int _scroll, _contentHeight, _viewHeight;

    /// <summary>The panel this flyout belongs to (its display's settings are shown).</summary>
    public PanelWindow Panel => _panel;

    public SettingsWindow(PanelHost host, PanelWindow panel, HINSTANCE hInstance, object? page = null)
    {
        _host = host;
        _panel = panel;
        _hInstance = hInstance;
        _page = page;
        EnsureClass(hInstance);

        // Owned by the panel: Windows keeps an owned window above its owner, so the panel
        // re-asserting topmost (after a resize, on shell notifications) can't cover the flyout.
        _hwnd = PInvoke.CreateWindowEx(
            WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_TOPMOST,
            ClassName, Strings.SettingsTitle, WINDOW_STYLE.WS_POPUP | WINDOW_STYLE.WS_CLIPCHILDREN,
            0, 0, 0, 0, panel.Handle, default, hInstance, WindowRef.Pin(this));
        if (_hwnd == default)
            return;
        s_open = this;

        int round = 2; // DWMWCP_ROUND: rounded corners on Windows 11; ignored on Windows 10
        PInvoke.DwmSetWindowAttribute(_hwnd, DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE, &round, sizeof(int));

        SetDpi(_panel.SystemDpi);
        _editBrush = PInvoke.CreateSolidBrush(EditFill);
        BuildPage();
        Place();
        PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_SHOW);
        PInvoke.SetForegroundWindow(_hwnd);
        if (page is WindowName)
            FocusFirstEdit(); // renaming: type the new name straight away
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
                style = WNDCLASS_STYLES.CS_DROPSHADOW,
                lpfnWndProc = &StaticWndProc,
                hInstance = hInstance,
                hCursor = PInvoke.LoadCursor(default, PInvoke.IDC_ARROW),
                lpszClassName = className,
            };
            PInvoke.RegisterClassEx(&wc);
        }
        s_classRegistered = true;
    }

    /// <summary>Destroy now (host-initiated: another flyout opens, the panel goes away, exit).</summary>
    public void Close()
    {
        if (_hwnd != default)
            DestroyAndReturnFocus();
    }

    /// <summary>
    /// If the flyout had focus (closed with Esc, ✕ or the cog), hand focus back to the window
    /// that had it before — otherwise Windows would give it to the panel that owns the flyout.
    /// Closing because another window was clicked leaves focus where the user put it.
    /// </summary>
    void DestroyAndReturnFocus()
    {
        bool hadFocus = PInvoke.GetForegroundWindow() == _hwnd;
        PInvoke.DestroyWindow(_hwnd);
        if (hadFocus)
            _host.RestoreFocus();
    }

    /// <summary>Close from inside our own message handling — don't destroy mid-message.</summary>
    void PostClose()
    {
        if (_hwnd != default)
            PInvoke.PostMessage(_hwnd, PInvoke.WM_CLOSE, default, default);
    }

    /// <summary>A setting changed elsewhere (footer button, panel menu) — redraw to match.</summary>
    public void Refresh()
    {
        if (_hwnd != default)
            PInvoke.InvalidateRect(_hwnd, null, false);
    }

    #region Pages

    void BuildPage()
    {
        foreach (var row in _rows)
        {
            if (row is EditRow { Edit: var e } && e != default)
                PInvoke.DestroyWindow(e);
            if (row is AddRow { Edit: var a } && a != default)
                PInvoke.DestroyWindow(a);
        }
        _rows.Clear();
        _hoverRow = null;
        _dragging = null;

        if (_page is GroupSettings group)
            BuildGroupRows(group);
        else if (_page is WindowName rule)
            BuildWindowNameRows(rule);
        else
            BuildMainRows();

        foreach (var row in _rows)
        {
            if (row is EditRow edit)
                edit.Edit = CreateEdit(edit.Get());
            else if (row is AddRow add)
                add.Edit = CreateEdit("");
        }
    }

    void ShowPage(object? page, bool focusName = false)
    {
        _page = page;
        _scroll = 0;
        BuildPage();
        Relayout();
        if (focusName)
            FocusFirstEdit();
    }

    /// <summary>Put the caret in the page's first text field, its text selected.</summary>
    void FocusFirstEdit()
    {
        foreach (var row in _rows)
        {
            if (row is EditRow edit && edit.Edit != default)
            {
                PInvoke.SetFocus(edit.Edit);
                PInvoke.SendMessage(edit.Edit, EmSetSel, default, new LPARAM(-1)); // select all
                break;
            }
        }
    }

    void BuildMainRows()
    {
        var mon = _panel.MonitorSettings;
        var settings = _host.Settings;

        _rows.Add(new SectionRow(Strings.ThisDisplay));
        _rows.Add(new ChoiceRow(Strings.DockSide, [Strings.Left, Strings.Right],
            () => mon.Edge == DockEdge.Left ? 0 : 1,
            i => _panel.SetEdge(i == 0 ? DockEdge.Left : DockEdge.Right)));
        _rows.Add(new SliderRow(Strings.PanelWidth, Settings.MinWidthPercent, Settings.MaxWidthPercent, 1,
            () => mon.WidthPercent, _panel.PreviewWidth, _panel.CommitWidth, Percent));

        _rows.Add(new SectionRow(Strings.AllDisplays));
        _rows.Add(new SliderRow(Strings.Scale, Settings.MinUiScale, Settings.MaxUiScale, 0.05,
            () => settings.UiScale, _host.SetUiScale, _host.Save, v => Percent(v * 100)));
        _rows.Add(new ToggleRow(Strings.ExpandByDefault, () => settings.ExpandByDefault, _host.SetExpandByDefault));
        _rows.Add(new ToggleRow(Strings.HoverMagnifier, () => settings.HoverMagnifier, _host.SetHoverMagnifier));
        _rows.Add(new SliderRow(Strings.MagnifierDelay, Settings.MinMagnifierDelayMs, Settings.MaxMagnifierDelayMs, 100,
            () => settings.HoverMagnifierDelayMs, v => _host.SetMagnifierDelay((int)Math.Round(v)), _host.Save,
            v => (int)Math.Round(v) + " ms"));
        _rows.Add(new ToggleRow(Strings.ScreenShareProtection, () => settings.ScreenShareProtection,
            _host.SetScreenShareProtection));
        _rows.Add(new ToggleRow(Strings.ShowClock, () => settings.ShowClock, _host.SetShowClock));
        _rows.Add(new ToggleRow(Strings.Autostart, Autostart.IsEnabled, _ => Autostart.Toggle()));
        _rows.Add(new ToggleRow(Strings.PortableMode, () => Settings.IsPortable,
            on => _portableFailed = !_host.SetPortable(on)));
        _rows.Add(new HintRow(
            () => _portableFailed ? Strings.PortableFailed : Settings.IsPortable ? Strings.PortableOn : Strings.PortableOff,
            () => _portableFailed));

        _rows.Add(new SectionRow(Strings.GroupsSection));
        _rows.Add(new ToggleRow(Strings.GroupSimilar, () => settings.Grouping, _host.SetGrouping));
        foreach (var group in settings.Groups)
        {
            if (group.IsUngrouped)
                continue;
            var g = group;
            _rows.Add(new LinkRow(() => Strings.GroupName(g), () => Strings.GroupSummary(g),
                () => ShowPage(g), chevron: true));
        }
        _rows.Add(new LinkRow(() => Strings.AddGroup, null, () => ShowPage(_host.AddGroup(), focusName: true)));

        if (settings.WindowNames.Count > 0)
        {
            _rows.Add(new SectionRow(Strings.WindowNamesSection));
            foreach (var rule in settings.WindowNames)
            {
                var r = rule;
                _rows.Add(new LinkRow(() => r.Name.Length > 0 ? r.Name : r.TitleContains,
                    () => Strings.WindowNameSummary(r), () => ShowPage(r), chevron: true));
            }
        }

        _rows.Add(new HintRow(() => Strings.SettingsHint));
    }

    /// <summary>A window name: what to show, and which windows of the program it applies to.</summary>
    void BuildWindowNameRows(WindowName rule)
    {
        _rows.Add(new LinkRow(() => Strings.BackToSettings, null, () => ShowPage(null)));
        _rows.Add(new EditRow(Strings.GroupNameLabel, () => rule.Name, text =>
        {
            rule.Name = text.Trim();
            _host.WindowNamesChanged();
        }));
        _rows.Add(new EditRow(Strings.TitleContains, () => rule.TitleContains, text =>
        {
            rule.TitleContains = text.Trim();
            _host.WindowNamesChanged();
        }));
        _rows.Add(new HintRow(() => Strings.WindowNameHint(rule.App)));
        _rows.Add(new LinkRow(() => Strings.RemoveName, null, () =>
        {
            _host.RemoveWindowName(rule);
            ShowPage(null);
        }, danger: true));
    }

    void BuildGroupRows(GroupSettings group)
    {
        _rows.Add(new LinkRow(() => Strings.BackToSettings, null, () => ShowPage(null)));
        _rows.Add(new EditRow(Strings.GroupNameLabel, () => group.Name, text =>
        {
            group.Name = text;
            _host.GroupsChanged();
        }));
        _rows.Add(new StepperRow(Strings.MinWindows, GroupSettings.MinMinWindows, GroupSettings.MaxMinWindows,
            () => group.MinWindows, v =>
            {
                group.MinWindows = v;
                _host.GroupsChanged();
            }));

        _rows.Add(new SectionRow(Strings.Programs));
        _rows.Add(new ChipsRow(() => group.Apps, app =>
        {
            group.Apps.Remove(app);
            _host.GroupsChanged();
        }));
        _rows.Add(new AddRow(text => AddProgram(group, text)));
        _rows.Add(new LinkRow(() => Strings.AddFromOpen, null, () => PickOpenProgram(group)));
        _rows.Add(new LinkRow(() => Strings.DeleteGroup, null, () =>
        {
            _host.DeleteGroup(group);
            ShowPage(null);
        }, danger: true));

        _rows.Add(new HintRow(() => Strings.GroupHint));
    }

    void AddProgram(GroupSettings group, string text)
    {
        string app = GroupSettings.NormalizeApp(text);
        if (app.Length == 0 || group.Matches(app))
            return;
        group.Apps.Add(app);
        _host.GroupsChanged();
        Relayout(); // the chips may need another line
    }

    /// <summary>Menu of programs that have windows open right now and aren't in the group yet.</summary>
    void PickOpenProgram(GroupSettings group)
    {
        var names = new List<string>();
        foreach (var item in _host.Tracker.Items)
        {
            string exe = item.ExeName;
            if (exe.Length == 0 || group.Matches(exe))
                continue;
            bool duplicate = false;
            foreach (var name in names)
            {
                if (string.Equals(name, exe, StringComparison.OrdinalIgnoreCase))
                {
                    duplicate = true;
                    break;
                }
            }
            if (!duplicate)
                names.Add(exe);
        }
        names.Sort(StringComparer.OrdinalIgnoreCase);

        var menu = PInvoke.CreatePopupMenu();
        if (menu == default)
            return;
        try
        {
            if (names.Count == 0)
                PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING | MENU_ITEM_FLAGS.MF_GRAYED, 0, Strings.NoOtherPrograms);
            for (int i = 0; i < names.Count; i++)
                PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, (nuint)(i + 1), names[i]);

            PInvoke.GetCursorPos(out System.Drawing.Point pt);
            var cmd = PInvoke.TrackPopupMenu(menu, TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD, pt.X, pt.Y, _hwnd, null);
            PInvoke.PostMessage(_hwnd, 0 /* WM_NULL */, default, default);
            int index = (int)cmd.Value - 1;
            if (index >= 0 && index < names.Count)
                AddProgram(group, names[index]);
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
        }
    }

    static string Percent(double value) => (int)Math.Round(value) + "%";

    #endregion

    #region Placement & layout

    /// <summary>First placement: next to the panel's inner edge, bottom-aligned by the cog.</summary>
    void Place()
    {
        _width = S(WidthLogical);
        int height = LayoutRows(_width);
        var monitor = _panel.Display.Rect;
        int gap = S(GapToPanelLogical);
        if (_panel.TryGetScreenRect(out RECT panelRect))
        {
            _x = _panel.MonitorSettings.Edge == DockEdge.Right
                ? panelRect.left - _width - gap
                : panelRect.right + gap;
            // Above the footer, not down in an auto-hide taskbar's slot
            _bottom = panelRect.bottom - _panel.BottomInset - gap;
        }
        else
        {
            _x = monitor.left;
            _bottom = monitor.bottom;
        }
        _x = Math.Clamp(_x, monitor.left, Math.Max(monitor.left, monitor.right - _width));
        Apply(height);
    }

    /// <summary>
    /// Re-layout in place — the flyout never follows the panel. Only the height may change
    /// (another page, more chips); it grows upward from the same bottom edge. Also lifts the
    /// flyout back above the panel, which re-asserts its own topmost position when it resizes.
    /// </summary>
    void Relayout()
    {
        if (_hwnd != default)
            Apply(LayoutRows(_width));
    }

    /// <summary>
    /// Size the window for <paramref name="contentHeight"/>, capped to the room between the
    /// work area's top and the anchored bottom edge. Whatever doesn't fit scrolls (mouse
    /// wheel) beneath the fixed title bar — on a small or scaled screen every row stays reachable.
    /// </summary>
    void Apply(int contentHeight)
    {
        int top = WorkAreaTop();
        int available = Math.Max(S(200), _bottom - top);
#if DEBUG
        // Dev aid: simulate a small screen (e.g. MONTAB_TEST_SETTINGS_HEIGHT=500) to try scrolling
        if (int.TryParse(Environment.GetEnvironmentVariable("MONTAB_TEST_SETTINGS_HEIGHT"), out int testHeight) && testHeight > 0)
            available = Math.Min(available, testHeight);
#endif
        int height = Math.Min(contentHeight, available);
        _contentHeight = contentHeight;
        _viewHeight = height;

        int maxScroll = Math.Max(0, contentHeight - height);
        if (_scroll > maxScroll)
        {
            _scroll = maxScroll;
            LayoutRows(_width); // rows were placed for the old offset
        }

        int y = Math.Max(top, _bottom - height);
        PInvoke.SetWindowPos(_hwnd, TopmostAnchor, _x, y, _width, height, SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
        PositionEdits();
        PInvoke.InvalidateRect(_hwnd, null, false);
    }

    int WorkAreaTop()
    {
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        return PInvoke.GetMonitorInfo(_panel.Display.Handle, ref mi) ? mi.rcWork.top : _panel.Display.Rect.top;
    }

    /// <summary>Scroll the rows (mouse wheel); the title bar stays put.</summary>
    void ScrollBy(int delta)
    {
        int maxScroll = Math.Max(0, _contentHeight - _viewHeight);
        int next = Math.Clamp(_scroll + delta, 0, maxScroll);
        if (next == _scroll)
            return;
        _scroll = next;
        _hoverRow = null;
        LayoutRows(_width);
        PositionEdits();
        PInvoke.InvalidateRect(_hwnd, null, false);
    }

    int S(int logical) => LayoutEngine.Scale(logical, _dpi);

    void SetDpi(uint dpi)
    {
        _dpi = dpi;
        DeleteFonts();
        _font = MakeFont(13, 400);
        _titleFont = MakeFont(15, 600);
        _smallFont = MakeFont(12, 400);
    }

    HFONT MakeFont(int logicalPx, int weight) => PInvoke.CreateFont(
        -S(logicalPx), 0, 0, 0, weight, 0, 0, 0,
        FONT_CHARSET.DEFAULT_CHARSET,
        FONT_OUTPUT_PRECISION.OUT_DEFAULT_PRECIS,
        FONT_CLIP_PRECISION.CLIP_DEFAULT_PRECIS,
        FONT_QUALITY.CLEARTYPE_QUALITY,
        0, "Segoe UI");

    void DeleteFonts()
    {
        foreach (var font in (ReadOnlySpan<HFONT>)[_font, _titleFont, _smallFont])
        {
            if (font != default)
                PInvoke.DeleteObject((HGDIOBJ)font.Value);
        }
        _font = _titleFont = _smallFont = default;
    }

    /// <summary>
    /// Row rectangles for the given width, shifted up by the scroll offset; returns the full
    /// content height (title + every row), i.e. the window height if nothing had to scroll.
    /// </summary>
    int LayoutRows(int width)
    {
        int pad = S(PadLogical);
        int title = S(TitleLogical);
        _closeRect = new RECT { left = width - title, top = 0, right = width, bottom = title };

        int y = title - _scroll;
        foreach (var row in _rows)
        {
            int h = row switch
            {
                SectionRow => S(SectionLogical),
                SliderRow => S(SliderRowLogical),
                HintRow hint => MeasureText(hint.Text(), width - 2 * pad, wrap: true).Height + S(20),
                ChipsRow chips => LayoutChips(chips, pad, width - pad, y),
                _ => S(RowLogical),
            };
            row.Bounds = new RECT { left = pad, top = y, right = width - pad, bottom = y + h };
            y += h;
        }
        return y + _scroll;
    }

    /// <summary>Flow the chips left to right, wrapping; returns the row height.</summary>
    int LayoutChips(ChipsRow row, int left, int right, int top)
    {
        row.Chips.Clear();
        var apps = row.Get();
        if (apps.Count == 0)
            return S(30);

        int h = S(ChipHeightLogical), gap = S(6), inner = S(10), removeW = S(20);
        int x = left, y = top + S(4);
        foreach (var app in apps)
        {
            int textWidth = MeasureText(app, 10_000, wrap: false).Width;
            int w = Math.Min(inner + textWidth + removeW, right - left);
            if (x > left && x + w > right)
            {
                x = left;
                y += h + gap;
            }
            var box = new RECT { left = x, top = y, right = x + w, bottom = y + h };
            row.Chips.Add((box, box with { left = box.right - removeW }, app));
            x += w + gap;
        }
        return y + h + S(8) - top;
    }

    (int Width, int Height) MeasureText(string text, int width, bool wrap)
    {
        var dc = PInvoke.CreateCompatibleDC(default);
        var old = PInvoke.SelectObject(dc, (HGDIOBJ)_smallFont.Value);
        var r = new RECT { left = 0, top = 0, right = width, bottom = 0 };
        var flags = DRAW_TEXT_FORMAT.DT_CALCRECT | DRAW_TEXT_FORMAT.DT_NOPREFIX |
                    (wrap ? DRAW_TEXT_FORMAT.DT_WORDBREAK : DRAW_TEXT_FORMAT.DT_SINGLELINE);
        fixed (char* p = text)
            PInvoke.DrawText(dc, p, text.Length, &r, flags);
        PInvoke.SelectObject(dc, old);
        PInvoke.DeleteDC(dc);
        return (r.right - r.left, r.bottom - r.top);
    }

    #endregion

    #region Text fields

    HWND CreateEdit(string text)
    {
        var edit = PInvoke.CreateWindowEx(0, "EDIT", text,
            WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE | (WINDOW_STYLE)EsAutoHScroll,
            0, 0, 0, 0, _hwnd, default, _hInstance, null);
        if (edit != default)
            PInvoke.SendMessage(edit, PInvoke.WM_SETFONT, new WPARAM((nuint)(nint)_font.Value), new LPARAM(1));
        return edit;
    }

    void PositionEdits()
    {
        foreach (var row in _rows)
        {
            (HWND edit, RECT field) = row switch
            {
                EditRow e => (e.Edit, EditFieldRect(e)),
                AddRow a => (a.Edit, AddFieldRect(a)),
                _ => (default, default),
            };
            if (edit == default)
                continue;
            var inner = EditInside(field);
            // A text field is a real child window: it would draw over the title bar when
            // scrolled beneath it, so hide it unless it is fully inside the rows area
            bool visible = inner.top >= S(TitleLogical) && inner.bottom <= _viewHeight;
            PInvoke.SetWindowPos(edit, default, inner.left, inner.top, inner.right - inner.left, inner.bottom - inner.top,
                SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                (visible ? SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW : SET_WINDOW_POS_FLAGS.SWP_HIDEWINDOW));
        }
    }

    static string GetText(HWND edit)
    {
        int length = PInvoke.GetWindowTextLength(edit);
        if (length <= 0)
            return "";
        var buffer = new char[length + 1];
        fixed (char* p = buffer)
        {
            int copied = PInvoke.GetWindowText(edit, p, buffer.Length);
            return new string(p, 0, Math.Max(0, copied));
        }
    }

    void Submit(AddRow add)
    {
        string text = GetText(add.Edit);
        add.Add(text);
        PInvoke.SetWindowText(add.Edit, "");
    }

    /// <summary>
    /// Called from the message loop before TranslateMessage: Enter and Esc inside our text
    /// fields (an EDIT control would otherwise just beep or ignore them).
    /// </summary>
    public static bool PreTranslate(in MSG msg)
    {
        if (msg.message != PInvoke.WM_KEYDOWN || s_open is not { } open || open._hwnd == default)
            return false;
        return open.OnKey(msg.hwnd, msg.wParam.Value);
    }

    bool OnKey(HWND target, nuint key)
    {
        Row? owner = null;
        foreach (var row in _rows)
        {
            if ((row is EditRow e && e.Edit == target) || (row is AddRow a && a.Edit == target))
            {
                owner = row;
                break;
            }
        }
        if (owner is null && target != _hwnd)
            return false;

        if (key == VkEscape)
        {
            PostClose();
            return true;
        }
        if (key == VkReturn)
        {
            if (owner is AddRow add)
                Submit(add);
            else if (owner is EditRow)
                PInvoke.SetFocus(_hwnd); // done editing the name
            return true;
        }
        return false;
    }

    #endregion

    #region Geometry

    static bool Inside(RECT r, int x, int y) => x >= r.left && x < r.right && y >= r.top && y < r.bottom;

    RECT CenteredIn(Row row, int left, int right, int height)
    {
        int top = (row.Bounds.top + row.Bounds.bottom - height) / 2;
        return new RECT { left = left, top = top, right = right, bottom = top + height };
    }

    RECT SwitchRect(Row row)
        => CenteredIn(row, row.Bounds.right - S(SwitchWidthLogical), row.Bounds.right, S(SwitchHeightLogical));

    RECT SegmentRect(ChoiceRow row, int index)
    {
        int w = S(SegmentWidthLogical), gap = S(4);
        int count = row.Options.Length;
        int left = row.Bounds.right - count * w - (count - 1) * gap + index * (w + gap);
        return CenteredIn(row, left, left + w, S(SegmentHeightLogical));
    }

    (RECT Minus, RECT Value, RECT Plus) StepperRects(StepperRow row)
    {
        int b = S(StepButtonLogical), v = S(StepValueLogical);
        var plus = CenteredIn(row, row.Bounds.right - b, row.Bounds.right, b);
        var value = CenteredIn(row, plus.left - v, plus.left, b);
        var minus = CenteredIn(row, value.left - b, value.left, b);
        return (minus, value, plus);
    }

    RECT EditFieldRect(EditRow row)
        => CenteredIn(row, row.Bounds.left + S(LabelColumnLogical), row.Bounds.right, S(FieldHeightLogical));

    RECT AddFieldRect(AddRow row)
        => CenteredIn(row, row.Bounds.left, row.Bounds.right - S(AddButtonWidthLogical) - S(8), S(FieldHeightLogical));

    RECT AddButtonRect(AddRow row)
        => CenteredIn(row, row.Bounds.right - S(AddButtonWidthLogical), row.Bounds.right, S(FieldHeightLogical));

    /// <summary>The EDIT control inside a drawn field: inset, vertically centred.</summary>
    RECT EditInside(RECT field)
    {
        int h = S(EditHeightLogical);
        int top = (field.top + field.bottom - h) / 2;
        return new RECT { left = field.left + S(8), top = top, right = field.right - S(8), bottom = top + h };
    }

    /// <summary>Horizontal travel of the knob centre and the track's vertical centre.</summary>
    (int Left, int Right, int CenterY) Track(SliderRow row)
    {
        int knob = S(KnobLogical);
        return (row.Bounds.left + knob / 2, row.Bounds.right - knob / 2, row.Bounds.bottom - S(16));
    }

    #endregion

    #region Messages

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static LRESULT StaticWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (msg == PInvoke.WM_NCCREATE)
                WindowRef.Bind(hwnd, lParam);

            var self = WindowRef.Get(hwnd) as SettingsWindow;
            var result = self?.HandleMessage(hwnd, msg, wParam, lParam)
                ?? PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);

            if (msg == PInvoke.WM_NCDESTROY)
                WindowRef.Release(hwnd);
            return result;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Settings WndProc exception: {ex}");
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }
    }

    LRESULT HandleMessage(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        int x = (short)(lParam.Value & 0xFFFF);
        int y = (short)((lParam.Value >> 16) & 0xFFFF);

        switch (msg)
        {
            case PInvoke.WM_NCCREATE:
                _hwnd = hwnd;
                break;

            case PInvoke.WM_PAINT:
                Paint();
                return new LRESULT(0);

            case PInvoke.WM_ERASEBKGND:
                return new LRESULT(1);

            case PInvoke.WM_LBUTTONDOWN:
                OnPress(x, y);
                return new LRESULT(0);

            case PInvoke.WM_MOUSEMOVE:
                OnMove(x, y);
                return new LRESULT(0);

            case PInvoke.WM_LBUTTONUP:
                if (_dragging is not null)
                    PInvoke.ReleaseCapture(); // commit happens in WM_CAPTURECHANGED
                return new LRESULT(0);

            case PInvoke.WM_CAPTURECHANGED:
                // Also covers an aborted drag: the last live value gets saved either way
                if (_dragging is { } slider)
                {
                    _dragging = null;
                    slider.Commit();
                    Relayout(); // stays in place; just back on top of the resized panel
                }
                return new LRESULT(0);

            case PInvoke.WM_MOUSELEAVE:
                if (_closeHover || _hoverRow is not null)
                {
                    _closeHover = false;
                    _hoverRow = null;
                    PInvoke.InvalidateRect(hwnd, null, false);
                }
                return new LRESULT(0);

            case PInvoke.WM_COMMAND:
                // A text field changed: the group name updates live
                if (((wParam.Value >> 16) & 0xFFFF) == EnChange)
                {
                    var source = new HWND((nint)lParam.Value);
                    foreach (var row in _rows)
                    {
                        if (row is EditRow edit && edit.Edit == source)
                        {
                            edit.Changed(GetText(source));
                            PInvoke.InvalidateRect(hwnd, null, false); // title shows the name
                            break;
                        }
                    }
                }
                return new LRESULT(0);

            case PInvoke.WM_CTLCOLOREDIT:
            {
                // Dark text fields
                var dc = new HDC((nint)wParam.Value);
                PInvoke.SetTextColor(dc, TextColor);
                PInvoke.SetBkColor(dc, EditFill);
                return new LRESULT((nint)_editBrush.Value);
            }

            case PInvoke.WM_MOUSEWHEEL:
            {
                int delta = (short)((wParam.Value >> 16) & 0xFFFF);
                ScrollBy(-delta * S(48) / 120);
                return new LRESULT(0);
            }

            case PInvoke.WM_KEYDOWN:
                if (wParam.Value == VkEscape)
                {
                    PostClose();
                    return new LRESULT(0);
                }
                break;

            case PInvoke.WM_ACTIVATE:
                // Flyout behaviour: clicking anywhere else closes it
                if ((wParam.Value & 0xFFFF) == 0 /* WA_INACTIVE */)
                    PostClose();
                break;

            case PInvoke.WM_CLOSE:
                DestroyAndReturnFocus();
                return new LRESULT(0);

            case PInvoke.WM_DESTROY:
                DeleteFonts();
                if (_editBrush != default)
                    PInvoke.DeleteObject((HGDIOBJ)_editBrush.Value);
                _editBrush = default;
                _hwnd = default;
                if (s_open == this)
                    s_open = null;
                _host.OnSettingsClosed(this);
                return new LRESULT(0);
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    void OnPress(int x, int y)
    {
        if (Inside(_closeRect, x, y))
        {
            PostClose();
            return;
        }
        if (y < S(TitleLogical))
            return; // rows scrolled beneath the title bar can't be clicked through it

        Row? hit = null;
        foreach (var row in _rows)
        {
            if (Inside(row.Bounds, x, y))
            {
                hit = row;
                break;
            }
        }

        switch (hit)
        {
            case ToggleRow toggle:
                // The whole row is the switch — a bigger target than the pill
                toggle.Set(!toggle.Get());
                break;

            case ChoiceRow choice:
                for (int i = 0; i < choice.Options.Length; i++)
                {
                    if (Inside(SegmentRect(choice, i), x, y) && choice.Get() != i)
                        choice.Set(i);
                }
                break;

            case SliderRow slider:
                _dragging = slider;
                PInvoke.SetCapture(_hwnd);
                SlideTo(slider, x);
                PInvoke.InvalidateRect(_hwnd, null, false);
                return;

            case LinkRow link:
                link.Click(); // may switch the page — nothing below touches the old rows
                break;

            case StepperRow stepper:
            {
                var (minus, _, plus) = StepperRects(stepper);
                int value = stepper.Get();
                if (Inside(minus, x, y) && value > stepper.Min)
                    stepper.Set(value - 1);
                else if (Inside(plus, x, y) && value < stepper.Max)
                    stepper.Set(value + 1);
                break;
            }

            case ChipsRow chips:
                foreach (var chip in chips.Chips)
                {
                    if (Inside(chip.RemoveBox, x, y))
                    {
                        chips.Remove(chip.App);
                        break;
                    }
                }
                break;

            case AddRow add:
                if (Inside(AddButtonRect(add), x, y))
                    Submit(add);
                else
                    PInvoke.SetFocus(add.Edit);
                break;

            case EditRow edit:
                PInvoke.SetFocus(edit.Edit);
                break;

            default:
                return;
        }

        Relayout(); // same place; height may change; stays above the panel
    }

    void OnMove(int x, int y)
    {
        if (_dragging is { } slider)
        {
            SlideTo(slider, x);
            return;
        }

        bool closeHover = Inside(_closeRect, x, y);
        Row? hoverRow = null;
        foreach (var row in _rows)
        {
            if (row is LinkRow && y >= S(TitleLogical) && Inside(row.Bounds, x, y))
            {
                hoverRow = row;
                break;
            }
        }
        if (closeHover != _closeHover || hoverRow != _hoverRow)
        {
            _closeHover = closeHover;
            _hoverRow = hoverRow;
            PInvoke.InvalidateRect(_hwnd, null, false);
        }

        var tme = new TRACKMOUSEEVENT
        {
            cbSize = (uint)sizeof(TRACKMOUSEEVENT),
            dwFlags = TRACKMOUSEEVENT_FLAGS.TME_LEAVE,
            hwndTrack = _hwnd,
        };
        PInvoke.TrackMouseEvent(ref tme);
    }

    void SlideTo(SliderRow slider, int x)
    {
        var (left, right, _) = Track(slider);
        double fraction = right > left ? (x - left) / (double)(right - left) : 0;
        double value = slider.ValueAt(Math.Clamp(fraction, 0, 1));
        if (Math.Abs(value - slider.Get()) < 1e-9)
            return;
        slider.Change(value);
        PInvoke.InvalidateRect(_hwnd, null, false);
    }

    #endregion

    #region Painting

    void Paint()
    {
        HDC hdc = PInvoke.BeginPaint(_hwnd, out PAINTSTRUCT ps);
        try
        {
            PInvoke.GetClientRect(_hwnd, out RECT client);
            int width = client.right, height = client.bottom;
            if (width <= 0 || height <= 0)
                return;

            // Small window, painted rarely — a fresh backbuffer each time is fine
            var dc = PInvoke.CreateCompatibleDC(hdc);
            var bmp = PInvoke.CreateCompatibleBitmap(hdc, width, height);
            var oldBmp = PInvoke.SelectObject(dc, (HGDIOBJ)bmp.Value);
            PInvoke.SetBkMode(dc, BACKGROUND_MODE.TRANSPARENT);

            Fill(dc, client, Background);

            // Rows first: scrolled ones may reach under the title bar, which is painted over them
            bool firstSection = true;
            foreach (var row in _rows)
            {
                DrawRow(dc, row, firstSection);
                if (row is SectionRow)
                    firstSection = false;
            }

            int titleHeight = S(TitleLogical);
            Fill(dc, client with { bottom = titleHeight }, Background);
            if (_scroll > 0)
                Fill(dc, client with { top = titleHeight - 1, bottom = titleHeight }, BorderColor); // content runs under here

            int pad = S(PadLogical);
            var title = new RECT { left = pad, top = 0, right = _closeRect.left, bottom = _closeRect.bottom };
            string heading = _page switch
            {
                GroupSettings group => Strings.GroupName(group),
                WindowName => Strings.WindowNameTitle,
                _ => Strings.SettingsTitle,
            };
            Text(dc, heading, title, _titleFont, TextColor,
                DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER | DRAW_TEXT_FORMAT.DT_END_ELLIPSIS);
            if (_closeHover)
                Fill(dc, _closeRect, CloseHover);
            Text(dc, "✕", _closeRect, _font, _closeHover ? White : TextDim,
                DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER | DRAW_TEXT_FORMAT.DT_CENTER);

            // Thin scroll indicator along the right edge when the rows don't all fit
            int rowsView = _viewHeight - titleHeight, rowsContent = _contentHeight - titleHeight;
            if (rowsContent > rowsView && rowsView > 0)
            {
                int thumb = Math.Max(S(24), rowsView * rowsView / rowsContent);
                int thumbTop = titleHeight + (rowsView - thumb) * _scroll / (rowsContent - rowsView);
                var bar = new RECT { left = width - S(7), top = thumbTop + S(2), right = width - S(3), bottom = thumbTop + thumb - S(2) };
                Round(dc, bar, S(4), ControlEdge, ControlEdge);
            }

            Frame(dc, client, BorderColor);

            PInvoke.BitBlt(hdc, 0, 0, width, height, dc, 0, 0, ROP_CODE.SRCCOPY);
            PInvoke.SelectObject(dc, oldBmp);
            PInvoke.DeleteObject((HGDIOBJ)bmp.Value);
            PInvoke.DeleteDC(dc);
        }
        finally
        {
            PInvoke.EndPaint(_hwnd, in ps);
        }
    }

    void DrawRow(HDC dc, Row row, bool firstSection)
    {
        const DRAW_TEXT_FORMAT Line = DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER |
                                      DRAW_TEXT_FORMAT.DT_END_ELLIPSIS;
        const DRAW_TEXT_FORMAT Centered = DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER |
                                          DRAW_TEXT_FORMAT.DT_CENTER;
        var b = row.Bounds;

        switch (row)
        {
            case SectionRow section:
                if (!firstSection)
                    Fill(dc, b with { bottom = b.top + Math.Max(1, S(1)) }, BorderColor);
                Text(dc, section.Title, b with { top = b.top + S(10) }, _smallFont, TextDim, Line);
                break;

            case ToggleRow toggle:
            {
                bool on = toggle.Get();
                var pill = SwitchRect(toggle);
                Text(dc, toggle.Label, b with { right = pill.left - S(8) }, _font, TextColor, Line);
                int h = pill.bottom - pill.top;
                Round(dc, pill, h, on ? Accent : ControlFill, on ? Accent : ControlEdge);
                int inset = S(4);
                int knob = h - 2 * inset;
                int kx = on ? pill.right - inset - knob : pill.left + inset;
                var knobRect = new RECT { left = kx, top = pill.top + inset, right = kx + knob, bottom = pill.top + inset + knob };
                Round(dc, knobRect, knob, on ? White : KnobOff, on ? White : KnobOff);
                break;
            }

            case ChoiceRow choice:
            {
                int selected = choice.Get();
                var first = SegmentRect(choice, 0);
                Text(dc, choice.Label, b with { right = first.left - S(8) }, _font, TextColor, Line);
                for (int i = 0; i < choice.Options.Length; i++)
                {
                    var seg = SegmentRect(choice, i);
                    bool sel = i == selected;
                    Round(dc, seg, S(6), sel ? Accent : ControlFill, sel ? Accent : ControlEdge);
                    Text(dc, choice.Options[i], seg, _font, sel ? White : TextColor, Centered);
                }
                break;
            }

            case SliderRow slider:
            {
                double value = slider.Get();
                var line = b with { top = b.top + S(4), bottom = b.top + S(30) };
                Text(dc, slider.Label, line, _font, TextColor, Line);
                Text(dc, slider.Format(value), line, _font, TextDim, Line | DRAW_TEXT_FORMAT.DT_RIGHT);

                var (left, right, cy) = Track(slider);
                int th = S(TrackHeightLogical);
                int knobX = left + (int)Math.Round(slider.FractionOf(value) * (right - left));
                var track = new RECT { left = left, top = cy - th / 2, right = right, bottom = cy - th / 2 + th };
                Round(dc, track, th, ControlFill, ControlFill);
                if (knobX > left)
                    Round(dc, track with { right = knobX }, th, Accent, Accent);
                int k = S(KnobLogical);
                var knobRect = new RECT { left = knobX - k / 2, top = cy - k / 2, right = knobX - k / 2 + k, bottom = cy - k / 2 + k };
                Round(dc, knobRect, k, _dragging == slider ? Accent : White, Accent);
                break;
            }

            case LinkRow link:
            {
                if (_hoverRow == link)
                    Round(dc, b with { left = b.left - S(6), right = b.right + S(6) }, S(8), HoverFill, HoverFill);
                int reserve = link.Detail is not null ? S(120) : link.Chevron ? S(16) : 0;
                Text(dc, link.Label(), b with { right = b.right - reserve }, _font, link.Danger ? DangerText : TextColor, Line);
                if (link.Detail is { } detail)
                    Text(dc, detail(), b with { right = b.right - S(16) }, _smallFont, TextDim, Line | DRAW_TEXT_FORMAT.DT_RIGHT);
                if (link.Chevron)
                    Text(dc, "›", b, _font, TextDim, Line | DRAW_TEXT_FORMAT.DT_RIGHT);
                break;
            }

            case StepperRow stepper:
            {
                var (minus, valueRect, plus) = StepperRects(stepper);
                int value = stepper.Get();
                Text(dc, stepper.Label, b with { right = minus.left - S(8) }, _font, TextColor, Line);
                Round(dc, minus, S(6), ControlFill, ControlEdge);
                Text(dc, "−", minus, _font, value > stepper.Min ? TextColor : TextDim, Centered);
                Text(dc, value.ToString(), valueRect, _font, TextColor, Centered);
                Round(dc, plus, S(6), ControlFill, ControlEdge);
                Text(dc, "+", plus, _font, value < stepper.Max ? TextColor : TextDim, Centered);
                break;
            }

            case EditRow edit:
            {
                var field = EditFieldRect(edit);
                Text(dc, edit.Label, b with { right = field.left - S(8) }, _font, TextColor, Line);
                Round(dc, field, S(6), EditFill, ControlEdge);
                break;
            }

            case AddRow add:
            {
                Round(dc, AddFieldRect(add), S(6), EditFill, ControlEdge);
                var button = AddButtonRect(add);
                Round(dc, button, S(6), Accent, Accent);
                Text(dc, Strings.Add, button, _font, White, Centered);
                break;
            }

            case ChipsRow chips:
                if (chips.Chips.Count == 0)
                    Text(dc, Strings.NoPrograms, b, _smallFont, TextDim, Line);
                foreach (var (box, removeBox, app) in chips.Chips)
                {
                    Round(dc, box, box.bottom - box.top, ControlFill, ControlEdge);
                    Text(dc, app, box with { left = box.left + S(10), right = removeBox.left }, _smallFont, TextColor, Line);
                    Text(dc, "✕", removeBox with { right = removeBox.right - S(4) }, _smallFont, TextDim, Centered);
                }
                break;

            case HintRow hint:
                Text(dc, hint.Text(), b with { top = b.top + S(8) }, _smallFont,
                    hint.IsError?.Invoke() == true ? DangerText : TextDim, DRAW_TEXT_FORMAT.DT_WORDBREAK);
                break;
        }
    }

    static void Fill(HDC dc, RECT r, COLORREF color)
    {
        var brush = PInvoke.CreateSolidBrush(color);
        PInvoke.FillRect(dc, in r, brush);
        PInvoke.DeleteObject((HGDIOBJ)brush.Value);
    }

    static void Frame(HDC dc, RECT r, COLORREF color)
    {
        var brush = PInvoke.CreateSolidBrush(color);
        PInvoke.FrameRect(dc, in r, brush);
        PInvoke.DeleteObject((HGDIOBJ)brush.Value);
    }

    /// <summary>Filled rounded rectangle; radius = height gives a pill, on a square a circle.</summary>
    static void Round(HDC dc, RECT r, int radius, COLORREF fill, COLORREF edge)
    {
        var brush = PInvoke.CreateSolidBrush(fill);
        var pen = PInvoke.CreatePen(PEN_STYLE.PS_SOLID, 1, edge);
        var oldBrush = PInvoke.SelectObject(dc, (HGDIOBJ)brush.Value);
        var oldPen = PInvoke.SelectObject(dc, (HGDIOBJ)pen.Value);
        PInvoke.RoundRect(dc, r.left, r.top, r.right, r.bottom, radius, radius);
        PInvoke.SelectObject(dc, oldBrush);
        PInvoke.SelectObject(dc, oldPen);
        PInvoke.DeleteObject((HGDIOBJ)brush.Value);
        PInvoke.DeleteObject((HGDIOBJ)pen.Value);
    }

    static void Text(HDC dc, string text, RECT r, HFONT font, COLORREF color, DRAW_TEXT_FORMAT format)
    {
        PInvoke.SelectObject(dc, (HGDIOBJ)font.Value);
        PInvoke.SetTextColor(dc, color);
        fixed (char* p = text)
            PInvoke.DrawText(dc, p, text.Length, &r, format | DRAW_TEXT_FORMAT.DT_NOPREFIX);
    }

    #endregion
}

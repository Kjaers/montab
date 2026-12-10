using System.Text;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Montab.Config;

internal enum DockEdge
{
    Left,
    Right,
}

/// <summary>The panel of one display: side, width, whether to show it at all.</summary>
internal sealed class MonitorSettings
{
    /// <summary>Device name from MONITORINFOEXW (\\.\DISPLAY1): the settings key.</summary>
    public string Device { get; set; } = "";

    public DockEdge Edge { get; set; } = DockEdge.Right;
    public double WidthPercent { get; set; } = Settings.DefaultWidthPercent;
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// A group of programs shown together under one collapsible header, e.g. "Text Editors"
/// = sublime_text + notepad++. Its position in <see cref="Settings.Groups"/> is its priority.
/// </summary>
internal sealed class GroupSettings
{
    public const int MinMinWindows = 1;
    public const int MaxMinWindows = 20;

    public string Name { get; set; } = "";

    /// <summary>Program names: exe file name without ".exe", matched case-insensitively.</summary>
    public List<string> Apps { get; set; } = [];

    /// <summary>How many of its windows must be open on a display before they form a group there.</summary>
    public int MinWindows { get; set; } = 2;

    public bool Collapsed { get; set; }

    /// <summary>The catch-all for windows that end up in no group. Exactly one exists; it has no apps.</summary>
    public bool IsUngrouped { get; set; }

    public bool Matches(string exeName)
    {
        if (exeName.Length == 0)
            return false;
        foreach (var app in Apps)
        {
            if (string.Equals(app, exeName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public bool Contains(string app) => Matches(NormalizeApp(app));

    /// <summary>"C:\Tools\Notepad++.EXE" or "notepad++.exe" → "Notepad++" (what windows are matched by).</summary>
    public static string NormalizeApp(string app)
    {
        app = app.Trim();
        int slash = app.LastIndexOfAny(['\\', '/']);
        if (slash >= 0)
            app = app[(slash + 1)..];
        if (app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            app = app[..^4];
        return app.Trim();
    }
}

/// <summary>
/// A name the user gave a window (Shift+right-click a row → Rename…). It belongs to that
/// window: its handle, process id and the process's start time together pick it out, and
/// they survive a montab restart, though not the window closing. A File Explorer window also
/// carries the folder its active tab shows (updated as it navigates), so the name comes back
/// when Explorer reopens that folder, e.g. after Windows restarts.
/// </summary>
internal sealed class WindowName
{
    public string Name { get; set; } = "";
    public long Hwnd { get; set; }
    public uint ProcessId { get; set; }
    /// <summary>The process's creation time (FILETIME); a reused process id won't match it.</summary>
    public long ProcessStart { get; set; }
    /// <summary>File Explorer only: the shell's parsing name of the folder shown; empty otherwise.</summary>
    public string Folder { get; set; } = "";
}

internal sealed class Settings
{
    public const double DefaultWidthPercent = 10;
    public const double MinWidthPercent = 3;
    // Up to half the screen: on portrait displays a wide panel is genuinely used
    public const double MaxWidthPercent = 50;

    /// <summary>Panels per display; a display's entry is created when it first appears.</summary>
    public List<MonitorSettings> Monitors { get; set; } = [];

    // Fields of the single panel (versions before multi-monitor): read from an old
    // settings file and used as defaults for new displays.
    public DockEdge Edge { get; set; } = DockEdge.Right;
    public double WidthPercent { get; set; } = DefaultWidthPercent;

    public const double MinUiScale = 0.75;
    public const double MaxUiScale = 2.0;

    /// <summary>
    /// New windows start as live previews. Off (the default): every window starts as a
    /// compact row with icon and title, like a vertical taskbar; right-click expands it.
    /// </summary>
    public bool ExpandByDefault { get; set; }

    /// <summary>Size of everything in the panels (rows, text, previews), 0.75–2.0.</summary>
    public double UiScale { get; set; } = 1.0;

    /// <summary>Hovering over a preview for a moment zooms it ×5.</summary>
    public bool HoverMagnifier { get; set; } = true;

    public const int MinMagnifierDelayMs = 100;
    public const int MaxMagnifierDelayMs = 3000;

    /// <summary>How long the pointer must rest on a preview before the magnifier kicks in.</summary>
    public int HoverMagnifierDelayMs { get; set; } = 700;

    /// <summary>Window titles are blurred unless the pointer is over that row — for screen sharing.</summary>
    public bool ScreenShareProtection { get; set; }

    /// <summary>Date and time in the empty strip an auto-hide taskbar leaves below the panel.</summary>
    public bool ShowClock { get; set; } = true;

    /// <summary>
    /// Keep the Windows taskbar hidden (no sliding in over windows); Start is in montab's
    /// footer. It is set to auto-hide so it reserves no screen space while hidden.
    /// </summary>
    public bool HideTaskbar { get; set; }

    /// <summary>montab switched the taskbar to auto-hide for <see cref="HideTaskbar"/>, so it switches it back.</summary>
    public bool TaskbarAutoHideByMontab { get; set; }

    /// <summary>Show windows in groups (by program) instead of one flat list.</summary>
    public bool Grouping { get; set; } = true;

    /// <summary>Groups in priority order (top of the panel first), including the one Ungrouped entry.</summary>
    public List<GroupSettings> Groups { get; set; } = DefaultGroups();

    /// <summary>Names given to windows (Shift+right-click a row → Rename…).</summary>
    public List<WindowName> WindowNames { get; set; } = [];

    public static List<GroupSettings> DefaultGroups() =>
    [
        new()
        {
            Name = "Terminals",
            Apps = ["WindowsTerminal", "wt", "cmd", "powershell", "pwsh", "conhost", "OpenConsole",
                    "wezterm-gui", "alacritty", "mintty", "ConEmu64", "Tabby", "Hyper", "Warp"],
        },
        new()
        {
            Name = "Code IDEs",
            Apps = ["Code", "Code - Insiders", "Cursor", "Windsurf", "devenv", "rider64", "idea64",
                    "pycharm64", "webstorm64", "clion64", "goland64", "Zed"],
        },
        new()
        {
            Name = "Text Editors",
            Apps = ["notepad", "notepad++", "sublime_text", "Notepads", "kate"],
        },
        new()
        {
            Name = "Browsers",
            Apps = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "Arc"],
        },
        new() { Name = "Ungrouped", IsUngrouped = true },
    ];

    /// <summary>Exactly one Ungrouped entry (appended last if missing) and sane thresholds.</summary>
    void NormalizeGroups()
    {
        bool seen = false;
        for (int i = 0; i < Groups.Count; i++)
        {
            var group = Groups[i];
            if (group.IsUngrouped)
            {
                if (seen)
                {
                    Groups.RemoveAt(i--);
                    continue;
                }
                seen = true;
                group.Apps.Clear();
            }
            group.MinWindows = Math.Clamp(group.MinWindows, GroupSettings.MinMinWindows, GroupSettings.MaxMinWindows);
        }
        if (!seen)
            Groups.Add(new GroupSettings { Name = "Ungrouped", IsUngrouped = true });
    }

    /// <summary>A display's settings; missing ones are created on the fly, modelled on the first panel.</summary>
    public MonitorSettings For(string device)
    {
        foreach (var mon in Monitors)
        {
            if (mon.Device == device)
                return mon;
        }

        // A new display inherits the geometry of an already configured panel, not a bare default
        var template = Monitors.Count > 0 ? Monitors[0] : null;
        var created = new MonitorSettings
        {
            Device = device,
            Edge = template?.Edge ?? Edge,
            WidthPercent = template?.WidthPercent ?? WidthPercent,
        };
        Monitors.Add(created);
        return created;
    }

    const string FolderName = "\\montab";
    const string FileName = "\\settings.json";

    /// <summary>Settings folder in %APPDATA%; null: the system didn't give the profile path.</summary>
    static unsafe string? Dir
    {
        get
        {
            Guid folder = PInvoke.FOLDERID_RoamingAppData;
            PWSTR path = default;
            string? dir = PInvoke.SHGetKnownFolderPath(&folder, 0, default, &path).Succeeded
                ? path.ToString() + FolderName
                : null;
            PInvoke.CoTaskMemFree(path);
            return dir;
        }
    }

    /// <summary>Portable-mode settings file: sits next to montab.exe and travels with it.</summary>
    const string PortableFileName = "montab.settings.json";

    /// <summary>
    /// Portable mode: settings are read from and saved to <c>montab.settings.json</c> next to
    /// montab.exe instead of %APPDATA%\montab. Decided at startup by whether that file exists,
    /// so copying the exe together with it carries the whole setup to another PC.
    /// </summary>
    public static bool IsPortable { get; private set; }

    /// <summary>Full path of the portable settings file; null if the exe path is unknown.</summary>
    static string? PortablePath
    {
        get
        {
            string? exe = Environment.ProcessPath;
            int slash = exe?.LastIndexOf('\\') ?? -1;
            return slash < 0 ? null : exe![..(slash + 1)] + PortableFileName;
        }
    }

    public static Settings Load()
    {
        // A portable file next to the exe wins over %APPDATA%
        char[]? text = PortablePath is { } portable ? TextFile.Read(portable) : null;
        IsPortable = text is not null;
        if (!IsPortable && Dir is { } dir)
            text = TextFile.Read(dir + FileName);

        if (text is not null)
        {
            try
            {
                var loaded = Parse(text);
                loaded.WidthPercent = Math.Clamp(loaded.WidthPercent, MinWidthPercent, MaxWidthPercent);
                loaded.UiScale = Math.Clamp(loaded.UiScale, MinUiScale, MaxUiScale);
                loaded.HoverMagnifierDelayMs = Math.Clamp(loaded.HoverMagnifierDelayMs, MinMagnifierDelayMs, MaxMagnifierDelayMs);
                loaded.NormalizeGroups();
                foreach (var mon in loaded.Monitors)
                    mon.WidthPercent = Math.Clamp(mon.WidthPercent, MinWidthPercent, MaxWidthPercent);
                return loaded;
            }
            catch (FormatException)
            {
            }
        }

        return new Settings();
    }

    public void Save()
    {
        if (IsPortable && PortablePath is { } portable)
            TextFile.Write(portable, ToJson());
        else
            SaveToAppData(ToJson());
    }

    static unsafe bool SaveToAppData(string json)
    {
        string? dir = Dir;
        if (dir is null)
            return false;
        fixed (char* p = dir)
            PInvoke.CreateDirectory(p, null);
        return TextFile.Write(dir + FileName, json);
    }

    /// <summary>
    /// Switch where settings live. On: write them next to montab.exe (the %APPDATA% copy is
    /// left as it was). Off: write them back to %APPDATA%, then delete the portable file so
    /// the next start doesn't pick it up again. false — the new location couldn't be written
    /// (e.g. the exe sits in a read-only folder); nothing changed.
    /// </summary>
    public unsafe bool SetPortable(bool portable)
    {
        if (portable == IsPortable)
            return true;
        string json = ToJson();
        if (PortablePath is not { } path)
            return false;

        if (portable)
        {
            if (!TextFile.Write(path, json))
                return false;
        }
        else
        {
            if (!SaveToAppData(json))
                return false;
            fixed (char* p = path)
            {
                if (!PInvoke.DeleteFile(p))
                    return false; // still there → the next start would be portable again
            }
        }
        IsPortable = portable;
        return true;
    }

    // The file format is the one System.Text.Json wrote (2-space indent, enums
    // as strings): files from earlier versions are read, and earlier versions read new ones.
    // One difference: fractional numbers are written with up to six decimals.

    /// <summary>Parses settings.json; unknown fields are skipped, a format error is a FormatException.</summary>
    internal static Settings Parse(ReadOnlySpan<char> text)
    {
        var json = new JsonReader(text);
        var settings = new Settings();
        json.Expect('{');
        bool first = true;
        while (json.NextElement('}', ref first))
        {
            switch (json.ReadPropertyName())
            {
                case "Monitors":
                    settings.Monitors.Clear();
                    json.Expect('[');
                    bool firstMon = true;
                    while (json.NextElement(']', ref firstMon))
                        settings.Monitors.Add(ParseMonitor(ref json));
                    break;
                case "Edge": settings.Edge = ParseEdge(ref json); break;
                case "WidthPercent": settings.WidthPercent = json.ReadNumber(); break;
                case "ExpandByDefault": settings.ExpandByDefault = json.ReadBool(); break;
                case "UiScale": settings.UiScale = json.ReadNumber(); break;
                case "HoverMagnifier": settings.HoverMagnifier = json.ReadBool(); break;
                case "HoverMagnifierDelayMs":
                    settings.HoverMagnifierDelayMs = (int)Math.Clamp(json.ReadNumber(), MinMagnifierDelayMs, MaxMagnifierDelayMs);
                    break;
                case "ScreenShareProtection": settings.ScreenShareProtection = json.ReadBool(); break;
                case "ShowClock": settings.ShowClock = json.ReadBool(); break;
                case "Grouping": settings.Grouping = json.ReadBool(); break;
                case "HideTaskbar": settings.HideTaskbar = json.ReadBool(); break;
                case "TaskbarAutoHideByMontab": settings.TaskbarAutoHideByMontab = json.ReadBool(); break;
                case "Groups":
                    settings.Groups = [];
                    json.Expect('[');
                    bool firstGroup = true;
                    while (json.NextElement(']', ref firstGroup))
                        settings.Groups.Add(ParseGroup(ref json));
                    break;
                case "WindowNames":
                    settings.WindowNames = [];
                    json.Expect('[');
                    bool firstName = true;
                    while (json.NextElement(']', ref firstName))
                    {
                        var name = ParseWindowName(ref json);
                        if (name.Name.Length > 0 && (name.Hwnd != 0 || name.Folder.Length > 0))
                            settings.WindowNames.Add(name);
                    }
                    break;
                default: json.SkipValue(); break;
            }
        }
        json.ExpectEnd();
        return settings;
    }

    static MonitorSettings ParseMonitor(ref JsonReader json)
    {
        var mon = new MonitorSettings();
        json.Expect('{');
        bool first = true;
        while (json.NextElement('}', ref first))
        {
            switch (json.ReadPropertyName())
            {
                case "Device": mon.Device = json.ReadString(); break;
                case "Edge": mon.Edge = ParseEdge(ref json); break;
                case "WidthPercent": mon.WidthPercent = json.ReadNumber(); break;
                case "Enabled": mon.Enabled = json.ReadBool(); break;
                default: json.SkipValue(); break;
            }
        }
        return mon;
    }

    static GroupSettings ParseGroup(ref JsonReader json)
    {
        var group = new GroupSettings();
        json.Expect('{');
        bool first = true;
        while (json.NextElement('}', ref first))
        {
            switch (json.ReadPropertyName())
            {
                case "Name": group.Name = json.ReadString(); break;
                case "Apps":
                    json.Expect('[');
                    bool firstApp = true;
                    while (json.NextElement(']', ref firstApp))
                    {
                        string app = GroupSettings.NormalizeApp(json.ReadString());
                        if (app.Length > 0 && !group.Matches(app))
                            group.Apps.Add(app);
                    }
                    break;
                case "MinWindows": group.MinWindows = (int)Math.Clamp(json.ReadNumber(), 0, 1000); break;
                case "Collapsed": group.Collapsed = json.ReadBool(); break;
                case "Ungrouped": group.IsUngrouped = json.ReadBool(); break;
                default: json.SkipValue(); break;
            }
        }
        return group;
    }

    static WindowName ParseWindowName(ref JsonReader json)
    {
        var name = new WindowName();
        json.Expect('{');
        bool first = true;
        while (json.NextElement('}', ref first))
        {
            switch (json.ReadPropertyName())
            {
                case "Name": name.Name = json.ReadString(); break;
                case "Hwnd": name.Hwnd = json.ReadInt64(); break;
                case "ProcessId": name.ProcessId = (uint)json.ReadInt64(); break;
                case "ProcessStart": name.ProcessStart = json.ReadInt64(); break;
                case "Folder": name.Folder = json.ReadString(); break;
                default: json.SkipValue(); break;
            }
        }
        return name;
    }

    static DockEdge ParseEdge(ref JsonReader json)
    {
        string name = json.ReadString();
        if (name.Equals(LeftName, StringComparison.OrdinalIgnoreCase))
            return DockEdge.Left;
        if (name.Equals(RightName, StringComparison.OrdinalIgnoreCase))
            return DockEdge.Right;
        throw new FormatException();
    }

    const string LeftName = "Left";
    const string RightName = "Right";

    static string EdgeName(DockEdge edge) => edge == DockEdge.Left ? LeftName : RightName;

    internal string ToJson()
    {
        var sb = new StringBuilder(256);
        sb.Append("{\r\n  \"Monitors\": [");
        for (int i = 0; i < Monitors.Count; i++)
        {
            var mon = Monitors[i];
            sb.Append(i == 0 ? "\r\n    {\r\n      \"Device\": " : ",\r\n    {\r\n      \"Device\": ");
            JsonWriter.AppendString(sb, mon.Device);
            sb.Append(",\r\n      \"Edge\": \"").Append(EdgeName(mon.Edge));
            sb.Append("\",\r\n      \"WidthPercent\": ");
            JsonWriter.AppendNumber(sb, mon.WidthPercent);
            sb.Append(",\r\n      \"Enabled\": ").Append(mon.Enabled ? "true" : "false");
            sb.Append("\r\n    }");
        }
        sb.Append(Monitors.Count > 0 ? "\r\n  ],\r\n  \"Edge\": \"" : "],\r\n  \"Edge\": \"").Append(EdgeName(Edge));
        sb.Append("\",\r\n  \"WidthPercent\": ");
        JsonWriter.AppendNumber(sb, WidthPercent);
        sb.Append(",\r\n  \"ExpandByDefault\": ").Append(ExpandByDefault ? "true" : "false");
        sb.Append(",\r\n  \"UiScale\": ");
        JsonWriter.AppendNumber(sb, UiScale);
        sb.Append(",\r\n  \"HoverMagnifier\": ").Append(HoverMagnifier ? "true" : "false");
        sb.Append(",\r\n  \"HoverMagnifierDelayMs\": ");
        JsonWriter.AppendNumber(sb, HoverMagnifierDelayMs);
        sb.Append(",\r\n  \"ScreenShareProtection\": ").Append(ScreenShareProtection ? "true" : "false");
        sb.Append(",\r\n  \"ShowClock\": ").Append(ShowClock ? "true" : "false");
        sb.Append(",\r\n  \"HideTaskbar\": ").Append(HideTaskbar ? "true" : "false");
        sb.Append(",\r\n  \"TaskbarAutoHideByMontab\": ").Append(TaskbarAutoHideByMontab ? "true" : "false");
        sb.Append(",\r\n  \"Grouping\": ").Append(Grouping ? "true" : "false");
        sb.Append(",\r\n  \"Groups\": [");
        for (int i = 0; i < Groups.Count; i++)
        {
            var group = Groups[i];
            sb.Append(i == 0 ? "\r\n    {\r\n      \"Name\": " : ",\r\n    {\r\n      \"Name\": ");
            JsonWriter.AppendString(sb, group.Name);
            sb.Append(",\r\n      \"Apps\": [");
            for (int a = 0; a < group.Apps.Count; a++)
            {
                if (a > 0)
                    sb.Append(", ");
                JsonWriter.AppendString(sb, group.Apps[a]);
            }
            sb.Append("],\r\n      \"MinWindows\": ");
            JsonWriter.AppendNumber(sb, group.MinWindows);
            sb.Append(",\r\n      \"Collapsed\": ").Append(group.Collapsed ? "true" : "false");
            sb.Append(",\r\n      \"Ungrouped\": ").Append(group.IsUngrouped ? "true" : "false");
            sb.Append("\r\n    }");
        }
        sb.Append(Groups.Count > 0 ? "\r\n  ]" : "]");
        sb.Append(",\r\n  \"WindowNames\": [");
        int names = 0;
        foreach (var name in WindowNames)
        {
            if (name.Name.Length == 0)
                continue;
            sb.Append(names++ == 0 ? "\r\n    {\r\n      \"Name\": " : ",\r\n    {\r\n      \"Name\": ");
            JsonWriter.AppendString(sb, name.Name);
            // Written as plain integers (a FILETIME needs all 64 bits; JsonWriter's numbers are doubles)
            sb.Append(",\r\n      \"Hwnd\": ").Append(name.Hwnd);
            sb.Append(",\r\n      \"ProcessId\": ").Append(name.ProcessId);
            sb.Append(",\r\n      \"ProcessStart\": ").Append(name.ProcessStart);
            sb.Append(",\r\n      \"Folder\": ");
            JsonWriter.AppendString(sb, name.Folder);
            sb.Append("\r\n    }");
        }
        sb.Append(names > 0 ? "\r\n  ]" : "]");
        sb.Append("\r\n}");
        return sb.ToString();
    }
}

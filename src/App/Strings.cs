namespace Montab.App;

/// <summary>User interface text.</summary>
internal static class Strings
{
    public const string DockLeft = "Dock left";
    public const string DockRight = "Dock right";
    public const string Enabled = "Enabled";
    public const string SettingsMenu = "Settings…";
    public const string SettingsTitle = "Settings";
    public const string ThisDisplay = "This display";
    public const string AllDisplays = "All displays";
    public const string DockSide = "Dock side";
    public const string Left = "Left";
    public const string Right = "Right";
    public const string PanelWidth = "Panel width";
    public const string Scale = "Scale";
    public const string ExpandByDefault = "Expand windows by default";
    public const string HoverMagnifier = "Magnify expanded previews";
    public const string NoKeptImage =
        "No preview: Windows kept no image of this minimized window. It appears once the window has been open again.";
    public const string ShowClock = "Clock when taskbar hides";
    public const string MagnifierDelay = "Magnifier delay";
    public const string ScreenShareProtection = "Screen share protection";

    // Portable mode
    public const string PortableMode = "Portable mode";
    public const string PortableOn = "Settings are saved next to montab.exe (montab.settings.json) and travel with it.";
    public const string PortableOff = "Settings are saved on this PC, in %APPDATA%\\montab.";
    public const string PortableFailed = "Couldn't write next to montab.exe — that folder isn't writable.";

    // Groups
    public const string GroupsSection = "Groups";
    public const string GroupSimilar = "Group similar windows";
    public const string NewGroup = "New group";
    public const string AddGroup = "+  New group";
    public const string Ungrouped = "Ungrouped";
    public const string UntitledGroup = "Untitled group";
    public const string BackToSettings = "‹   All settings";
    public const string GroupNameLabel = "Name";
    public const string MinWindows = "Minimum windows";
    public const string Programs = "Programs";
    public const string NoPrograms = "No programs yet";
    public const string Add = "Add";
    public const string AddFromOpen = "Add from open windows…";
    public const string NoOtherPrograms = "No other programs open";
    public const string DeleteGroup = "Delete group";
    public const string MoveUp = "Move up";
    public const string MoveDown = "Move down";
    public const string CollapseGroup = "Collapse";
    public const string ExpandGroup = "Expand";
    public const string EditGroup = "Edit group…";
    public const string GroupSettingsMenu = "Group settings…";
    public const string GroupHint =
        "Type a program name (e.g. Code or notepad++) and press Enter. The group appears once at least " +
        "this many of its windows are open on a display; other windows go to Ungrouped. " +
        "Right-click a group header to move it up or down.";

    /// <summary>Display name of a group header, with labels for the catch-all and unnamed groups.</summary>
    public static string GroupName(Montab.Config.GroupSettings group)
        => group.IsUngrouped ? Ungrouped
            : string.IsNullOrWhiteSpace(group.Name) ? UntitledGroup
            : group.Name;

    /// <summary>Settings list detail: "6 programs · 2+".</summary>
    public static string GroupSummary(Montab.Config.GroupSettings group)
        => group.Apps.Count + (group.Apps.Count == 1 ? " program · " : " programs · ") + group.MinWindows + "+";

    public const string SettingsHint =
        "Click: focus or minimize. Shift+click: minimize. Right-click: expand or collapse the preview " +
        "(a minimized window shows how it last looked). Right-drag: reorder rows. " +
        "Shift+right-click: rename a row. " +
        "Screen share protection blurs titles until you hover over a row.";

    // Window names
    public const string RenameMenu = "Rename…";
    public const string RemoveName = "Remove name";
    public const string WindowNameTitle = "Window name";
    public const string WindowNamesSection = "Window names";
    public const string TitleContains = "Title contains";

    public static string WindowNameHint(string app) =>
        "Shown instead of the title for " + app + " windows whose title contains this text, now and " +
        "after restarts. Leave it empty to name every " + app + " window.";

    /// <summary>Settings list detail: "Code · montab".</summary>
    public static string WindowNameSummary(Montab.Config.WindowName rule) =>
        rule.TitleContains.Length == 0 ? rule.App : rule.App + " · " + rule.TitleContains;
    public const string HideHere = "Hide on this display";
    public const string Autostart = "Start with Windows";
    public const string Exit = "Exit";
    public const string Tooltip = "montab — window panel";

    /// <summary>A display's label in the tray menu: "Display 1 · 2560×1440 (primary)".</summary>
    public static string Monitor(int number, int width, int height, bool primary)
    {
        string label = "Display " + number + " · " + width + "×" + height;
        if (primary)
            label += " (primary)";
        return label;
    }
}

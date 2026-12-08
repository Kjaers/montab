using Windows.Win32;

namespace Montab.App;

/// <summary>
/// Строки интерфейса: русский при русском языке системы, иначе английский.
/// (InvariantGlobalization=true — CultureInfo недоступна, язык берём у Win32.)
/// </summary>
internal static class Strings
{
    const int LangRussian = 0x19; // PRIMARYLANGID русского языка

    static readonly bool Russian = (PInvoke.GetUserDefaultUILanguage() & 0x3FF) == LangRussian;

    public static string DockLeft => Russian ? "Слева" : "Dock left";
    public static string DockRight => Russian ? "Справа" : "Dock right";
    public static string Enabled => Russian ? "Включено" : "Enabled";
    public static string SettingsMenu => Russian ? "Настройки…" : "Settings…";
    public static string SettingsTitle => Russian ? "Настройки" : "Settings";
    public static string ThisDisplay => Russian ? "Этот монитор" : "This display";
    public static string AllDisplays => Russian ? "Все мониторы" : "All displays";
    public static string DockSide => Russian ? "Сторона" : "Dock side";
    public static string Left => Russian ? "Слева" : "Left";
    public static string Right => Russian ? "Справа" : "Right";
    public static string PanelWidth => Russian ? "Ширина панели" : "Panel width";
    public static string Scale => Russian ? "Масштаб" : "Scale";
    public static string ExpandByDefault => Russian ? "Превью по умолчанию" : "Expand windows by default";
    public static string HoverMagnifier => Russian ? "Лупа над развёрнутым превью" : "Magnify expanded previews";
    public static string NoKeptImage => Russian
        ? "Нет превью: Windows не сохранила изображение свёрнутого окна. Оно появится, когда окно снова откроют."
        : "No preview: Windows kept no image of this minimized window. It appears once the window has been open again.";
    public static string ShowClock => Russian ? "Часы, когда таскбар скрыт" : "Clock when taskbar hides";
    public static string MagnifierDelay => Russian ? "Задержка лупы" : "Magnifier delay";
    public static string ScreenShareProtection => Russian ? "Скрывать заголовки окон" : "Screen share protection";
    // Portable mode
    public static string PortableMode => Russian ? "Портативный режим" : "Portable mode";
    public static string PortableOn => Russian
        ? "Настройки хранятся рядом с montab.exe (montab.settings.json) и переезжают вместе с ним."
        : "Settings are saved next to montab.exe (montab.settings.json) and travel with it.";
    public static string PortableOff => Russian
        ? "Настройки хранятся на этом компьютере, в %APPDATA%\\montab."
        : "Settings are saved on this PC, in %APPDATA%\\montab.";
    public static string PortableFailed => Russian
        ? "Не удалось записать файл рядом с montab.exe — папка недоступна для записи."
        : "Couldn't write next to montab.exe — that folder isn't writable.";

    // Groups
    public static string GroupsSection => Russian ? "Группы" : "Groups";
    public static string GroupSimilar => Russian ? "Группировать похожие окна" : "Group similar windows";
    public static string NewGroup => Russian ? "Новая группа" : "New group";
    public static string AddGroup => Russian ? "+  Новая группа" : "+  New group";
    public static string Ungrouped => Russian ? "Без группы" : "Ungrouped";
    public static string UntitledGroup => Russian ? "Группа без имени" : "Untitled group";
    public static string BackToSettings => Russian ? "‹   Все настройки" : "‹   All settings";
    public static string GroupNameLabel => Russian ? "Название" : "Name";
    public static string MinWindows => Russian ? "Минимум окон" : "Minimum windows";
    public static string Programs => Russian ? "Программы" : "Programs";
    public static string NoPrograms => Russian ? "Программ пока нет" : "No programs yet";
    public static string Add => Russian ? "Добавить" : "Add";
    public static string AddFromOpen => Russian ? "Добавить из открытых окон…" : "Add from open windows…";
    public static string NoOtherPrograms => Russian ? "Других открытых программ нет" : "No other programs open";
    public static string DeleteGroup => Russian ? "Удалить группу" : "Delete group";
    public static string MoveUp => Russian ? "Выше" : "Move up";
    public static string MoveDown => Russian ? "Ниже" : "Move down";
    public static string CollapseGroup => Russian ? "Свернуть группу" : "Collapse";
    public static string ExpandGroup => Russian ? "Развернуть группу" : "Expand";
    public static string EditGroup => Russian ? "Изменить группу…" : "Edit group…";
    public static string GroupSettingsMenu => Russian ? "Настройки групп…" : "Group settings…";
    public static string GroupHint => Russian
        ? "Введите имя программы (например Code или notepad++) и нажмите Enter. Группа появляется, когда " +
          "на мониторе открыто не меньше указанного числа её окон; остальные окна — в «Без группы». " +
          "Правый клик по заголовку группы — переместить выше или ниже."
        : "Type a program name (e.g. Code or notepad++) and press Enter. The group appears once at least " +
          "this many of its windows are open on a display; other windows go to Ungrouped. " +
          "Right-click a group header to move it up or down.";

    /// <summary>Display name of a group header: the localized label for the catch-all.</summary>
    public static string GroupName(Montab.Config.GroupSettings group)
        => group.IsUngrouped ? Ungrouped
            : string.IsNullOrWhiteSpace(group.Name) ? UntitledGroup
            : group.Name;

    /// <summary>Settings list detail: "6 programs · 2+".</summary>
    public static string GroupSummary(Montab.Config.GroupSettings group)
        => Russian
            ? group.Apps.Count + " прогр. · от " + group.MinWindows
            : group.Apps.Count + (group.Apps.Count == 1 ? " program · " : " programs · ") + group.MinWindows + "+";

    public static string SettingsHint => Russian
        ? "Клик — фокус или свернуть. Shift+клик — свернуть. Правый клик — показать или скрыть превью " +
          "(у свёрнутого окна — последний его вид). Правая кнопка + перетаскивание — порядок строк. " +
          "Скрытие заголовков размывает их, пока курсор не над строкой."
        : "Click: focus or minimize. Shift+click: minimize. Right-click: expand or collapse the preview " +
          "(a minimized window shows how it last looked). Right-drag: reorder rows. " +
          "Screen share protection blurs titles until you hover over a row.";
    public static string HideHere => Russian ? "Скрыть на этом мониторе" : "Hide on this display";
    public static string Autostart => Russian ? "Автозапуск" : "Start with Windows";
    public static string Exit => Russian ? "Выход" : "Exit";
    public static string Tooltip => Russian ? "montab — панель окон" : "montab — window panel";

    /// <summary>Подпись монитора в меню трея: «Монитор 1 · 2560×1440 (основной)».</summary>
    public static string Monitor(int number, int width, int height, bool primary)
    {
        string label = (Russian ? "Монитор " : "Display ") + number + " · " + width + "×" + height;
        if (primary)
            label += Russian ? " (основной)" : " (primary)";
        return label;
    }
}

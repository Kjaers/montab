using Montab.Config;
using Montab.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.App;

/// <summary>
/// The footer's launch buttons: a new default-browser window and a new File Explorer window.
/// Where the window opens, and whether maximized, is up to the browser / Explorer: both
/// reuse the size and place of their last window.
/// </summary>
internal static unsafe class Launcher
{
    const uint AsfwAny = unchecked((uint)-1); // ASFW_ANY

    /// <summary>Starts a new window of the default browser; false if there is none or it didn't start.</summary>
    public static bool StartBrowserWindow()
    {
        string? exe = DefaultBrowser();
        return exe is not null && Start(exe, NewWindowArgs(GroupSettings.NormalizeApp(exe)));
    }

    /// <summary>Starts a new File Explorer window (opens on Home / This PC, as configured).</summary>
    public static bool StartExplorerWindow() => Start("explorer.exe", null);

    /// <summary>
    /// How to start another instance of the program behind <paramref name="item"/>; null if it
    /// can't be told. Store apps start by their app id (their exe can't be run directly);
    /// browsers and VS Code-like editors get their new-window switch (they'd otherwise just
    /// bring their existing window forward); File Explorer opens a new window.
    /// </summary>
    public static (string File, string? Args)? NewInstanceCommand(WindowItem item)
    {
        string exe = item.ExeName.ToLowerInvariant();
        if (exe == "explorer")
            return ("explorer.exe", null);

        if (PackagedAppId(item.Hwnd) is { } appId)
            return ("explorer.exe", "shell:AppsFolder\\" + appId);
        if (exe == "applicationframehost")
            return null; // a Store app's frame whose app couldn't be told (suspended)

        string path = IconLoader.GetProcessImagePath(item.Hwnd);
        if (path.Length == 0)
            return null;
        string? args = exe switch
        {
            "code" or "code - insiders" or "vscodium" or "cursor" or "windsurf" => "--new-window",
            "sublime_text" => "--new-window",
            _ => NewWindowArgs(exe),
        };
        return (path, args);
    }

    public static bool StartNewInstance((string File, string? Args) command) => Start(command.File, command.Args);

    /// <summary>
    /// The app id of a packaged (Store) app's window. Older Store apps draw into a frame owned
    /// by ApplicationFrameHost; the app's own process owns the frame's CoreWindow child.
    /// </summary>
    static string? PackagedAppId(HWND hwnd)
    {
        var target = hwnd;
        var core = PInvoke.FindWindowEx(hwnd, default, "Windows.UI.Core.CoreWindow", null);
        if (core != default)
            target = core;

        uint pid;
        PInvoke.GetWindowThreadProcessId(target, &pid);
        if (pid == 0)
            return null;
        HANDLE process = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == default)
            return null;
        try
        {
            Span<char> buffer = stackalloc char[256]; // APPLICATION_USER_MODEL_ID_MAX_LENGTH is 130
            uint length = (uint)buffer.Length;
            if (PInvoke.GetApplicationUserModelId(process, ref length, buffer) != WIN32_ERROR.ERROR_SUCCESS || length <= 1)
                return null; // not packaged
            return new string(buffer[..((int)length - 1)]);
        }
        finally
        {
            PInvoke.CloseHandle(process);
        }
    }

    /// <summary>
    /// Opens File Explorer on <paramref name="path"/>: a folder is opened, a file's folder is
    /// opened with the file selected.
    /// </summary>
    public static bool ShowInExplorer(string path)
    {
        if (Directory.Exists(path))
            return Start("explorer.exe", Quote(path));
        return Start("explorer.exe", "/select," + Quote(path));
    }

    /// <summary>Quoted for Explorer's command line; a drive root stays bare ("C:\" would escape the quote).</summary>
    static string Quote(string path) => path.Length <= 3 ? path : "\"" + path.TrimEnd('\\') + "\"";

    /// <summary>
    /// Asking a running browser for a new window takes a command-line switch, and the two
    /// browser families spell it differently. Unknown browsers are just started: most open
    /// a window anyway.
    /// </summary>
    static string? NewWindowArgs(string exeName) => exeName.ToLowerInvariant() switch
    {
        "firefox" or "librewolf" or "waterfox" or "floorp" or "zen" or "mullvadbrowser"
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
}

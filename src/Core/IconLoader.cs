using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.Core;

internal static unsafe class IconLoader
{
    const uint IconSmall = 0;
    const uint IconBig = 1;
    const uint IconSmall2 = 2;

    /// <summary>
    /// The icon the window shows now, as the window's own handle: WM_GETICON (with a timeout:
    /// the window may be hung) → class icon. Borrowed: the app may destroy it at any time
    /// (Explorer does on every folder change), so it is only compared and copied, never kept.
    /// </summary>
    public static HICON CurrentIcon(HWND hwnd)
    {
        foreach (uint kind in stackalloc uint[] { IconSmall2, IconSmall, IconBig })
        {
            nuint result = 0;
            PInvoke.SendMessageTimeout(
                hwnd, PInvoke.WM_GETICON, new WPARAM(kind), default,
                SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG | SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_BLOCK,
                200, &result);
            if (result != 0)
                return new HICON((nint)result);
        }

        nuint fromClass = PInvoke.GetClassLongPtr(hwnd, GET_CLASS_LONG_INDEX.GCLP_HICONSM);
        if (fromClass == 0)
            fromClass = PInvoke.GetClassLongPtr(hwnd, GET_CLASS_LONG_INDEX.GCLP_HICON);
        return new HICON((nint)fromClass);
    }

    /// <summary>
    /// An icon for the window that montab owns (DestroyIcon when done): a copy of
    /// <paramref name="current"/> (from <see cref="CurrentIcon"/>), else the process exe's icon.
    /// </summary>
    public static HICON OwnedIcon(HWND hwnd, HICON current)
    {
        if (current != default)
        {
            var copy = PInvoke.CopyIcon(current);
            if (copy != default)
                return copy;
        }

        string exe = GetProcessImagePath(hwnd);
        if (exe.Length > 0)
        {
            HICON small = default;
            fixed (char* path = exe)
            {
                PInvoke.ExtractIconEx(path, 0, null, &small, 1);
            }
            return small;
        }
        return default;
    }

    public static string GetProcessImagePath(HWND hwnd)
    {
        uint pid = 0;
        PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        if (pid == 0)
            return "";

        HANDLE process = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == default)
            return "";

        try
        {
            Span<char> buffer = stackalloc char[520];
            uint length = (uint)buffer.Length;
            if (!PInvoke.QueryFullProcessImageName(process, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buffer, ref length))
                return "";
            return new string(buffer[..(int)length]);
        }
        finally
        {
            PInvoke.CloseHandle(process);
        }
    }
}

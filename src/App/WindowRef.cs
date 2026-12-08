using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.App;

/// <summary>
/// The classic "HWND → owning object" link through GWLP_USERDATA:
/// the pointer is stored at WM_NCCREATE and released at WM_NCDESTROY.
/// There are many panels and overlays now, so a static singleton won't do.
/// </summary>
internal static unsafe class WindowRef
{
    /// <summary>The lpParam value for CreateWindowEx.</summary>
    public static void* Pin(object target) => (void*)GCHandle.ToIntPtr(GCHandle.Alloc(target));

    /// <summary>WM_NCCREATE: move the passed lpParam into the window's GWLP_USERDATA.</summary>
    public static void Bind(HWND hwnd, LPARAM lParam)
    {
        var cs = (CREATESTRUCTW*)lParam.Value;
        PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWLP_USERDATA, (nint)cs->lpCreateParams);
    }

    /// <summary>The window's object, or null if not bound yet (messages before WM_NCCREATE).</summary>
    public static object? Get(HWND hwnd)
    {
        nint state = PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWLP_USERDATA);
        return state == 0 ? null : GCHandle.FromIntPtr(state).Target;
    }

    /// <summary>WM_NCDESTROY: release the object; the window is gone.</summary>
    public static void Release(HWND hwnd)
    {
        nint state = PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWLP_USERDATA);
        if (state == 0)
            return;
        PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWLP_USERDATA, 0);
        GCHandle.FromIntPtr(state).Free();
    }
}

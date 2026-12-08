using Montab.Config;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;

namespace Montab.App;

/// <summary>
/// Wrapper for the AppBar protocol (SHAppBarMessage): registering the panel with the shell,
/// reserving an edge of the work area, negotiating the position.
/// </summary>
internal sealed unsafe class AppBar
{
    readonly HWND _hwnd;
    bool _registered;
    RECT _reserved; // last strip set with ABM_SETPOS; empty when none

    public uint CallbackMessage { get; }

    public AppBar(HWND hwnd, uint callbackMessage)
    {
        _hwnd = hwnd;
        CallbackMessage = callbackMessage;
    }

    APPBARDATA NewData() => new()
    {
        cbSize = (uint)sizeof(APPBARDATA),
        hWnd = _hwnd,
        uCallbackMessage = CallbackMessage,
    };

    public void Register()
    {
        if (_registered)
            return;
        var abd = NewData();
        PInvoke.SHAppBarMessage(PInvoke.ABM_NEW, ref abd);
        _registered = true;
        _reserved = default;
    }

    public void Unregister()
    {
        if (!_registered)
            return;
        var abd = NewData();
        PInvoke.SHAppBarMessage(PInvoke.ABM_REMOVE, ref abd);
        _registered = false;
        _reserved = default;
    }

    /// <summary>
    /// Negotiates with the shell a strip of the given width at the left/right edge of the monitor
    /// and returns the final rectangle to put the window in.
    /// The strip is reserved again (ABM_SETPOS) only when it differs from the one already
    /// reserved or from where the window is: re-reserving the same strip has the shell
    /// re-lay out the work area for nothing.
    /// </summary>
    public RECT SetPos(DockEdge edge, RECT monitor, int width, RECT current)
    {
        var abd = NewData();
        abd.uEdge = edge == DockEdge.Left ? PInvoke.ABE_LEFT : PInvoke.ABE_RIGHT;
        abd.rc = monitor;
        ImposeWidth(ref abd.rc, edge, width);

        PInvoke.SHAppBarMessage(PInvoke.ABM_QUERYPOS, ref abd);
        ImposeWidth(ref abd.rc, edge, width);

        if (Same(abd.rc, _reserved) && Same(abd.rc, current))
            return abd.rc;

        PInvoke.SHAppBarMessage(PInvoke.ABM_SETPOS, ref abd);
        _reserved = abd.rc;
        return abd.rc;
    }

    static bool Same(RECT a, RECT b) =>
        a.left == b.left && a.top == b.top && a.right == b.right && a.bottom == b.bottom;

    static void ImposeWidth(ref RECT rc, DockEdge edge, int width)
    {
        if (edge == DockEdge.Left)
            rc.right = rc.left + width;
        else
            rc.left = rc.right - width;
    }
}

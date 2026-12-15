using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.Core;

/// <summary>A tracked top-level window.</summary>
internal sealed class WindowItem
{
    public required HWND Hwnd { get; init; }
    public string Title = "";

    /// <summary>A name the user gave it (Shift+right-click → Rename…); shown instead of the title.</summary>
    public string? CustomName;

    /// <summary>What the row shows: the custom name, else the window title.</summary>
    public string DisplayTitle => CustomName ?? Title;

    /// <summary>Program name (exe without ".exe"); what groups match on. Empty if unknown.</summary>
    public string ExeName = "";
    /// <summary>montab's own copy of the window's icon (destroyed with the item).</summary>
    public HICON Icon;
    /// <summary>The window's own icon handle that <see cref="Icon"/> was copied from: tells when the window changes it.</summary>
    public HICON IconSource;

    /// <summary>The display the window is on now: decides which panel shows it.</summary>
    public HMONITOR Monitor;

    /// <summary>Minimized by the system: shown in the list as a strip.</summary>
    public bool IsMinimized;

    /// <summary>Shown as a live preview (right-click toggles); otherwise a compact row.</summary>
    public bool Expanded;

    /// <summary>
    /// A minimized window right-clicked to show its last image. Separate from <see cref="Expanded"/>:
    /// minimized windows stay rows unless asked; reset whenever the window minimizes or restores.
    /// </summary>
    public bool MinimizedExpanded;

    /// <summary>Whether it is drawn as a preview (otherwise a row), given its current state.</summary>
    public bool ShowsPreview => IsMinimized ? MinimizedExpanded : Expanded;

    /// <summary>
    /// Minimized, and Windows kept no image of it (it was minimized before a sleep, display
    /// change or sign-in, or started minimized): DWM offers only a white placeholder, so the
    /// preview shows the app icon instead. Updated whenever its preview is laid out.
    /// </summary>
    public bool NoKeptImage;

    /// <summary>Aspect ratio of the source's client area (w/h).</summary>
    public double Aspect = 16.0 / 10.0;

    /// <summary>Persistent preview zoom (Ctrl+wheel), 1..5.</summary>
    public double Zoom = 1.0;

    /// <summary>Normalized centre of the visible area when zoomed (Ctrl+mouse move).</summary>
    public double CenterX = 0.5;
    public double CenterY = 0.5;

    public void ResetZoom()
    {
        Zoom = 1.0;
        CenterX = CenterY = 0.5;
    }
}

using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.Core;

/// <summary>Отслеживаемое окно верхнего уровня.</summary>
internal sealed class WindowItem
{
    public required HWND Hwnd { get; init; }
    public string Title = "";

    /// <summary>Program name (exe without ".exe"); what groups match on. Empty if unknown.</summary>
    public string ExeName = "";
    public HICON Icon;
    public bool OwnsIcon;

    /// <summary>Монитор, на котором сейчас окно — определяет панель, где оно показано.</summary>
    public HMONITOR Monitor;

    /// <summary>Свёрнуто системно — в ленте отображается полоской.</summary>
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

    /// <summary>Соотношение сторон клиентской области источника (w/h).</summary>
    public double Aspect = 16.0 / 10.0;

    /// <summary>Постоянный zoom превью (Ctrl+колесо), 1..5.</summary>
    public double Zoom = 1.0;

    /// <summary>Нормализованный центр видимой области при zoom (Ctrl+движение мыши).</summary>
    public double CenterX = 0.5;
    public double CenterY = 0.5;

    public void ResetZoom()
    {
        Zoom = 1.0;
        CenterX = CenterY = 0.5;
    }
}

using Montab.App;
using Montab.Config;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab;

internal static class Program
{
    /// <summary>
    /// The UI thread is a single-threaded COM apartment, like any UI thread: File Explorer's
    /// shell objects (which folder a window shows) can only be called properly from one.
    /// Under NativeAOT the main thread would otherwise start in the multi-threaded apartment.
    /// </summary>
    [STAThread]
    static void Main()
    {
        // Single instance: a named mutex is held until the process exits;
        // the handle is deliberately never closed, the system releases it.
        PInvoke.CreateMutex(null, true, "montab.single-instance");
        if (Marshal.GetLastPInvokeError() == (int)WIN32_ERROR.ERROR_ALREADY_EXISTS)
            return;

        Autostart.Refresh();

        var host = new PanelHost(Settings.Load());
        // A crash must not leave the Windows taskbar hidden
        AppDomain.CurrentDomain.UnhandledException += (_, _) =>
        {
            if (host.Settings.HideTaskbar)
                Taskbar.SetVisible(true);
        };
        host.Start();

        while (PInvoke.GetMessage(out MSG msg, default, 0, 0))
        {
            // Enter/Esc inside text fields: the settings flyout's and the row rename box's
            // (the job IsDialogMessage does for dialogs)
            if (SettingsWindow.PreTranslate(in msg) || RenameBox.PreTranslate(in msg))
                continue;
            PInvoke.TranslateMessage(in msg);
            PInvoke.DispatchMessage(in msg);
        }
    }
}

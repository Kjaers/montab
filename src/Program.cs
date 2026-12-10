using Montab.App;
using Montab.Config;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

// Single instance: a named mutex is held until the process exits;
// the handle is deliberately never closed, the system releases it.
PInvoke.CreateMutex(null, true, "montab.single-instance");
if (Marshal.GetLastPInvokeError() == (int)WIN32_ERROR.ERROR_ALREADY_EXISTS)
    return;

Autostart.Refresh();

var host = new PanelHost(Settings.Load());
host.Start();

while (PInvoke.GetMessage(out MSG msg, default, 0, 0))
{
    // Enter/Esc inside the settings flyout's text fields (the job IsDialogMessage does for dialogs)
    if (SettingsWindow.PreTranslate(in msg))
        continue;
    PInvoke.TranslateMessage(in msg);
    PInvoke.DispatchMessage(in msg);
}

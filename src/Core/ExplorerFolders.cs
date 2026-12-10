using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Variant;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.Shell.Common;
using Windows.Win32.UI.WindowsAndMessaging;
using ComServiceProvider = Windows.Win32.System.Com.IServiceProvider;

namespace Montab.Core;

/// <summary>
/// Which folder a File Explorer window shows, asked of Explorer itself (no title guessing).
/// Every Explorer tab is a separate shell window; the one whose view is visible is the
/// window's active tab. The folder comes back as the shell's absolute parsing name: a
/// plain path for disk folders, a "::{GUID}" name for virtual ones (This PC, Home).
/// Calls go to the Explorer process, so the caller's message loop may run meanwhile.
/// </summary>
internal static unsafe class ExplorerFolders
{
    static readonly Guid ClsidShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    static readonly Guid SidTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");

    /// <summary>The folder in the active tab of the Explorer window, or null if it can't be told.</summary>
    public static string? ActiveFolder(HWND window)
    {
        IShellWindows* windows = null;
        try
        {
            var clsid = ClsidShellWindows;
            var iid = IShellWindows.IID_Guid;
            if (PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_ALL, &iid, (void**)&windows).Failed
                || windows is null)
                return null;
            int count = windows->Count;
            for (int i = 0; i < count; i++)
            {
                if (FolderOfTab(windows, i, window) is { } folder)
                    return folder;
            }
            return null;
        }
        catch (Exception)
        {
            return null; // Explorer restarting, a window closing mid-call: just not known now
        }
        finally
        {
            if (windows is not null)
                windows->Release();
        }
    }

    /// <summary>The folder of shell window <paramref name="index"/> if it is the visible tab of <paramref name="window"/>.</summary>
    static string? FolderOfTab(IShellWindows* windows, int index, HWND window)
    {
        IDispatch* dispatch = null;
        ComServiceProvider* services = null;
        IShellBrowser* browser = null;
        IShellView* view = null;
        IFolderView* folderView = null;
        IPersistFolder2* persist = null;
        ITEMIDLIST* pidl = null;
        PWSTR name = default;
        try
        {
            var at = new VARIANT();
            at.Anonymous.Anonymous.vt = VARENUM.VT_I4;
            at.Anonymous.Anonymous.Anonymous.lVal = index;
            dispatch = windows->Item(at);
            if (dispatch is null)
                return null;

            var iid = ComServiceProvider.IID_Guid;
            if (dispatch->QueryInterface(&iid, (void**)&services).Failed)
                return null;
            var sid = SidTopLevelBrowser;
            iid = IShellBrowser.IID_Guid;
            services->QueryService(&sid, &iid, (void**)&browser);

            HWND browserWindow;
            browser->GetWindow(&browserWindow);
            if (PInvoke.GetAncestor(browserWindow, GET_ANCESTOR_FLAGS.GA_ROOT) != window)
                return null;

            browser->QueryActiveShellView(&view);
            if (view is null)
                return null;
            HWND viewWindow;
            view->GetWindow(&viewWindow);
            if (!PInvoke.IsWindowVisible(viewWindow))
                return null; // a background tab

            iid = IFolderView.IID_Guid;
            if (view->QueryInterface(&iid, (void**)&folderView).Failed)
                return null;
            iid = IPersistFolder2.IID_Guid;
            folderView->GetFolder(&iid, (void**)&persist);
            persist->GetCurFolder(&pidl);
            if (pidl is null || PInvoke.SHGetNameFromIDList(pidl, SIGDN.SIGDN_DESKTOPABSOLUTEPARSING, &name).Failed)
                return null;
            return name.ToString();
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (name.Value is not null)
                PInvoke.CoTaskMemFree(name.Value);
            if (pidl is not null)
                PInvoke.CoTaskMemFree(pidl);
            if (persist is not null)
                persist->Release();
            if (folderView is not null)
                folderView->Release();
            if (view is not null)
                view->Release();
            if (browser is not null)
                browser->Release();
            if (services is not null)
                services->Release();
            if (dispatch is not null)
                dispatch->Release();
        }
    }
}

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.App;

/// <summary>
/// Renaming a row in place: a small popup with a text field laid exactly over the row's
/// title (the panel itself never takes focus, so the field can't live inside it). Enter or
/// clicking elsewhere saves, Esc cancels; an empty name removes the custom one.
/// </summary>
internal sealed unsafe class RenameBox
{
    const string ClassName = "montab.rename";
    const uint EsAutoHScroll = 0x0080;
    const uint EmSetSel = 0x00B1;
    const uint EmSetMargins = 0x00D3;
    const uint EcLeftMargin = 0x0001;
    const nuint VkReturn = 0x0D, VkEscape = 0x1B;

    static readonly COLORREF Fill = new(0x00151515);
    static readonly COLORREF TextColor = new(0x00F0F0F0);
    static readonly COLORREF Accent = new(0x00D47800); // #0078D4

    static bool s_classRegistered;
    /// <summary>The open box (at most one), for <see cref="PreTranslate"/>.</summary>
    static RenameBox? s_open;

    readonly Action<string> _save;
    readonly Action _focusBack;
    HWND _hwnd, _edit;
    HFONT _font;
    HBRUSH _fillBrush, _accentBrush;
    bool _finished;

    /// <param name="owner">The panel: the box stays above it.</param>
    /// <param name="screen">The row's title area, in screen coordinates.</param>
    /// <param name="save">Called with the text when the edit is accepted.</param>
    /// <param name="focusBack">Called after Enter/Esc so focus returns to the window that had it.</param>
    public static void Open(HWND owner, HINSTANCE hInstance, RECT screen, uint dpi, string text,
        Action<string> save, Action focusBack)
    {
        s_open?.Finish(accept: true, giveFocusBack: false);
        s_open = new RenameBox(owner, hInstance, screen, dpi, text, save, focusBack);
    }

    RenameBox(HWND owner, HINSTANCE hInstance, RECT screen, uint dpi, string text, Action<string> save, Action focusBack)
    {
        _save = save;
        _focusBack = focusBack;
        EnsureClass(hInstance);

        int width = screen.right - screen.left, height = screen.bottom - screen.top;
        _hwnd = PInvoke.CreateWindowEx(
            WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_TOPMOST,
            ClassName, "", WINDOW_STYLE.WS_POPUP | WINDOW_STYLE.WS_CLIPCHILDREN,
            screen.left, screen.top, width, height, owner, default, hInstance, WindowRef.Pin(this));
        if (_hwnd == default)
            return;

        _fillBrush = PInvoke.CreateSolidBrush(Fill);
        _accentBrush = PInvoke.CreateSolidBrush(Accent);
        // Same face and size as the row's title (Renderer: Segoe UI, 10 logical px)
        _font = PInvoke.CreateFont(-(int)(10 * dpi / 96.0), 0, 0, 0, 400, 0, 0, 0,
            FONT_CHARSET.DEFAULT_CHARSET, FONT_OUTPUT_PRECISION.OUT_DEFAULT_PRECIS,
            FONT_CLIP_PRECISION.CLIP_DEFAULT_PRECIS, FONT_QUALITY.CLEARTYPE_QUALITY, 0, "Segoe UI");

        // The field sits inside a 1px accent border, its text vertically centred
        int border = Math.Max(1, (int)(dpi / 96.0));
        int textHeight = (int)(16 * dpi / 96.0);
        int top = Math.Max(border, (height - textHeight) / 2);
        _edit = PInvoke.CreateWindowEx(0, "EDIT", text,
            WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE | (WINDOW_STYLE)EsAutoHScroll,
            border, top, width - 2 * border, Math.Min(textHeight, height - top - border), _hwnd, default, hInstance, null);
        PInvoke.SendMessage(_edit, PInvoke.WM_SETFONT, new WPARAM((nuint)(nint)_font.Value), new LPARAM(1));
        int margin = (int)(3 * dpi / 96.0);
        PInvoke.SendMessage(_edit, EmSetMargins, new WPARAM(EcLeftMargin), new LPARAM(margin));

        PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_SHOW);
        PInvoke.SetForegroundWindow(_hwnd);
        PInvoke.SetFocus(_edit);
        PInvoke.SendMessage(_edit, EmSetSel, default, new LPARAM(-1)); // select all: typing replaces
    }

    static void EnsureClass(HINSTANCE hInstance)
    {
        if (s_classRegistered)
            return;
        fixed (char* className = ClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &StaticWndProc,
                hInstance = hInstance,
                hCursor = PInvoke.LoadCursor(default, PInvoke.IDC_ARROW),
                lpszClassName = className,
            };
            PInvoke.RegisterClassEx(&wc);
        }
        s_classRegistered = true;
    }

    /// <summary>
    /// From the message loop, before TranslateMessage: Enter and Esc in the field (a
    /// single-line EDIT control would otherwise just beep).
    /// </summary>
    public static bool PreTranslate(in MSG msg)
    {
        if (msg.message != PInvoke.WM_KEYDOWN || s_open is not { } open || msg.hwnd != open._edit)
            return false;
        if (msg.wParam.Value == VkReturn)
        {
            open.Finish(accept: true, giveFocusBack: true);
            return true;
        }
        if (msg.wParam.Value == VkEscape)
        {
            open.Finish(accept: false, giveFocusBack: true);
            return true;
        }
        return false;
    }

    void Finish(bool accept, bool giveFocusBack)
    {
        if (_finished)
            return;
        _finished = true;
        string text = ReadText();
        if (s_open == this)
            s_open = null;
        PInvoke.DestroyWindow(_hwnd);
        if (accept)
            _save(text);
        if (giveFocusBack)
            _focusBack();
    }

    string ReadText()
    {
        int length = PInvoke.GetWindowTextLength(_edit);
        if (length <= 0)
            return "";
        var buffer = new char[length + 1];
        fixed (char* p = buffer)
        {
            int copied = PInvoke.GetWindowText(_edit, p, buffer.Length);
            return new string(p, 0, Math.Max(0, copied));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static LRESULT StaticWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (msg == PInvoke.WM_NCCREATE)
                WindowRef.Bind(hwnd, lParam);
            var self = WindowRef.Get(hwnd) as RenameBox;
            var result = self?.HandleMessage(hwnd, msg, wParam, lParam)
                ?? PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
            if (msg == PInvoke.WM_NCDESTROY)
                WindowRef.Release(hwnd);
            return result;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"RenameBox exception: {ex}");
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }
    }

    LRESULT HandleMessage(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        switch (msg)
        {
            case PInvoke.WM_ERASEBKGND:
            {
                // Accent border; the field covers the inside
                PInvoke.GetClientRect(hwnd, out RECT rc);
                PInvoke.FillRect(new HDC((nint)wParam.Value), in rc, _accentBrush);
                return new LRESULT(1);
            }

            case PInvoke.WM_CTLCOLOREDIT:
            {
                var dc = new HDC((nint)wParam.Value);
                PInvoke.SetTextColor(dc, TextColor);
                PInvoke.SetBkColor(dc, Fill);
                return new LRESULT((nint)_fillBrush.Value);
            }

            case PInvoke.WM_ACTIVATE:
                // Clicking anywhere else saves, like renaming a file in Explorer. Not from
                // inside the activation change itself: finish once it's done.
                if ((wParam.Value & 0xFFFF) == 0 /* WA_INACTIVE */ && !_finished)
                    PInvoke.PostMessage(hwnd, PInvoke.WM_CLOSE, default, default);
                break;

            case PInvoke.WM_CLOSE:
                Finish(accept: true, giveFocusBack: false);
                return new LRESULT(0);

            case PInvoke.WM_DESTROY:
                if (s_open == this)
                    s_open = null;
                if (_font != default)
                    PInvoke.DeleteObject((HGDIOBJ)_font.Value);
                if (_fillBrush != default)
                    PInvoke.DeleteObject((HGDIOBJ)_fillBrush.Value);
                if (_accentBrush != default)
                    PInvoke.DeleteObject((HGDIOBJ)_accentBrush.Value);
                _hwnd = default;
                return new LRESULT(0);
        }
        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }
}

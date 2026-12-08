using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Montab.App;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.UI;

/// <summary>
/// A translucent overlay scrollbar for trackpads (click-drag instead of the wheel).
/// A separate layered owned popup window: DWM composites the previews over the panel
/// window (including its child windows), and an owned window is always above its owner
/// in z-order, so above every preview too. Per-pixel alpha (UpdateLayeredWindow): the track
/// is a barely visible black shade, the thumb a solid dark one; there's no grey "veil"
/// over the previews. Shown only when the list overflows and the pointer is over
/// the panel. The close button zone is "holey" (HTTRANSPARENT): a click on ✕ goes
/// through the scrollbar to the panel.
/// </summary>
internal sealed unsafe class ScrollBarWindow
{
    const string ClassName = "montab.scrollbar";
    const int WidthLogical = 14;
    const int MinThumbLogical = 24;

    // A classic translucent grey thumb, with the "greyness" cut back where it mattered:
    // the track is nearly transparent (a full-height veil was the main source of muddiness),
    // the thumb body has moderate alpha, and a dark rim keeps the outline on light content.
    static readonly uint TrackPixel = Premultiply(36, 30);
    // The body is dark and transparent (it started at 150/200, then 110/150, which looked
    // muddy): when the list almost fits, the thumb fills nearly the whole bar
    // and must not lie over the previews as a grey veil.
    static readonly uint ThumbBodyPixel = Premultiply(80, 110);
    static readonly uint ThumbBodyDragPixel = Premultiply(120, 140);
    static readonly uint ThumbBorderPixel = Premultiply(90, 55); // soft outline, no harsh contrast

    /// <summary>A premultiplied grey pixel: value × alpha in every channel.</summary>
    static uint Premultiply(byte alpha, byte value)
    {
        uint c = (uint)(value * alpha / 255);
        return ((uint)alpha << 24) | (c << 16) | (c << 8) | c;
    }

    static bool s_classRegistered;

    readonly PanelWindow _panel;
    HWND _hwnd;

    int _totalHeight, _viewportHeight, _scrollOffset;
    int _minThumbPx = 24;
    int _width, _height;
    bool _visible;
    bool _dragging;
    int _dragAnchor; // distance from the grab point to the top of the thumb

    // Cached 32bpp surface for UpdateLayeredWindow
    HDC _dibDc;
    HBITMAP _dib;
    HGDIOBJ _dibOld;
    uint* _bits;
    int _surfaceWidth, _surfaceHeight;

    public ScrollBarWindow(PanelWindow panel, HWND owner, HINSTANCE hInstance)
    {
        _panel = panel;

        if (!s_classRegistered)
        {
            fixed (char* className = ClassName)
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW),
                    lpfnWndProc = &StaticWndProc,
                    hInstance = hInstance,
                    lpszClassName = className,
                };
                PInvoke.RegisterClassEx(&wc);
            }
            s_classRegistered = true;
        }

        // Owner (not parent): an owned window is always above its owner in z-order
        _hwnd = PInvoke.CreateWindowEx(
            WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_NOACTIVATE | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW,
            ClassName, null, WINDOW_STYLE.WS_POPUP,
            0, 0, 0, 0, owner, default, hInstance, WindowRef.Pin(this));
    }

    /// <summary>Destroyed along with the owning panel; WM_DESTROY frees the surface.</summary>
    public void Destroy()
    {
        if (_hwnd != default)
            PInvoke.DestroyWindow(_hwnd);
    }

    /// <summary>A strip at the panel's outer edge (screen coordinates), from the "handle" to the footer.</summary>
    public void Layout(RECT panelScreen, uint dpi, bool dockRight, int topOffset, int bottomOffset)
    {
        _width = LayoutEngine.Scale(WidthLogical, dpi);
        _minThumbPx = LayoutEngine.Scale(MinThumbLogical, dpi);
        int x = dockRight ? panelScreen.right - _width : panelScreen.left;
        int y = panelScreen.top + topOffset;
        _height = Math.Max(0, panelScreen.bottom - bottomOffset - y);
        PInvoke.SetWindowPos(_hwnd, default, x, y, _width, _height,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER);
        if (_visible)
            Redraw();
    }

    /// <summary>Sync with the list; the panel calls it after each layout pass.</summary>
    public void Update(int totalHeight, int viewportHeight, int scrollOffset, bool pointerNearby)
    {
        bool changed = totalHeight != _totalHeight || viewportHeight != _viewportHeight || scrollOffset != _scrollOffset;
        _totalHeight = totalHeight;
        _viewportHeight = viewportHeight;
        _scrollOffset = scrollOffset;

        UpdateVisibility(pointerNearby);
        if (changed && _visible)
            Redraw();
    }

    public void UpdateVisibility(bool pointerNearby)
    {
        bool want = (pointerNearby || _dragging) && _totalHeight > _viewportHeight;
        if (want == _visible)
            return;
        _visible = want;
        if (want)
            Redraw();
        PInvoke.ShowWindow(_hwnd, want ? SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE : SHOW_WINDOW_CMD.SW_HIDE);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static LRESULT StaticWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (msg == PInvoke.WM_NCCREATE)
                WindowRef.Bind(hwnd, lParam);

            var self = WindowRef.Get(hwnd) as ScrollBarWindow;
            var result = self?.HandleMessage(hwnd, msg, wParam, lParam)
                ?? PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);

            if (msg == PInvoke.WM_NCDESTROY)
                WindowRef.Release(hwnd);
            return result;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ScrollBar WndProc exception: {ex}");
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }
    }

    LRESULT HandleMessage(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        switch (msg)
        {
            case PInvoke.WM_NCCREATE:
                _hwnd = hwnd;
                break;

            case PInvoke.WM_DESTROY:
                DestroySurface();
                _hwnd = default;
                return new LRESULT(0);

            case PInvoke.WM_NCHITTEST:
            {
                // A click on a close button goes through the scrollbar to the panel
                var pt = new System.Drawing.Point((short)(lParam.Value & 0xFFFF), (short)((lParam.Value >> 16) & 0xFFFF));
                PInvoke.ScreenToClient(_panel.Handle, ref pt);
                if (_panel.IsOverCloseButton(pt.X, pt.Y))
                    return new LRESULT(unchecked((nint)(int)PInvoke.HTTRANSPARENT));
                return new LRESULT((nint)PInvoke.HTCLIENT);
            }

            case PInvoke.WM_MOUSEACTIVATE:
                return new LRESULT((nint)PInvoke.MA_NOACTIVATE);

            case PInvoke.WM_LBUTTONDOWN:
            {
                int y = (short)((lParam.Value >> 16) & 0xFFFF);
                var (thumbTop, thumbHeight) = ThumbMetrics();
                // On the thumb: drag from the grab point; on the track: jump, centred
                _dragAnchor = (y >= thumbTop && y < thumbTop + thumbHeight) ? y - thumbTop : thumbHeight / 2;
                _dragging = true;
                PInvoke.SetCapture(hwnd);
                DragTo(y, thumbHeight);
                Redraw();
                return new LRESULT(0);
            }

            case PInvoke.WM_MOUSEMOVE:
            {
                if (_dragging)
                {
                    int y = (short)((lParam.Value >> 16) & 0xFFFF);
                    var (_, thumbHeight) = ThumbMetrics();
                    DragTo(y, thumbHeight);
                }
                _panel.PointerSeen();
                // Otherwise we'd never learn the mouse left the scrollbar beyond the panel
                var tme = new TRACKMOUSEEVENT
                {
                    cbSize = (uint)sizeof(TRACKMOUSEEVENT),
                    dwFlags = TRACKMOUSEEVENT_FLAGS.TME_LEAVE,
                    hwndTrack = hwnd,
                };
                PInvoke.TrackMouseEvent(ref tme);
                return new LRESULT(0);
            }

            case PInvoke.WM_MOUSELEAVE:
                _panel.PointerMaybeGone();
                return new LRESULT(0);

            case PInvoke.WM_LBUTTONUP:
            case PInvoke.WM_CAPTURECHANGED:
                if (_dragging)
                {
                    _dragging = false;
                    if (msg == PInvoke.WM_LBUTTONUP)
                        PInvoke.ReleaseCapture();
                    Redraw();
                    _panel.PointerMaybeGone(); // the pointer may have left the panel during the drag
                }
                return new LRESULT(0);
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    void DragTo(int y, int thumbHeight)
    {
        int span = _height - thumbHeight;
        if (span <= 0)
            return;
        double frac = Math.Clamp((y - _dragAnchor) / (double)span, 0.0, 1.0);
        _panel.SetScrollOffset((int)Math.Round(frac * (_totalHeight - _viewportHeight)));
    }

    (int Top, int Height) ThumbMetrics()
    {
        if (_totalHeight <= _viewportHeight || _height <= 0)
            return (0, _height);

        int height = Math.Clamp((int)((long)_height * _viewportHeight / _totalHeight), Math.Min(_minThumbPx, _height), _height);
        int top = (int)((long)(_height - height) * _scrollOffset / (_totalHeight - _viewportHeight));
        return (top, height);
    }

    /// <summary>Redraw the per-pixel-alpha surface and hand it to the compositor.</summary>
    void Redraw()
    {
        if (_width <= 0 || _height <= 0)
            return;
        EnsureSurface();

        uint bodyPixel = _dragging ? ThumbBodyDragPixel : ThumbBodyPixel;
        var (thumbTop, thumbHeight) = ThumbMetrics();
        int border = Math.Max(1, _width / 12); // the thumb's dark rim
        int thumbBottom = Math.Min(thumbTop + thumbHeight, _height);

        uint* px = _bits;
        int total = _width * _height;
        for (int i = 0; i < total; i++)
            px[i] = TrackPixel;
        for (int y = thumbTop; y < thumbBottom; y++)
        {
            bool edgeRow = y < thumbTop + border || y >= thumbBottom - border;
            uint* row = _bits + (long)y * _width;
            for (int x = 0; x < _width; x++)
            {
                bool edgeCol = x < border || x >= _width - border;
                row[x] = edgeRow || edgeCol ? ThumbBorderPixel : bodyPixel;
            }
        }

        var size = new SIZE { cx = _width, cy = _height };
        var srcPoint = new System.Drawing.Point(0, 0);
        var blend = new BLENDFUNCTION
        {
            BlendOp = (byte)PInvoke.AC_SRC_OVER,
            SourceConstantAlpha = 255,
            AlphaFormat = (byte)PInvoke.AC_SRC_ALPHA,
        };
        PInvoke.UpdateLayeredWindow(_hwnd, default, null, &size, _dibDc, &srcPoint,
            default, &blend, UPDATE_LAYERED_WINDOW_FLAGS.ULW_ALPHA);
    }

    void EnsureSurface()
    {
        if (_dibDc != default && _surfaceWidth == _width && _surfaceHeight == _height)
            return;

        DestroySurface();

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(BITMAPINFOHEADER),
                biWidth = _width,
                biHeight = -_height, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            },
        };

        void* bits;
        _dib = PInvoke.CreateDIBSection(default, &bmi, DIB_USAGE.DIB_RGB_COLORS, &bits, default, 0);
        _bits = (uint*)bits;
        _dibDc = PInvoke.CreateCompatibleDC(default);
        _dibOld = PInvoke.SelectObject(_dibDc, (HGDIOBJ)_dib.Value);
        _surfaceWidth = _width;
        _surfaceHeight = _height;
    }

    void DestroySurface()
    {
        if (_dibDc == default)
            return;
        PInvoke.SelectObject(_dibDc, _dibOld);
        PInvoke.DeleteObject((HGDIOBJ)_dib.Value);
        PInvoke.DeleteDC(_dibDc);
        _dibDc = default;
        _bits = null;
    }
}

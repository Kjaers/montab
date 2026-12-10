using Montab.App;
using Montab.Config;
using Montab.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.UI;

/// <summary>
/// GDI rendering of the panel. The backbuffer, font and sizes are cached and
/// recreated only when the window size or DPI changes:
/// nothing is allocated in an ordinary frame.
/// </summary>
internal sealed unsafe class Renderer : IDisposable
{
    // COLORREF = 0x00BBGGRR
    static readonly COLORREF Background = new(0x001E1E1E);
    static readonly COLORREF StripFill = new(0x002D2D2D);
    static readonly COLORREF StripActiveFill = new(0x003A3A3A);
    static readonly COLORREF Accent = new(0x00D47800);     // #0078D4
    static readonly COLORREF CloseHover = new(0x002311E8); // #E81123
    static readonly COLORREF TextColor = new(0x00E0E0E0);
    static readonly COLORREF TextDimColor = new(0x00909090);
    static readonly COLORREF White = new(0x00FFFFFF);
    static readonly COLORREF AccentText = new(0x00FFC24C); // #4CC2FF — accent readable on dark

    readonly HBRUSH _bgBrush = PInvoke.CreateSolidBrush(Background);
    readonly HBRUSH _stripBrush = PInvoke.CreateSolidBrush(StripFill);
    readonly HBRUSH _stripActiveBrush = PInvoke.CreateSolidBrush(StripActiveFill);
    readonly HBRUSH _accentBrush = PInvoke.CreateSolidBrush(Accent);
    readonly HBRUSH _frameBrush = PInvoke.CreateSolidBrush(new COLORREF(0x00404040));
    readonly HBRUSH _closeHoverBrush = PInvoke.CreateSolidBrush(CloseHover);
    readonly HBRUSH _dragFillBrush = PInvoke.CreateSolidBrush(new COLORREF(0x004A4A4A));
    readonly HBRUSH _dragFrameBrush = PInvoke.CreateSolidBrush(new COLORREF(0x00909090));

    // Cache for the current DPI
    uint _dpi;
    HFONT _font;
    HFONT _iconFont;
    HFONT _groupFont;   // group header name: semibold
    HFONT _chevronFont; // group header chevron: small MDL2 glyph
    // Clock in the auto-hide taskbar strip, sized to the strip's height
    HFONT _clockTimeFont, _clockDateFont;
    int _clockFontsFor;
    int _iconSize, _pad, _gripDot, _gripGap, _header, _footer, _thinBorder, _thickBorder;

    // Backbuffer cache for the current client area size. A 32bpp top-down DIB
    // section rather than a device bitmap: the privacy blur needs direct pixel access.
    HDC _memDc;
    HBITMAP _memBmp;
    HGDIOBJ _memOldBmp;
    uint* _bits;
    int _bufWidth, _bufHeight;
    int _blurRadius;
    uint[] _blurScratch = [];

    public void Paint(HWND hwnd, IReadOnlyList<LayoutItem> layout, HWND activeWindow, uint dpi,
        WindowItem? hoverClose = null, WindowItem? dragged = null,
        FooterButton footerHover = FooterButton.None, bool protect = false, WindowItem? revealed = null,
        IReadOnlyList<GroupHeaderLayout>? headers = null, GroupSettings? hoverHeader = null,
        int bottomInset = 0, string? clockTime = null, string? clockDate = null)
    {
        SetDpi(dpi);

        HDC hdc = PInvoke.BeginPaint(hwnd, out PAINTSTRUCT ps);
        try
        {
            PInvoke.GetClientRect(hwnd, out RECT client);
            int width = client.right - client.left;
            int height = client.bottom - client.top;
            if (width <= 0 || height <= 0)
                return;

            EnsureBackbuffer(hdc, width, height);
            PInvoke.SelectObject(_memDc, (HGDIOBJ)_font.Value);

            PInvoke.FillRect(_memDc, in client, _bgBrush);

            if (headers is not null)
            {
                foreach (var groupHeader in headers)
                {
                    if (groupHeader.Bounds.bottom >= client.top && groupHeader.Bounds.top <= client.bottom)
                        DrawGroupHeader(groupHeader, groupHeader.Group == hoverHeader);
                }
            }

            foreach (var li in layout)
            {
                if (li.Bounds.bottom < client.top || li.Bounds.top > client.bottom)
                    continue;

                bool isActive = li.Window.Hwnd == activeWindow;
                bool isDragged = li.Window == dragged;
                // Screen share protection: every title blurred except the row under the pointer
                DrawLabel(li, isActive, li.Window == hoverClose, isDragged, blurTitle: protect && li.Window != revealed);
                if (!li.IsStrip && li.Window.NoKeptImage)
                    DrawNoKeptImage(li);
                // After the label: the frame's top edge sits on the label's top pixels (see DrawOutline).
                // Live tiles always get a frame; a strip only when it is the active
                // window (compact mode), so the taskbar shows which one has focus.
                if (!li.IsStrip || isActive)
                    DrawOutline(li.Bounds, isActive ? _accentBrush : _frameBrush, isActive ? _thickBorder : _thinBorder);
                if (isDragged)
                    DrawOutline(li.Bounds, _dragFrameBrush, _thickBorder);
            }

            // Header and footer stay fixed; drawn last so scrolled items slide beneath them
            var header = new RECT { left = client.left, top = client.top, right = client.right, bottom = client.top + _header };
            PInvoke.FillRect(_memDc, in header, _bgBrush);
            DrawHeaderGrip(client);
            // Footer sits above the auto-hide taskbar's slot; the slot is plain background
            // (rows scrolled down there are painted over) — the taskbar slides over it
            var content = client with { bottom = Math.Max(client.top, client.bottom - bottomInset) };
            DrawFooter(content, footerHover, protect);
            if (bottomInset > 0)
            {
                var slot = client with { top = content.bottom };
                PInvoke.FillRect(_memDc, in slot, _bgBrush);
                if (clockTime is not null)
                    DrawClock(slot, clockTime, clockDate ?? "");
            }

            PInvoke.BitBlt(hdc, 0, 0, width, height, _memDc, 0, 0, ROP_CODE.SRCCOPY);
        }
        finally
        {
            PInvoke.EndPaint(hwnd, in ps);
        }
    }

    /// <summary>The grip "handle" at the top: drag it to move the panel to another display/edge.</summary>
    void DrawHeaderGrip(RECT client)
    {
        int centerX = (client.left + client.right) / 2;
        int y = (_header - _gripDot) / 2;

        for (int i = -2; i <= 2; i++)
        {
            int x = centerX + i * _gripGap - _gripDot / 2;
            var r = new RECT { left = x, top = y, right = x + _gripDot, bottom = y + _gripDot };
            PInvoke.FillRect(_memDc, in r, _frameBrush);
        }
    }

    /// <summary>
    /// Time (larger) over date (dimmer), centred in the auto-hide taskbar's strip. Font sizes
    /// follow the strip's height (the taskbar's thickness), not the UI scale; a strip too
    /// short for two lines shows the time only.
    /// </summary>
    void DrawClock(RECT slot, string time, string date)
    {
        int h = slot.bottom - slot.top;
        if (h <= 0)
            return;
        EnsureClockFonts(h);
        bool twoLines = date.Length > 0 && h >= 28;
        const DRAW_TEXT_FORMAT Line = DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER |
                                      DRAW_TEXT_FORMAT.DT_CENTER | DRAW_TEXT_FORMAT.DT_END_ELLIPSIS |
                                      DRAW_TEXT_FORMAT.DT_NOPREFIX;

        var timeRect = twoLines
            ? slot with { top = slot.top + h * 8 / 100, bottom = slot.top + h * 56 / 100 }
            : slot;
        PInvoke.SelectObject(_memDc, (HGDIOBJ)_clockTimeFont.Value);
        PInvoke.SetTextColor(_memDc, TextColor);
        fixed (char* t = time)
            PInvoke.DrawText(_memDc, t, time.Length, &timeRect, Line);

        if (twoLines)
        {
            var dateRect = slot with { top = slot.top + h * 54 / 100, bottom = slot.bottom - h * 8 / 100 };
            PInvoke.SelectObject(_memDc, (HGDIOBJ)_clockDateFont.Value);
            PInvoke.SetTextColor(_memDc, TextDimColor);
            fixed (char* d = date)
                PInvoke.DrawText(_memDc, d, date.Length, &dateRect, Line);
        }
        PInvoke.SelectObject(_memDc, (HGDIOBJ)_font.Value);
    }

    void EnsureClockFonts(int slotHeight)
    {
        if (slotHeight == _clockFontsFor && _clockTimeFont != default)
            return;
        _clockFontsFor = slotHeight;
        DeleteClockFonts();
        _clockTimeFont = MakeUiFont(-Math.Max(9, slotHeight * 36 / 100), 600);
        _clockDateFont = MakeUiFont(-Math.Max(8, slotHeight * 26 / 100), 400);
    }

    static HFONT MakeUiFont(int height, int weight) => PInvoke.CreateFont(
        height, 0, 0, 0, weight, 0, 0, 0,
        FONT_CHARSET.DEFAULT_CHARSET,
        FONT_OUTPUT_PRECISION.OUT_DEFAULT_PRECIS,
        FONT_CLIP_PRECISION.CLIP_DEFAULT_PRECIS,
        FONT_QUALITY.CLEARTYPE_QUALITY,
        0, "Segoe UI");

    void DeleteClockFonts()
    {
        if (_clockTimeFont != default)
            PInvoke.DeleteObject((HGDIOBJ)_clockTimeFont.Value);
        if (_clockDateFont != default)
            PInvoke.DeleteObject((HGDIOBJ)_clockDateFont.Value);
        _clockTimeFont = _clockDateFont = default;
    }

    /// <summary>Group header: chevron (collapsed ›, expanded ⌄), name, window count; underlined.</summary>
    void DrawGroupHeader(GroupHeaderLayout header, bool hover)
    {
        var r = header.Bounds;
        if (hover)
            PInvoke.FillRect(_memDc, in r, _stripBrush);
        var line = r with { top = r.bottom - _thinBorder };
        PInvoke.FillRect(_memDc, in line, _frameBrush);

        int square = r.bottom - r.top;
        var chevron = r with { right = r.left + square };
        PInvoke.SelectObject(_memDc, (HGDIOBJ)_chevronFont.Value);
        PInvoke.SetTextColor(_memDc, hover ? TextColor : TextDimColor);
        // Segoe MDL2 Assets: E76C = ChevronRight, E70D = ChevronDown
        fixed (char* g = header.Group.Collapsed ? "" : "")
        {
            PInvoke.DrawText(_memDc, g, 1, &chevron,
                DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER |
                DRAW_TEXT_FORMAT.DT_CENTER | DRAW_TEXT_FORMAT.DT_NOPREFIX);
        }

        PInvoke.SelectObject(_memDc, (HGDIOBJ)_font.Value);
        string count = header.Count.ToString();
        var countRect = r with { left = r.right - 3 * square, right = r.right - _pad };
        fixed (char* c = count)
        {
            PInvoke.DrawText(_memDc, c, count.Length, &countRect,
                DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER |
                DRAW_TEXT_FORMAT.DT_RIGHT | DRAW_TEXT_FORMAT.DT_NOPREFIX);
        }

        PInvoke.SelectObject(_memDc, (HGDIOBJ)_groupFont.Value);
        PInvoke.SetTextColor(_memDc, TextColor);
        string name = Strings.GroupName(header.Group);
        var nameRect = r with { left = chevron.right, right = countRect.left };
        fixed (char* n = name)
        {
            PInvoke.DrawText(_memDc, n, name.Length, &nameRect,
                DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER |
                DRAW_TEXT_FORMAT.DT_END_ELLIPSIS | DRAW_TEXT_FORMAT.DT_NOPREFIX);
        }
        PInvoke.SelectObject(_memDc, (HGDIOBJ)_font.Value);
    }

    /// <summary>
    /// Footer, two rows of two buttons: new browser window (globe) and new File Explorer
    /// window (folder) on top; screen share protection (eye) and settings (cog) below. The
    /// eye turns accent-coloured while protection is on.
    /// </summary>
    void DrawFooter(RECT client, FooterButton hover, bool protect)
    {
        var bar = new RECT { left = client.left, top = client.bottom - _footer, right = client.right, bottom = client.bottom };
        PInvoke.FillRect(_memDc, in bar, _bgBrush);

        PInvoke.SelectObject(_memDc, (HGDIOBJ)_iconFont.Value);
        // Segoe MDL2 Assets: F0E2 = four squares (Start), E774 = Globe, ED25 = OpenFolderHorizontal
        DrawFooterButton(LayoutEngine.FooterButtonRect(client, _footer, FooterButton.Start),
            "\uF0E2", hover == FooterButton.Start, active: false);
        DrawFooterButton(LayoutEngine.FooterButtonRect(client, _footer, FooterButton.Browser),
            "\uE774", hover == FooterButton.Browser, active: false);
        DrawFooterButton(LayoutEngine.FooterButtonRect(client, _footer, FooterButton.Explorer),
            "\uED25", hover == FooterButton.Explorer, active: false);
        // Segoe MDL2 Assets: E890 = View (eye), ED1A = Hide (crossed-out eye), E713 = Settings
        DrawFooterButton(LayoutEngine.FooterButtonRect(client, _footer, FooterButton.Privacy),
            protect ? "" : "", hover == FooterButton.Privacy, protect);
        DrawFooterButton(LayoutEngine.FooterButtonRect(client, _footer, FooterButton.Settings),
            "", hover == FooterButton.Settings, active: false);
        PInvoke.SelectObject(_memDc, (HGDIOBJ)_font.Value);

        var line = bar with { bottom = bar.top + _thinBorder };
        PInvoke.FillRect(_memDc, in line, _frameBrush);
    }

    void DrawFooterButton(RECT r, string glyph, bool hover, bool active)
    {
        if (hover)
            PInvoke.FillRect(_memDc, in r, _stripActiveBrush);
        PInvoke.SetTextColor(_memDc, active ? AccentText : hover ? TextColor : TextDimColor);
        fixed (char* g = glyph)
        {
            PInvoke.DrawText(_memDc, g, glyph.Length, &r,
                DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER |
                DRAW_TEXT_FORMAT.DT_CENTER | DRAW_TEXT_FORMAT.DT_NOPREFIX);
        }
    }

    /// <summary>
    /// Box blur, three passes (close to a gaussian), of one rectangle of the backbuffer,
    /// in place. Applied to a title right after it is drawn, so it reads as a smudge.
    /// </summary>
    void Blur(RECT r)
    {
        int x0 = Math.Max(0, r.left), y0 = Math.Max(0, r.top);
        int x1 = Math.Min(_bufWidth, r.right), y1 = Math.Min(_bufHeight, r.bottom);
        int w = x1 - x0, h = y1 - y0;
        if (w <= 0 || h <= 0 || _bits is null)
            return;

        PInvoke.GdiFlush(); // GDI may still be batching the text we're about to read
        int n = w * h;
        if (_blurScratch.Length < 2 * n)
            _blurScratch = new uint[2 * n];

        fixed (uint* scratch = _blurScratch)
        {
            uint* a = scratch, b = scratch + n;
            for (int y = 0; y < h; y++)
                new ReadOnlySpan<uint>(_bits + (long)(y0 + y) * _bufWidth + x0, w).CopyTo(new Span<uint>(a + y * w, w));

            for (int pass = 0; pass < 3; pass++)
            {
                BoxBlur(a, b, w, h, _blurRadius, horizontal: true);
                BoxBlur(b, a, w, h, _blurRadius, horizontal: false);
            }

            for (int y = 0; y < h; y++)
                new ReadOnlySpan<uint>(a + y * w, w).CopyTo(new Span<uint>(_bits + (long)(y0 + y) * _bufWidth + x0, w));
        }
    }

    /// <summary>One sliding-window box blur pass along rows or columns; edges are clamped.</summary>
    static void BoxBlur(uint* src, uint* dst, int w, int h, int radius, bool horizontal)
    {
        int lines = horizontal ? h : w;
        int length = horizontal ? w : h;
        int step = horizontal ? 1 : w;
        int window = 2 * radius + 1;

        for (int line = 0; line < lines; line++)
        {
            uint* s = src + (horizontal ? line * w : line);
            uint* d = dst + (horizontal ? line * w : line);

            int sr = 0, sg = 0, sb = 0;
            for (int i = -radius; i <= radius; i++)
            {
                uint p = s[Math.Clamp(i, 0, length - 1) * step];
                sr += (int)((p >> 16) & 0xFF);
                sg += (int)((p >> 8) & 0xFF);
                sb += (int)(p & 0xFF);
            }

            for (int i = 0; i < length; i++)
            {
                d[i * step] = (uint)((sr / window) << 16 | (sg / window) << 8 | (sb / window));
                uint leaving = s[Math.Clamp(i - radius, 0, length - 1) * step];
                uint entering = s[Math.Clamp(i + radius + 1, 0, length - 1) * step];
                sr += (int)((entering >> 16) & 0xFF) - (int)((leaving >> 16) & 0xFF);
                sg += (int)((entering >> 8) & 0xFF) - (int)((leaving >> 8) & 0xFF);
                sb += (int)(entering & 0xFF) - (int)(leaving & 0xFF);
            }
        }
    }

    /// <summary>
    /// One frame around the "title + preview" block. Sides and bottom are drawn outward
    /// from bounds — inside, DWM composites the preview over our GDI. The top edge is drawn
    /// inward, over the label (plain GDI), so a row's top never moves when it expands into
    /// a preview or becomes active: everything grows downward and sideways only.
    /// </summary>
    void DrawOutline(RECT bounds, HBRUSH brush, int border)
    {
        var frame = new RECT
        {
            left = bounds.left - border,
            top = bounds.top,
            right = bounds.right + border,
            bottom = bounds.bottom + border,
        };
        for (int i = 0; i < border; i++)
        {
            PInvoke.FrameRect(_memDc, in frame, brush);
            frame.left++; frame.top++; frame.right--; frame.bottom--;
        }
    }

    /// <summary>
    /// Stand-in for a minimized window Windows kept no image of (DWM would show a white
    /// placeholder): the app icon, large, over a short explanation.
    /// </summary>
    void DrawNoKeptImage(LayoutItem li)
    {
        var area = LayoutEngine.FitRect(li.Preview, li.Window.Aspect);
        PInvoke.FillRect(_memDc, in area, _stripBrush);

        int icon = Math.Min(_iconSize * 2, Math.Max(0, area.bottom - area.top - 2 * _pad));
        var text = new RECT { left = area.left + _pad, right = area.right - _pad, top = 0, bottom = 0 };
        string note = Strings.NoKeptImage;
        int textH;
        fixed (char* p = note)
        {
            PInvoke.DrawText(_memDc, p, note.Length, &text,
                DRAW_TEXT_FORMAT.DT_CALCRECT | DRAW_TEXT_FORMAT.DT_WORDBREAK | DRAW_TEXT_FORMAT.DT_NOPREFIX);
            textH = text.bottom - text.top;
            text.left = area.left + _pad;
            text.right = area.right - _pad;
            // Icon and text centred as one block; the text drops out if the preview is too short
            bool fits = icon + _pad + textH <= area.bottom - area.top - 2 * _pad;
            int block = fits ? icon + _pad + textH : icon;
            int top = area.top + (area.bottom - area.top - block) / 2;
            if (li.Window.Icon != default && icon > 0)
                PInvoke.DrawIconEx(_memDc, (area.left + area.right - icon) / 2, top, li.Window.Icon,
                    icon, icon, 0, default, DI_FLAGS.DI_NORMAL);
            if (fits)
            {
                text.top = top + icon + _pad;
                text.bottom = text.top + textH;
                PInvoke.SetTextColor(_memDc, TextDimColor);
                PInvoke.DrawText(_memDc, p, note.Length, &text,
                    DRAW_TEXT_FORMAT.DT_CENTER | DRAW_TEXT_FORMAT.DT_WORDBREAK | DRAW_TEXT_FORMAT.DT_NOPREFIX);
            }
        }
    }

    void DrawLabel(LayoutItem li, bool isActive, bool closeHover, bool isDragged, bool blurTitle)
    {
        RECT r = li.Label;
        PInvoke.FillRect(_memDc, in r, isDragged ? _dragFillBrush : isActive ? _stripActiveBrush : _stripBrush);

        int iconX = r.left + _pad;
        int iconY = r.top + (r.bottom - r.top - _iconSize) / 2;
        if (li.Window.Icon != default)
            PInvoke.DrawIconEx(_memDc, iconX, iconY, li.Window.Icon, _iconSize, _iconSize, 0, default, DI_FLAGS.DI_NORMAL);

        var close = LayoutEngine.CloseRect(r);

        // Dim text marks minimized windows (in compact mode open windows are strips too)
        PInvoke.SetTextColor(_memDc, li.Window.IsMinimized ? TextDimColor : TextColor);
        var textRect = new RECT
        {
            left = iconX + _iconSize + _pad,
            top = r.top,
            right = close.left - _pad,
            bottom = r.bottom,
        };
        string title = li.Window.DisplayTitle;
        fixed (char* p = title)
        {
            PInvoke.DrawText(_memDc, p, title.Length, &textRect,
                DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER |
                DRAW_TEXT_FORMAT.DT_END_ELLIPSIS | DRAW_TEXT_FORMAT.DT_NOPREFIX);
        }
        if (blurTitle)
            Blur(textRect);

        // The app's close button
        if (closeHover)
            PInvoke.FillRect(_memDc, in close, _closeHoverBrush);
        PInvoke.SetTextColor(_memDc, closeHover ? White : TextDimColor);
        fixed (char* x = "✕")
        {
            PInvoke.DrawText(_memDc, x, 1, &close,
                DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER |
                DRAW_TEXT_FORMAT.DT_CENTER | DRAW_TEXT_FORMAT.DT_NOPREFIX);
        }
    }

    void SetDpi(uint dpi)
    {
        if (dpi == _dpi)
            return;
        _dpi = dpi;

        _iconSize = LayoutEngine.Scale(14, dpi);
        _pad = LayoutEngine.Scale(5, dpi);
        _gripDot = Math.Max(2, LayoutEngine.Scale(2, dpi));
        _gripGap = LayoutEngine.Scale(6, dpi);
        _header = LayoutEngine.Scale(LayoutEngine.HeaderLogical, dpi);
        _footer = LayoutEngine.Scale(LayoutEngine.FooterLogical, dpi);
        _blurRadius = Math.Max(2, LayoutEngine.Scale(3, dpi));
        _thinBorder = LayoutEngine.Scale(1, dpi);
        _thickBorder = LayoutEngine.Scale(2, dpi);

        if (_font != default)
            PInvoke.DeleteObject((HGDIOBJ)_font.Value);
        _font = PInvoke.CreateFont(
            -LayoutEngine.Scale(10, dpi), 0, 0, 0,
            400 /* FW_NORMAL */, 0, 0, 0,
            FONT_CHARSET.DEFAULT_CHARSET,
            FONT_OUTPUT_PRECISION.OUT_DEFAULT_PRECIS,
            FONT_CLIP_PRECISION.CLIP_DEFAULT_PRECIS,
            FONT_QUALITY.CLEARTYPE_QUALITY,
            0, "Segoe UI");

        if (_iconFont != default)
            PInvoke.DeleteObject((HGDIOBJ)_iconFont.Value);
        _iconFont = PInvoke.CreateFont(
            -LayoutEngine.Scale(14, dpi), 0, 0, 0,
            400 /* FW_NORMAL */, 0, 0, 0,
            FONT_CHARSET.DEFAULT_CHARSET,
            FONT_OUTPUT_PRECISION.OUT_DEFAULT_PRECIS,
            FONT_CLIP_PRECISION.CLIP_DEFAULT_PRECIS,
            FONT_QUALITY.CLEARTYPE_QUALITY,
            0, "Segoe MDL2 Assets");

        if (_groupFont != default)
            PInvoke.DeleteObject((HGDIOBJ)_groupFont.Value);
        _groupFont = PInvoke.CreateFont(
            -LayoutEngine.Scale(10, dpi), 0, 0, 0,
            600 /* FW_SEMIBOLD */, 0, 0, 0,
            FONT_CHARSET.DEFAULT_CHARSET,
            FONT_OUTPUT_PRECISION.OUT_DEFAULT_PRECIS,
            FONT_CLIP_PRECISION.CLIP_DEFAULT_PRECIS,
            FONT_QUALITY.CLEARTYPE_QUALITY,
            0, "Segoe UI");

        if (_chevronFont != default)
            PInvoke.DeleteObject((HGDIOBJ)_chevronFont.Value);
        _chevronFont = PInvoke.CreateFont(
            -LayoutEngine.Scale(9, dpi), 0, 0, 0,
            400 /* FW_NORMAL */, 0, 0, 0,
            FONT_CHARSET.DEFAULT_CHARSET,
            FONT_OUTPUT_PRECISION.OUT_DEFAULT_PRECIS,
            FONT_CLIP_PRECISION.CLIP_DEFAULT_PRECIS,
            FONT_QUALITY.CLEARTYPE_QUALITY,
            0, "Segoe MDL2 Assets");
    }

    void EnsureBackbuffer(HDC hdc, int width, int height)
    {
        if (_memDc != default && width == _bufWidth && height == _bufHeight)
            return;

        DisposeBackbuffer();
        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(BITMAPINFOHEADER),
                biWidth = width,
                biHeight = -height, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            },
        };
        void* bits;
        _memDc = PInvoke.CreateCompatibleDC(hdc);
        _memBmp = PInvoke.CreateDIBSection(hdc, &bmi, DIB_USAGE.DIB_RGB_COLORS, &bits, default, 0);
        _bits = (uint*)bits;
        _memOldBmp = PInvoke.SelectObject(_memDc, (HGDIOBJ)_memBmp.Value);
        PInvoke.SetBkMode(_memDc, BACKGROUND_MODE.TRANSPARENT);
        _bufWidth = width;
        _bufHeight = height;
    }

    void DisposeBackbuffer()
    {
        if (_memDc == default)
            return;
        PInvoke.SelectObject(_memDc, _memOldBmp);
        PInvoke.DeleteObject((HGDIOBJ)_memBmp.Value);
        PInvoke.DeleteDC(_memDc);
        _memDc = default;
        _bits = null;
    }

    public void Dispose()
    {
        DisposeBackbuffer();
        PInvoke.DeleteObject((HGDIOBJ)_bgBrush.Value);
        PInvoke.DeleteObject((HGDIOBJ)_stripBrush.Value);
        PInvoke.DeleteObject((HGDIOBJ)_stripActiveBrush.Value);
        PInvoke.DeleteObject((HGDIOBJ)_accentBrush.Value);
        PInvoke.DeleteObject((HGDIOBJ)_frameBrush.Value);
        PInvoke.DeleteObject((HGDIOBJ)_closeHoverBrush.Value);
        PInvoke.DeleteObject((HGDIOBJ)_dragFillBrush.Value);
        PInvoke.DeleteObject((HGDIOBJ)_dragFrameBrush.Value);
        if (_font != default)
            PInvoke.DeleteObject((HGDIOBJ)_font.Value);
        if (_iconFont != default)
            PInvoke.DeleteObject((HGDIOBJ)_iconFont.Value);
        if (_groupFont != default)
            PInvoke.DeleteObject((HGDIOBJ)_groupFont.Value);
        if (_chevronFont != default)
            PInvoke.DeleteObject((HGDIOBJ)_chevronFont.Value);
        DeleteClockFonts();
    }
}

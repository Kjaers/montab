using Montab.Core;
using Montab.UI;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Montab.Thumbs;

/// <summary>
/// Owns the DWM thumbnails: registers them for visible live tiles, unregisters
/// them for strips and those scrolled out of the viewport (virtualization: off
/// screen a preview costs nothing). One Sync after every layout pass.
/// </summary>
internal sealed unsafe class ThumbnailManager(HWND panel) : IDisposable
{
    readonly HWND _panel = panel;
    readonly Dictionary<HWND, ThumbState> _thumbs = [];
    readonly HashSet<HWND> _wanted = [];
    readonly List<HWND> _stale = [];

    struct ThumbState
    {
        public nint Thumb;
        public bool CustomSource; // rcSource is set (zoom>1)
    }

    /// <summary>Dimming of the active window's preview (255 = opaque).</summary>
    const byte ActiveOpacity = 110;

    /// <param name="viewport">
    /// Visible part of the list (between the fixed header and footer). DWM draws thumbnails
    /// over the panel's own painting, so a preview partly scrolled under the header or footer
    /// is cropped to the viewport — otherwise it would cover them.
    /// </param>
    /// <returns>
    /// true — a minimized window's preview turned out to have different proportions than the
    /// layout assumed (now corrected in its Aspect); the caller should lay out again.
    /// </returns>
    public bool Sync(IReadOnlyList<LayoutItem> layout, RECT viewport, HWND activeWindow)
    {
        _wanted.Clear();
        bool aspectChanged = false;

        foreach (var li in layout)
        {
            if (li.IsStrip)
                continue;

            var dest = LayoutEngine.FitRect(li.Preview, li.Window.Aspect);
            int visibleTop = Math.Max(dest.top, viewport.top);
            int visibleBottom = Math.Min(dest.bottom, viewport.bottom);
            if (visibleBottom <= visibleTop)
                continue; // outside the viewport: no stream needed
            bool clipped = visibleTop > dest.top || visibleBottom < dest.bottom;

            HWND source = li.Window.Hwnd;
            _wanted.Add(source);

            bool wantCustomSource = li.Window.Zoom > 1.001 || clipped;

            if (_thumbs.TryGetValue(source, out var state) && state.CustomSource && !wantCustomSource)
            {
                // rcSource can't be reset (DWM flags only add), so the thumbnail is
                // recreated for DWM to track the source window's size by itself again.
                PInvoke.DwmUnregisterThumbnail(state.Thumb);
                _thumbs.Remove(source);
                state = default;
            }

            if (state.Thumb == 0)
            {
                if (PInvoke.DwmRegisterThumbnail(_panel, source, out nint created).Failed)
                    continue;
                state = new ThumbState { Thumb = created };
                _thumbs[source] = state;
            }

            // A minimized window's client rect is the tiny iconic strip; the image DWM kept is
            // the whole window as it last looked — ask DWM for its size instead.
            bool minimized = li.Window.IsMinimized;
            int sourceW, sourceH;
            if (minimized)
            {
                PInvoke.DwmQueryThumbnailSourceSize(state.Thumb, out SIZE kept);
                sourceW = kept.cx;
                sourceH = kept.cy;
                li.Window.NoKeptImage = IsPlaceholder(source, sourceW, sourceH);
                if (li.Window.NoKeptImage)
                {
                    // The renderer draws the app icon in its place; keep the thumbnail
                    // registered but hidden, so a later Sync can look again cheaply
                    var hidden = new DWM_THUMBNAIL_PROPERTIES { dwFlags = PInvoke.DWM_TNP_VISIBLE, fVisible = false };
                    PInvoke.DwmUpdateThumbnailProperties(state.Thumb, &hidden);
                    continue;
                }
                if (sourceW > 0 && sourceH > 0)
                {
                    double aspect = (double)sourceW / sourceH;
                    if (aspect is >= 0.2 and <= 4.5 && Math.Abs(aspect - li.Window.Aspect) >= 0.01)
                    {
                        li.Window.Aspect = aspect;
                        aspectChanged = true;
                    }
                }
            }
            else
            {
                li.Window.NoKeptImage = false;
                PInvoke.GetClientRect(source, out RECT client);
                sourceW = client.right - client.left;
                sourceH = client.bottom - client.top;
            }

            RECT sourceRect = default;
            if (wantCustomSource)
            {
                sourceRect = ComputeSourceRect(li.Window, sourceW, sourceH);
                if (clipped)
                {
                    // Show only the matching vertical slice of the source
                    double scale = (sourceRect.bottom - sourceRect.top) / (double)(dest.bottom - dest.top);
                    int srcTop = sourceRect.top;
                    sourceRect.top = srcTop + (int)Math.Round((visibleTop - dest.top) * scale);
                    sourceRect.bottom = srcTop + (int)Math.Round((visibleBottom - dest.top) * scale);
                    dest.top = visibleTop;
                    dest.bottom = visibleBottom;
                }
            }

            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                // rcSource is set only when zoom>1: for a window in transitional geometry
                // (restoring from minimized) GetClientRect gives the "iconic" strip,
                // and a pinned rcSource would show it until the next event.
                dwFlags = PInvoke.DWM_TNP_RECTDESTINATION | PInvoke.DWM_TNP_VISIBLE |
                          PInvoke.DWM_TNP_OPACITY | PInvoke.DWM_TNP_SOURCECLIENTAREAONLY |
                          (wantCustomSource ? PInvoke.DWM_TNP_RECTSOURCE : 0),
                rcDestination = dest,
                rcSource = sourceRect,
                opacity = source == activeWindow ? ActiveOpacity : (byte)255,
                fVisible = true,
                // The kept image of a minimized window is the whole window, frame included
                fSourceClientAreaOnly = !minimized,
            };
            PInvoke.DwmUpdateThumbnailProperties(state.Thumb, &props);

            if (state.CustomSource != wantCustomSource)
            {
                state.CustomSource = wantCustomSource;
                _thumbs[source] = state;
            }
        }

        // Everything no longer needed (a strip, off screen, window closed): unregister.
        _stale.Clear();
        foreach (var (hwnd, state) in _thumbs)
        {
            if (_wanted.Contains(hwnd))
                continue;
            PInvoke.DwmUnregisterThumbnail(state.Thumb);
            _stale.Add(hwnd);
        }
        foreach (var hwnd in _stale)
            _thumbs.Remove(hwnd);
        return aspectChanged;
    }

    /// <summary>
    /// When Windows kept no image of a minimized window, DWM serves a small stock picture
    /// instead (200×125: a white-to-grey gradient with the app icon) that stretches into a
    /// blank white preview. A real kept image is the whole window at its own size.
    /// </summary>
    static bool IsPlaceholder(HWND source, int keptW, int keptH)
    {
        if (keptW <= 0 || keptH <= 0)
            return true;
        var placement = new WINDOWPLACEMENT { length = (uint)sizeof(WINDOWPLACEMENT) };
        if (!PInvoke.GetWindowPlacement(source, ref placement))
            return false;
        int normalW = placement.rcNormalPosition.right - placement.rcNormalPosition.left;
        int normalH = placement.rcNormalPosition.bottom - placement.rcNormalPosition.top;
        if (keptW == 200 && keptH == 125)
            return normalW != 200 || normalH != 125;
        return keptW * 2 < normalW && keptH * 2 < normalH;
    }

    /// <summary>
    /// The visible area of the source: the whole window at zoom=1, otherwise a 1/zoom piece
    /// around the normalized centre (Ctrl+zoom or the temporary hold zoom).
    /// </summary>
    static RECT ComputeSourceRect(WindowItem item, int sw, int sh)
    {
        double zoom = item.Zoom;
        if (sw <= 0 || sh <= 0 || zoom <= 1.001)
            return new RECT { left = 0, top = 0, right = Math.Max(sw, 1), bottom = Math.Max(sh, 1) };

        double visW = sw / zoom, visH = sh / zoom;
        double cx = Math.Clamp(item.CenterX * sw, visW / 2, sw - visW / 2);
        double cy = Math.Clamp(item.CenterY * sh, visH / 2, sh - visH / 2);

        return new RECT
        {
            left = (int)(cx - visW / 2),
            top = (int)(cy - visH / 2),
            right = (int)(cx + visW / 2),
            bottom = (int)(cy + visH / 2),
        };
    }

    public void Dispose()
    {
        foreach (var state in _thumbs.Values)
            PInvoke.DwmUnregisterThumbnail(state.Thumb);
        _thumbs.Clear();
    }
}

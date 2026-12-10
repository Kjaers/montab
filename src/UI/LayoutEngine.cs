using Montab.Config;
using Montab.Core;
using Windows.Win32.Foundation;

namespace Montab.UI;

/// <summary>
/// Footer buttons: Start | new browser window | new File Explorer window on top,
/// screen share protection | settings below.
/// </summary>
internal enum FooterButton
{
    None,
    Privacy,
    Settings,
    Browser,
    Explorer,
    Start,
}

internal readonly struct LayoutItem(WindowItem window, RECT bounds, RECT preview, RECT label, bool isStrip,
    GroupSettings? group)
{
    public readonly WindowItem Window = window;
    public readonly RECT Bounds = bounds;
    public readonly RECT Preview = preview;
    public readonly RECT Label = label;
    public readonly bool IsStrip = isStrip;
    /// <summary>Group the window is shown under (null: plain list) — drag-reorder stays within it.</summary>
    public readonly GroupSettings? Group = group;
}

/// <summary>A group's header row: chevron, name, window count. Click collapses, right-click reorders.</summary>
internal readonly struct GroupHeaderLayout(GroupSettings group, RECT bounds, int count)
{
    public readonly GroupSettings Group = group;
    public readonly RECT Bounds = bounds;
    public readonly int Count = count;
}

/// <summary>
/// Layout of the list: live tiles (preview at the source window's aspect + label)
/// and strips for minimized windows. All sizes are precomputed for the current DPI;
/// the layout list is reused between frames (zero allocations per frame).
/// </summary>
internal sealed class LayoutEngine
{
    /// <summary>Height of the "handle" at the top of the panel: drag it to move the panel to another display/edge.</summary>
    public const int HeaderLogical = 14;

    /// <summary>Height of the fixed footer at the bottom of the panel: two rows of buttons.</summary>
    public const int FooterLogical = 2 * FooterRowLogical;

    const int FooterRowLogical = 28;

    const int StripHeightLogical = 22;
    // Same as a row: expanding a row into a preview keeps its title exactly where it was,
    // and the preview grows downward only
    const int LabelHeightLogical = StripHeightLogical;
    const int GapLogical = 6;
    const int PaddingLogical = 8;
    const int MinPreviewHeightLogical = 48;
    const double MaxPreviewHeightFactor = 1.6; // no taller than 1.6× the width (very "portrait" windows)

    const int GroupHeaderLogical = 22;

    readonly List<LayoutItem> _result = [];
    readonly List<GroupHeaderLayout> _headers = [];

    // Sizes precomputed for the current DPI
    uint _dpi;
    int _header, _footer, _strip, _label, _gap, _padding, _minPreview, _groupHeader;

    public int TotalHeight { get; private set; }

    /// <summary>Group header rows of the last <see cref="Compute"/>.</summary>
    public IReadOnlyList<GroupHeaderLayout> Headers => _headers;

    public IReadOnlyList<LayoutItem> Compute(IReadOnlyList<PanelGroup> groups, RECT client, uint dpi, int scrollOffset)
    {
        SetDpi(dpi);
        _result.Clear();
        _headers.Clear();

        int width = client.right - client.left - 2 * _padding;
        if (width <= 0)
            return _result;

        int left = client.left + _padding;
        int y = _header + _padding - scrollOffset;
        bool any = false;

        foreach (var block in groups)
        {
            if (block.Group is { } group)
            {
                var header = new RECT { left = left, top = y, right = left + width, bottom = y + _groupHeader };
                _headers.Add(new GroupHeaderLayout(group, header, block.Items.Count));
                y = header.bottom + _gap;
                any = true;
                if (!group.Collapsed)
                    y = LayoutItems(block, left, width, y);
                y += _gap; // a little more air between groups
            }
            else
            {
                y = LayoutItems(block, left, width, y);
            }
            any |= block.Items.Count > 0;
        }

        // The fixed footer (settings cog) covers the bottom of the list: count it as extra
        // bottom padding so the last item can scroll fully above it.
        TotalHeight = y + scrollOffset + _padding - (any ? _gap : 0) + _footer;
        return _result;
    }

    int LayoutItems(PanelGroup block, int left, int width, int y)
    {
        foreach (var item in block.Items)
        {
            // A row unless expanded (a minimized window only when right-clicked: its last image)
            bool isStrip = !item.ShowsPreview;
            RECT bounds, preview = default, label;

            if (isStrip)
            {
                bounds = new RECT { left = left, top = y, right = left + width, bottom = y + _strip };
                label = bounds;
            }
            else
            {
                double aspect = item.Aspect > 0.05 ? item.Aspect : 16.0 / 10.0;
                int previewHeight = Math.Clamp(
                    (int)Math.Round(width / aspect), _minPreview, (int)(width * MaxPreviewHeightFactor));

                // Title on top, preview below it
                bounds = new RECT { left = left, top = y, right = left + width, bottom = y + _label + previewHeight };
                label = new RECT { left = left, top = y, right = left + width, bottom = y + _label };
                preview = new RECT { left = left, top = y + _label, right = left + width, bottom = bounds.bottom };
            }

            _result.Add(new LayoutItem(item, bounds, preview, label, isStrip, block.Group));
            y = bounds.bottom + _gap;
        }
        return y;
    }

    void SetDpi(uint dpi)
    {
        if (dpi == _dpi)
            return;
        _dpi = dpi;
        _header = Scale(HeaderLogical, dpi);
        _footer = Scale(FooterLogical, dpi);
        _strip = Scale(StripHeightLogical, dpi);
        _groupHeader = Scale(GroupHeaderLogical, dpi);
        _label = Scale(LabelHeightLogical, dpi);
        _gap = Scale(GapLogical, dpi);
        _padding = Scale(PaddingLogical, dpi);
        _minPreview = Scale(MinPreviewHeightLogical, dpi);
    }

    /// <summary>
    /// Fits a rectangle of the given aspect inside the cell, centred.
    /// DWM keeps the aspect itself but pins it to the top-left corner,
    /// so the exact rect is computed here.
    /// </summary>
    public static RECT FitRect(RECT cell, double aspect)
    {
        int cellW = cell.right - cell.left;
        int cellH = cell.bottom - cell.top;
        if (cellW <= 0 || cellH <= 0 || aspect <= 0)
            return cell;

        int w = cellW, h = (int)Math.Round(cellW / aspect);
        if (h > cellH)
        {
            h = cellH;
            w = (int)Math.Round(cellH * aspect);
        }

        int x = cell.left + (cellW - w) / 2;
        int y = cell.top + (cellH - h) / 2;
        return new RECT { left = x, top = y, right = x + w, bottom = y + h };
    }

    /// <summary>Square close button zone at the right end of the label.</summary>
    public static RECT CloseRect(RECT label)
    {
        int size = label.bottom - label.top;
        return new RECT { left = label.right - size, top = label.top, right = label.right, bottom = label.bottom };
    }

    /// <summary>Footer button under the point (it must be inside the footer).</summary>
    public static FooterButton FooterButtonAt(RECT client, int footerPx, int x, int y)
    {
        if (y < client.bottom - footerPx / 2)
        {
            int third = (client.right - client.left) / 3;
            return x < client.left + third ? FooterButton.Start
                : x < client.left + 2 * third ? FooterButton.Browser
                : FooterButton.Explorer;
        }
        return x < (client.left + client.right) / 2 ? FooterButton.Privacy : FooterButton.Settings;
    }

    public static RECT FooterButtonRect(RECT client, int footerPx, FooterButton button)
    {
        int split = client.bottom - footerPx / 2;
        if (button is FooterButton.Start or FooterButton.Browser or FooterButton.Explorer)
        {
            int third = (client.right - client.left) / 3;
            int column = button == FooterButton.Start ? 0 : button == FooterButton.Browser ? 1 : 2;
            return new RECT
            {
                left = client.left + column * third,
                right = column == 2 ? client.right : client.left + (column + 1) * third,
                top = client.bottom - footerPx,
                bottom = split,
            };
        }
        int mid = (client.left + client.right) / 2;
        bool left = button == FooterButton.Privacy;
        return new RECT
        {
            left = left ? client.left : mid,
            right = left ? mid : client.right,
            top = split,
            bottom = client.bottom,
        };
    }

    public static int Scale(int logical, uint dpi) => (int)(logical * dpi / 96.0);
}

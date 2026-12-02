using Montab.Config;

namespace Montab.Core;

/// <summary>One block of a panel's list: an optional group header and the windows under it.</summary>
internal sealed class PanelGroup
{
    /// <summary>null — a plain list with no header (grouping off, or no group formed).</summary>
    public GroupSettings? Group;

    public readonly List<WindowItem> Items = [];
}

/// <summary>
/// Splits one panel's windows into groups. A window belongs to the first group (in priority
/// order) whose programs include it; the group forms on this display only when at least
/// MinWindows of its windows are here. Everything else lands in Ungrouped. Within a group,
/// windows keep the panel's usual order. Lists are reused between frames.
/// </summary>
internal sealed class GroupBuilder
{
    readonly List<PanelGroup> _result = [];
    readonly List<PanelGroup> _pool = [];
    readonly Dictionary<GroupSettings, int> _counts = [];
    readonly Dictionary<GroupSettings, PanelGroup> _formed = [];
    int _used;

    public IReadOnlyList<PanelGroup> Build(IReadOnlyList<WindowItem> items, Settings settings)
    {
        _result.Clear();
        _used = 0;

        if (!settings.Grouping)
        {
            var plain = Rent(null);
            plain.Items.AddRange(items);
            _result.Add(plain);
            return _result;
        }

        _counts.Clear();
        foreach (var item in items)
        {
            if (Match(item, settings) is { } group)
                _counts[group] = _counts.GetValueOrDefault(group) + 1;
        }

        _formed.Clear();
        PanelGroup? ungrouped = null;
        foreach (var group in settings.Groups)
        {
            if (group.IsUngrouped)
            {
                ungrouped = Rent(group);
                _result.Add(ungrouped);
            }
            else if (_counts.GetValueOrDefault(group) >= group.MinWindows)
            {
                var formed = Rent(group);
                _formed[group] = formed;
                _result.Add(formed);
            }
        }
        ungrouped ??= AddUngrouped();

        foreach (var item in items)
        {
            if (Match(item, settings) is { } group && _formed.TryGetValue(group, out var formed))
                formed.Items.Add(item);
            else
                ungrouped.Items.Add(item);
        }

        for (int i = _result.Count - 1; i >= 0; i--)
        {
            if (_result[i].Items.Count == 0)
                _result.RemoveAt(i);
        }

        // Nothing formed: a lone "Ungrouped" header would only add noise
        if (_formed.Count == 0 && _result.Count == 1)
            _result[0].Group = null;
        return _result;
    }

    PanelGroup AddUngrouped()
    {
        // Settings always contain one, but stay safe if a caller passes a list without it
        var ungrouped = Rent(null);
        _result.Add(ungrouped);
        return ungrouped;
    }

    static GroupSettings? Match(WindowItem item, Settings settings)
    {
        foreach (var group in settings.Groups)
        {
            if (!group.IsUngrouped && group.Matches(item.ExeName))
                return group;
        }
        return null;
    }

    PanelGroup Rent(GroupSettings? group)
    {
        if (_used == _pool.Count)
            _pool.Add(new PanelGroup());
        var block = _pool[_used++];
        block.Group = group;
        block.Items.Clear();
        return block;
    }
}

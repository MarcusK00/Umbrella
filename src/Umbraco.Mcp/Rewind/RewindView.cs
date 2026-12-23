using Microsoft.Extensions.Logging;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// The items as they are, or, once <see cref="Set"/> has been used, as earlier steps of an undo would leave them. What is
/// read from storage is remembered, so a view holds only until something is written: see <see cref="Retire"/>. An item
/// that can't be read is left out and why is kept in <see cref="Errors"/>. <paramref name="compared"/> are the items
/// whose whole state is compared; the others are read without their published template. Without it, all are read whole.
/// </summary>
internal sealed class RewindView(
    IRewindContentAccess content,
    ILogger logger,
    IEnumerable<(RewindItemType Type, Guid Key)>? compared = null)
{
    private readonly HashSet<(RewindItemType Type, Guid Key)>? _compared = compared?.ToHashSet();

    // What storage answered: null for no item, or one that can't be read.
    private readonly Dictionary<(RewindItemType Type, Guid Key), RewindCurrent?> _read = new();
    private readonly Dictionary<(RewindItemType Type, Guid Key), IReadOnlyList<Guid>> _below = new();
    private readonly Dictionary<(RewindItemType Type, Guid? Key), bool> _parents = new();

    private readonly Dictionary<(RewindItemType Type, Guid Key), RewindCurrent> _changed = new();

    // The items given another parent, which the stored tree doesn't know about.
    private readonly HashSet<(RewindItemType Type, Guid Key)> _moved = [];

    private bool _retired;

    public Dictionary<(RewindItemType Type, Guid Key), string> Errors { get; } = new();

    /// <summary>Call before writing: from then on the view refuses to answer, as it would answer with what was.</summary>
    public void Retire() => _retired = true;

    public IReadOnlyDictionary<Guid, RewindCurrent> Read(RewindItemType type, IReadOnlyCollection<Guid> keys)
    {
        Refuse();
        Guid[] unread = keys
            .Distinct()
            .Where(key => !_changed.ContainsKey((type, key)) && !_read.ContainsKey((type, key)))
            .ToArray();
        foreach (var group in unread.GroupBy(key => _compared?.Contains((type, key)) ?? true))
        {
            Load(type, group.ToArray(), group.Key);
        }

        var found = new Dictionary<Guid, RewindCurrent>();
        foreach (Guid key in keys)
        {
            if ((_changed.GetValueOrDefault((type, key)) ?? _read.GetValueOrDefault((type, key))) is { } item)
            {
                found[key] = item;
            }
        }

        return found;
    }

    public RewindCurrent? Get(RewindItemType type, Guid key) => Read(type, [key]).GetValueOrDefault(key);

    public void Set(RewindItemType type, Guid key, RewindCurrent item)
    {
        if (Get(type, key) is { } before && before.State.ParentKey != item.State.ParentKey)
        {
            _moved.Add((type, key));
        }

        _changed[(type, key)] = item;
    }

    /// <summary>Everything under the item.</summary>
    public IReadOnlyList<Guid> Descendants(RewindItemType type, Guid key)
    {
        HashSet<Guid> found = Below(type, key);
        Guid[] moved = _moved.Where(item => item.Type == type).Select(item => item.Key).ToArray();
        if (moved.Length == 0)
        {
            return found.ToList();
        }

        // What moved takes its subtree along: out of where it was, and in under where it is now.
        Dictionary<Guid, HashSet<Guid>> below = moved.ToDictionary(
            item => item,
            item => Below(type, item));
        foreach (Guid item in moved)
        {
            found.Remove(item);
            found.ExceptWith(below[item]);
        }

        bool added;
        do
        {
            added = false;
            foreach (Guid item in moved)
            {
                if (found.Contains(item)
                    || Get(type, item)?.State.ParentKey is not { } parent
                    || (parent != key && !found.Contains(parent)))
                {
                    continue;
                }

                var subtree = new HashSet<Guid>(below[item]);
                foreach (Guid other in moved.Where(other => other != item && below[item].Contains(other)))
                {
                    subtree.Remove(other);
                    subtree.ExceptWith(below[other]);
                }

                found.Add(item);
                found.UnionWith(subtree);
                added = true;
            }
        }
        while (added);

        found.Remove(key);
        return found.ToList();
    }

    /// <summary>Whether an item can be moved under this parent, null for the root.</summary>
    public bool ParentAvailable(RewindItemType type, Guid? parentKey)
    {
        Refuse();
        if (parentKey is { } parent && _changed.TryGetValue((type, parent), out RewindCurrent? changed))
        {
            return !changed.State.Trashed;
        }

        if (!_parents.TryGetValue((type, parentKey), out var available))
        {
            _parents[(type, parentKey)] = available = content.ParentAvailable(type, parentKey);
        }

        return available;
    }

    /// <summary>The languages in which what lies under this parent can be visited; null for all of them.</summary>
    public HashSet<string>? Reach(RewindItemType type, Guid? parentKey)
    {
        HashSet<string>? reach = null;
        var seen = new HashSet<Guid>();
        while (parentKey is { } key && seen.Add(key))
        {
            if (RewindUndoPlanner.IsBin(key))
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            // What can't be read is taken to be reachable, which errs towards refusing.
            if (Get(type, key) is not { } parent)
            {
                break;
            }

            if (parent.State.Trashed || !parent.State.Published)
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            // A parent that doesn't vary is there in every language.
            if (parent.State.PublishedCultureNames.Count > 0)
            {
                var languages = new HashSet<string>(parent.State.PublishedCultureNames.Keys, StringComparer.OrdinalIgnoreCase);
                if (reach is null)
                {
                    reach = languages;
                }
                else
                {
                    reach.IntersectWith(languages);
                }
            }

            parentKey = parent.State.ParentKey;
        }

        return reach;
    }

    // The stored tree's answer, as a set the caller may change.
    private HashSet<Guid> Below(RewindItemType type, Guid key)
    {
        Refuse();
        if (!_below.TryGetValue((type, key), out IReadOnlyList<Guid>? keys))
        {
            _below[(type, key)] = keys = content.DescendantKeys(type, key);
        }

        return keys.ToHashSet();
    }

    private void Refuse()
    {
        if (_retired)
        {
            throw new InvalidOperationException("Something was written since this view read the items.");
        }
    }

    private void Load(RewindItemType type, Guid[] keys, bool whole)
    {
        try
        {
            IReadOnlyDictionary<Guid, RewindCurrent> items = content.Read(type, keys, whole);
            foreach (Guid key in keys)
            {
                _read[(type, key)] = items.GetValueOrDefault(key);
            }
        }
        catch (Exception ex)
        {
            // One item that can't be read must not hide the others.
            logger.LogWarning(
                "Rewind could not read {Count} items of type {Type} together. {Failure}",
                keys.Length,
                type,
                RewindLog.Describe(ex));
            foreach (Guid key in keys)
            {
                ReadOne(type, key, whole);
            }
        }
    }

    private void ReadOne(RewindItemType type, Guid key, bool whole)
    {
        try
        {
            _read[(type, key)] = content.Read(type, [key], whole).GetValueOrDefault(key);
        }
        catch (Exception ex)
        {
            logger.LogError("Rewind could not read {Type} {Key}. {Failure}", type, key, RewindLog.Describe(ex));
            Errors[(type, key)] = $"The item could not be read ({ex.GetType().Name}).";
            _read[(type, key)] = null;
        }
    }
}

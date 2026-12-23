using Microsoft.Extensions.Logging;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// The items as they are, or, once <see cref="Set"/> has been used, as earlier steps of an undo would leave them. An item
/// that can't be read is left out and why is kept in <see cref="Errors"/>.
/// </summary>
internal sealed class RewindView(IRewindContentAccess content, ILogger logger)
{
    private readonly Dictionary<(RewindItemType Type, Guid Key), RewindCurrent> _changed = new();

    // The items given another parent, which the stored tree doesn't know about.
    private readonly HashSet<(RewindItemType Type, Guid Key)> _moved = [];

    public Dictionary<(RewindItemType Type, Guid Key), string> Errors { get; } = new();

    public IReadOnlyDictionary<Guid, RewindCurrent> Read(RewindItemType type, IReadOnlyCollection<Guid> keys)
    {
        var found = new Dictionary<Guid, RewindCurrent>();
        Guid[] stored = keys.Distinct().Where(key => !_changed.ContainsKey((type, key))).ToArray();
        if (stored.Length > 0)
        {
            try
            {
                foreach ((Guid key, RewindCurrent item) in content.Read(type, stored))
                {
                    found[key] = item;
                }
            }
            catch (Exception ex)
            {
                // One item that can't be read must not hide the others.
                logger.LogWarning(ex, "Rewind could not read {Count} items of type {Type} together.", stored.Length, type);
                foreach (Guid key in stored)
                {
                    ReadOne(type, key, found);
                }
            }
        }

        foreach (Guid key in keys)
        {
            if (_changed.TryGetValue((type, key), out RewindCurrent? item))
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
        HashSet<Guid> found = content.DescendantKeys(type, key).ToHashSet();
        Guid[] moved = _moved.Where(item => item.Type == type).Select(item => item.Key).ToArray();
        if (moved.Length == 0)
        {
            return found.ToList();
        }

        // What moved takes its subtree along: out of where it was, and in under where it is now.
        Dictionary<Guid, HashSet<Guid>> below = moved.ToDictionary(
            item => item,
            item => content.DescendantKeys(type, item).ToHashSet());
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
    public bool ParentAvailable(RewindItemType type, Guid? parentKey) =>
        parentKey is { } parent && _changed.TryGetValue((type, parent), out RewindCurrent? changed)
            ? !changed.State.Trashed
            : content.ParentAvailable(type, parentKey);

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

    private void ReadOne(RewindItemType type, Guid key, Dictionary<Guid, RewindCurrent> found)
    {
        try
        {
            if (content.Read(type, [key]).TryGetValue(key, out RewindCurrent? item))
            {
                found[key] = item;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Rewind could not read {Type} {Key}.", type, key);
            Errors[(type, key)] = $"The item could not be read: {ex.Message}";
        }
    }
}

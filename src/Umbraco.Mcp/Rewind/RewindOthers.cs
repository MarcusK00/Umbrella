namespace Umbraco.Mcp.Rewind;

/// <summary>
/// What undoing one entry does to items besides its own: whether it would take away something others made, changed or
/// published. <paramref name="done"/> holds the entries this undo has already put back, and <paramref name="updatedBefore"/>
/// when items were last written before this undo moved them, as a move writes everything below it.
/// </summary>
internal sealed class RewindOthers(
    RewindView view,
    IReadOnlyList<RewindChange> session,
    IReadOnlySet<Guid> done,
    IReadOnlyDictionary<(RewindItemType Type, Guid Key), DateTime> updatedBefore)
{
    private readonly ILookup<(RewindItemType Type, Guid Key), RewindChange> _entries =
        session.ToLookup(change => (change.ItemType, change.ItemKey));

    private static readonly (bool Holds, string? By, int? ById) Nothing = (false, null, null);

    /// <summary>
    /// Whether a created item needs no write: it lies in the bin, or under an item the session created that does. Under
    /// anything else in the bin it has to be moved there itself, or it would come back with that.
    /// </summary>
    public bool InBin(RewindChange change, RewindCurrent current)
    {
        var seen = new HashSet<Guid>();
        Guid? parent = current.State.ParentKey;
        if (RewindUndoPlanner.IsBin(parent))
        {
            return true;
        }

        while (parent is { } key && seen.Add(key) && view.Get(change.ItemType, key) is { } above)
        {
            if (RewindUndoPlanner.IsBin(above.State.ParentKey))
            {
                return Entry(change.ItemType, key) is { } entry && entry.What.HasFlag(RewindWhat.Created);
            }

            parent = above.State.ParentKey;
        }

        return false;
    }

    /// <summary>
    /// Whether undoing the entry is in the way of someone else, and who: by name, and by id when that is who wrote an
    /// item last.
    /// </summary>
    public (bool Holds, string? By, int? ById) Held(RewindChange change, RewindCurrent? current)
    {
        if (current is null || !RewindUndoPlanner.Supported(change.ItemType))
        {
            return Nothing;
        }

        if (change.What.HasFlag(RewindWhat.Created))
        {
            return InBin(change, current) ? Nothing : GoesToBin(change, created: true);
        }

        if (RewindUndoPlanner.Target(change) is not { } target)
        {
            return Nothing;
        }

        if (target.Trashed)
        {
            var goes = current.State.ParentKey != target.ParentKey && RewindUndoPlanner.IsBin(target.ParentKey);
            return goes ? GoesToBin(change, created: false) : Nothing;
        }

        return GoesOffline(change, current, target);
    }

    // Moving an item into the bin takes everything under it along. That is fine for what the session created, and, for an
    // item the session took out of the bin, for what came out with it.
    private (bool Holds, string? By, int? ById) GoesToBin(RewindChange change, bool created)
    {
        IReadOnlyList<Guid> below = view.Descendants(change.ItemType, change.ItemKey);
        if (below.Count == 0)
        {
            return Nothing;
        }

        HashSet<Guid> subtree = below.Append(change.ItemKey).ToHashSet();
        IReadOnlyDictionary<Guid, RewindCurrent> items = view.Read(change.ItemType, below);
        foreach (Guid key in below)
        {
            if (!items.TryGetValue(key, out RewindCurrent? item))
            {
                return (true, null, null);
            }

            RewindChange? entry = Entry(change.ItemType, key);
            bool ours;
            if (entry is null)
            {
                // Nothing else belongs under a created item. What came out of the bin was last written before that.
                ours = !created && UpdatedAt(change.ItemType, key, item) <= change.FirstAt && item.CreatedAt <= change.FirstAt;
            }
            else
            {
                ours = AsLeft(entry, item)
                    && (entry.What.HasFlag(RewindWhat.Created)
                        || (!created && CameOut(entry, item, change.FirstAt, subtree)));
            }

            if (!ours)
            {
                return Holder(entry, item);
            }
        }

        return Nothing;
    }

    // Who stands in the way with this item: whoever edited it in between, else whoever wrote it last.
    private static (bool Holds, string? By, int? ById) Holder(RewindChange? entry, RewindCurrent item) =>
        entry?.EditedInBetweenBy is { } name ? (true, name, null) : (true, item.WriterName, item.WriterId);

    // Whether an entry the session didn't create was under the item when that came out of the bin, and not put there since.
    private static bool CameOut(RewindChange entry, RewindCurrent item, DateTime at, HashSet<Guid> subtree) =>
        RewindUndoPlanner.Target(entry) is { ParentKey: { } parent } before
        && subtree.Contains(parent)
        && item.CreatedAt <= at
        && (before.Trashed || before.UpdatedAt <= at);

    // Unpublishing an item, or a language of it, or moving it to where fewer can see it, takes what is published under it
    // offline too. What lay there published before the session's first change only came online through the session; what
    // was published or moved in since, or moved in by the session itself, did not.
    private (bool Holds, string? By, int? ById) GoesOffline(RewindChange change, RewindCurrent current, RewindState target)
    {
        RewindState now = current.State;
        if (now.Trashed || change.ItemType == RewindItemType.Media)
        {
            return Nothing;
        }

        HashSet<string> unpublished = RewindUndoPlanner.PublishedLanguages(now);
        unpublished.ExceptWith(RewindUndoPlanner.PublishedLanguages(target));
        HashSet<string> before = RewindUndoPlanner.Visible(now, view.Reach(change.ItemType, now.ParentKey));
        HashSet<string> after = RewindUndoPlanner.Visible(target, view.Reach(change.ItemType, target.ParentKey));
        var lost = new HashSet<string>(before, StringComparer.OrdinalIgnoreCase);
        lost.ExceptWith(after);
        lost.UnionWith(unpublished);
        if (lost.Count == 0)
        {
            return Nothing;
        }

        // Nothing of the item is left: all below goes. Otherwise only what is published in a language it loses.
        var everything = (unpublished.Count > 0 && !target.Published) || (before.Count > 0 && after.Count == 0);
        IReadOnlyList<Guid> below = view.Descendants(change.ItemType, change.ItemKey);
        if (below.Count == 0)
        {
            return Nothing;
        }

        IReadOnlyDictionary<Guid, RewindCurrent> items = view.Read(change.ItemType, below);
        HashSet<Guid> subtree = below.Append(change.ItemKey).ToHashSet();
        foreach (Guid key in below)
        {
            if (!items.TryGetValue(key, out RewindCurrent? item))
            {
                return (true, null, null);
            }

            // A move leaves the publish date alone and writes the item.
            var written = UpdatedAt(change.ItemType, key, item) > change.FirstAt;
            foreach (string language in RewindUndoPlanner.PublishedLanguages(item.State))
            {
                if (!everything && !lost.Contains(language))
                {
                    continue;
                }

                var since = written || !item.PublishedAt.TryGetValue(language, out DateTime at) || at > change.FirstAt;
                if (MovedIn(change.ItemType, key, item, language, subtree)
                    || (since && !PublishedByTheSession(change, key, item, language)))
                {
                    return Holder(Entry(change.ItemType, key), item);
                }
            }
        }

        return Nothing;
    }

    // Whether the session brought the item here from elsewhere, published already: it was live where it came from.
    private bool MovedIn(RewindItemType type, Guid key, RewindCurrent item, string language, HashSet<Guid> subtree) =>
        Entry(type, key) is { UndoneAt: null } entry
        && !done.Contains(entry.Id)
        && RewindUndoPlanner.Target(entry) is { Trashed: false } before
        && before.ParentKey != item.State.ParentKey
        && !(before.ParentKey is { } parent && subtree.Contains(parent))
        && RewindUndoPlanner.PublishedLanguages(before).Contains(language);

    private bool PublishedByTheSession(RewindChange change, Guid key, RewindCurrent item, string language)
    {
        if (Entry(change.ItemType, key) is not { } entry || !AsLeft(entry, item))
        {
            return false;
        }

        if (entry.What.HasFlag(RewindWhat.Created))
        {
            return true;
        }

        // Either the session put it online, or it was marked as published before the page was touched.
        return RewindUndoPlanner.Target(entry) is { } before
            && (!RewindUndoPlanner.PublishedLanguages(before).Contains(language) || before.UpdatedAt <= change.FirstAt);
    }

    // Whether the item is as this session, or undoing it, left it.
    private bool AsLeft(RewindChange entry, RewindCurrent item)
    {
        if (entry.UndoneAt is not null)
        {
            return RewindUndoPlanner.Target(entry)?.Fingerprint() == item.State.Fingerprint();
        }

        return done.Contains(entry.Id)
            || (entry.EditedInBetweenBy is null && entry.Fingerprint == item.State.Fingerprint());
    }

    private DateTime UpdatedAt(RewindItemType type, Guid key, RewindCurrent item) =>
        updatedBefore.TryGetValue((type, key), out DateTime before) ? before : item.UpdatedAt;

    private RewindChange? Entry(RewindItemType type, Guid key) => _entries[(type, key)].LastOrDefault();
}

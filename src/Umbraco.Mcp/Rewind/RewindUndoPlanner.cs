using System.Text.RegularExpressions;
using Umbraco.Cms.Core;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// Why an entry can't be undone. When several apply, the one given is the first of: AlreadyUndone, NotSupported,
/// Deleted, TooLarge, HoldsOthersItems, EditedInBetween, EditedSince, ParentGone, NoPermission.
/// </summary>
public enum RewindBlock
{
    None,
    EditedSince,
    EditedInBetween,
    HoldsOthersItems,
    ParentGone,
    NotSupported,
    TooLarge,
    Deleted,
    AlreadyUndone,
    NoPermission,
}

/// <summary>
/// What an undo does to what visitors see of an item; with languages, several things at once. <c>ChangesPublished</c>
/// means a language that stays live shows something else.
/// </summary>
[Flags]
public enum RewindLive
{
    None = 0,
    GoesLive = 1,
    GoesOffline = 2,
    ChangesPublished = 4,
}

/// <summary>What an undo may do, decided from stored entries and the items as they are. Reads and writes nothing.</summary>
public static class RewindUndoPlanner
{
    /// <summary>The kinds of item that have a state to restore.</summary>
    public static bool Supported(RewindItemType type) =>
        type is RewindItemType.Document or RewindItemType.Element or RewindItemType.Media;

    /// <summary>The state an undo restores: null for an item the session created, and when there is none.</summary>
    public static RewindState? Target(RewindChange change) =>
        !change.What.HasFlag(RewindWhat.Created) && change.Snapshot is { } json ? RewindState.FromJson(json) : null;

    /// <summary>
    /// What stands in the way of undoing this entry, apart from permissions. <paramref name="current"/> is the item as it
    /// is, null when it doesn't exist. <paramref name="holdsOthersItems"/> says the undo would take others' items along,
    /// <paramref name="parentAvailable"/> whether the item can go back where it was, and <paramref name="inBin"/> that a
    /// created item needs no write, as it is in the bin already with an item the session created.
    /// </summary>
    public static RewindBlock Check(
        RewindChange change,
        RewindCurrent? current,
        bool holdsOthersItems,
        bool parentAvailable,
        bool inBin = false)
    {
        if (change.UndoneAt is not null)
        {
            return RewindBlock.AlreadyUndone;
        }

        // A media item's values aren't restored, so an edit alone leaves nothing to do.
        if (!Supported(change.ItemType)
            || (change.ItemType == RewindItemType.Media
                && (change.What & (RewindWhat.Created | RewindWhat.Moved | RewindWhat.Trashed | RewindWhat.Deleted)) == 0))
        {
            return RewindBlock.NotSupported;
        }

        var created = change.What.HasFlag(RewindWhat.Created);
        var deleted = change.What.HasFlag(RewindWhat.Deleted) || current is null;
        if (!deleted && !created && !change.TooLarge && Target(change) is null)
        {
            return RewindBlock.NotSupported;
        }

        if (deleted)
        {
            return RewindBlock.Deleted;
        }

        if (change.TooLarge)
        {
            return RewindBlock.TooLarge;
        }

        if (holdsOthersItems)
        {
            return RewindBlock.HoldsOthersItems;
        }

        // Undoing a creation puts the item in the bin, where it is: nothing is written, so nothing is overwritten.
        if (created && (inBin || IsBin(current!.State.ParentKey)))
        {
            return RewindBlock.None;
        }

        if (change.EditedInBetweenBy is not null)
        {
            return RewindBlock.EditedInBetween;
        }

        if (change.Fingerprint != current!.State.Fingerprint())
        {
            return RewindBlock.EditedSince;
        }

        return parentAvailable ? RewindBlock.None : RewindBlock.ParentGone;
    }

    /// <summary>Whether undo may go ahead anyway: only past other people's edits.</summary>
    public static bool CanForce(RewindBlock block) => block is RewindBlock.EditedSince or RewindBlock.EditedInBetween;

    /// <summary>
    /// The order to undo in: first what was moved or trashed, each after the parent it goes back to, then the other
    /// changes. What takes an item, or a language of it, offline follows, the deepest first: Umbraco publishes nothing
    /// under a page that isn't published, so what has to be published again goes before. Then what the session created,
    /// parents first, so that their children go with them. What goes back into the bin comes last, so that everything
    /// below it is settled: the deepest first, and after them what stays where it is in the bin.
    /// </summary>
    public static IReadOnlyList<RewindChange> Order(
        IEnumerable<RewindChange> changes,
        IReadOnlyDictionary<Guid, RewindCurrent> current)
    {
        List<RewindChange> all = changes.ToList();
        Dictionary<Guid, Guid?> parents = all.ToDictionary(
            change => change.Id,
            change => change.What.HasFlag(RewindWhat.Created)
                ? current.GetValueOrDefault(change.ItemKey)?.State.ParentKey
                : Target(change)?.ParentKey);
        Dictionary<Guid, RewindChange> byItem = all
            .GroupBy(change => change.ItemKey)
            .ToDictionary(group => group.Key, group => group.First());

        // How many of the items above it are in the same undo.
        int Depth(RewindChange change)
        {
            var seen = new HashSet<Guid> { change.Id };
            while (parents[change.Id] is { } parent && byItem.TryGetValue(parent, out RewindChange? above) && seen.Add(above.Id))
            {
                change = above;
            }

            return seen.Count - 1;
        }

        int Level(RewindChange change) => current.GetValueOrDefault(change.ItemKey)?.Level ?? 0;

        int Group(RewindChange change)
        {
            if (change.What.HasFlag(RewindWhat.Created))
            {
                return 3;
            }

            RewindState? target = Target(change);
            RewindState? now = current.GetValueOrDefault(change.ItemKey)?.State;
            if (target is { Trashed: true })
            {
                return now is not null && now.ParentKey != target.ParentKey ? 4 : 5;
            }

            if (target is not null
                && now is { Trashed: false }
                && !PublishedLanguages(now).IsSubsetOf(PublishedLanguages(target)))
            {
                return 2;
            }

            return (change.What & (RewindWhat.Moved | RewindWhat.Trashed)) != 0 ? 0 : 1;
        }

        return all
            .OrderBy(Group)
            .ThenBy(change => Group(change) is 2 or 4 ? -Level(change) : Depth(change))
            .ThenBy(Level)
            .ThenBy(change => change.FirstAt)
            .ToList();
    }

    /// <summary>
    /// What going from <paramref name="current"/> to <paramref name="target"/> (null: into the bin) does to what
    /// visitors see of the item. The reaches are the languages in which the two places can be visited, null for all.
    /// </summary>
    public static RewindLive Live(
        RewindState? target,
        RewindCurrent current,
        IReadOnlySet<string>? reachNow = null,
        IReadOnlySet<string>? reachThen = null)
    {
        HashSet<string> after = Visible(target, reachThen), before = Visible(current.State, reachNow);
        var live = RewindLive.None;
        if (!after.IsSubsetOf(before))
        {
            live |= RewindLive.GoesLive;
        }

        if (!before.IsSubsetOf(after))
        {
            live |= RewindLive.GoesOffline;
        }

        after.IntersectWith(before);
        if (target is not null && after.Count > 0 && ShowsSomethingElse(current.State, target, after))
        {
            live |= RewindLive.ChangesPublished;
        }

        return live;
    }

    // Whether the languages visitors see both now and afterwards show something else then.
    private static bool ShowsSomethingElse(RewindState now, RewindState then, IReadOnlySet<string> stays)
    {
        RewindState Seen(RewindState state) => state with
        {
            // With languages, the item's own published name follows them, also when one is only taken offline.
            PublishedName = stays.Contains(string.Empty) ? state.PublishedName : null,
            PublishedCultureNames = state.PublishedCultureNames
                .Where(name => stays.Contains(name.Key))
                .ToDictionary(name => name.Key, name => name.Value),
            Values = state.Values.Where(value => value.Culture is null || stays.Contains(value.Culture)).ToArray(),
        };

        return !Seen(now).PublishedPartEquals(Seen(then));
    }

    /// <summary>The languages the item is published in; the empty code for a published item that doesn't vary.</summary>
    internal static HashSet<string> PublishedLanguages(RewindState? state) => state is { Published: true }
        ? new HashSet<string>(
            state.PublishedCultureNames.Count > 0 ? state.PublishedCultureNames.Keys : [string.Empty],
            StringComparer.OrdinalIgnoreCase)
        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The languages visitors see the item in: published, not in the bin, and reachable through everything above it.
    /// </summary>
    internal static HashSet<string> Visible(RewindState? state, IReadOnlySet<string>? reach)
    {
        HashSet<string> visible = PublishedLanguages(state is { Trashed: true } ? null : state);
        if (reach is not null)
        {
            // An item that doesn't vary shows wherever its parents show at all.
            visible.RemoveWhere(culture => culture.Length == 0 ? reach.Count == 0 : !reach.Contains(culture));
        }

        return visible;
    }

    /// <summary>
    /// The parts of <paramref name="target"/> that <paramref name="after"/> doesn't have, apart from the properties and
    /// cultures that had to be skipped, and a name Umbraco numbered because a sibling has taken it.
    /// </summary>
    internal static IReadOnlyList<string> NotRestored(
        RewindState target,
        RewindState after,
        IReadOnlySet<string> skippedAliases,
        IReadOnlySet<string> skippedCultures)
    {
        RewindState expected = Without(target, skippedAliases, skippedCultures);
        RewindState actual = WithExpectedNames(Without(after, skippedAliases, skippedCultures), expected);
        var missing = new List<string>();

        if (actual.Trashed != expected.Trashed || actual.ParentKey != expected.ParentKey)
        {
            missing.Add("its place in the tree");
        }

        if (!actual.DraftPartEquals(expected))
        {
            missing.Add("its draft");
        }

        // Nothing in the bin is live, and nothing can be published there.
        if (!expected.Trashed && !actual.PublishedPartEquals(expected))
        {
            missing.Add("its published version");
        }

        return missing;
    }

    /// <summary>
    /// The aliases of the properties whose draft in <paramref name="after"/> isn't <paramref name="target"/>'s, and
    /// "name" when the name isn't.
    /// </summary>
    internal static IReadOnlyList<string> ChangedProperties(RewindState target, RewindState after)
    {
        static RewindState Only(RewindState state, string alias) => state with
        {
            Name = null,
            CultureNames = new Dictionary<string, string>(),
            TemplateId = null,
            Values = state.Values.Where(value => string.Equals(value.Alias, alias, StringComparison.OrdinalIgnoreCase)).ToArray(),
        };

        List<string> changed = target.Values.Concat(after.Values)
            .Select(value => value.Alias)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(alias => !Only(target, alias).DraftPartEquals(Only(after, alias)))
            .ToList();
        if (target.Name != after.Name)
        {
            changed.Insert(0, "name");
        }

        return changed;
    }

    /// <summary>The state without the properties and cultures with these names.</summary>
    internal static RewindState Without(
        RewindState state,
        IReadOnlySet<string> aliases,
        IReadOnlySet<string> cultures)
    {
        if (aliases.Count == 0 && cultures.Count == 0)
        {
            return state;
        }

        Dictionary<string, string> Kept(IReadOnlyDictionary<string, string> names) =>
            names.Where(name => !cultures.Contains(name.Key)).ToDictionary(name => name.Key, name => name.Value);

        return state with
        {
            CultureNames = Kept(state.CultureNames),
            PublishedCultureNames = Kept(state.PublishedCultureNames),
            Values = state.Values
                .Where(value => !aliases.Contains(value.Alias) && (value.Culture is null || !cultures.Contains(value.Culture)))
                .ToArray(),
        };
    }

    private static RewindState WithExpectedNames(RewindState actual, RewindState expected)
    {
        static bool Numbered(string? name, string? wanted) =>
            name is not null
            && wanted is not null
            && name.StartsWith(wanted, StringComparison.Ordinal)
            && Regex.IsMatch(name[wanted.Length..], @"^ \(\d+\)$");

        static string? Name(string? name, string? wanted) => Numbered(name, wanted) ? wanted : name;

        static Dictionary<string, string> Names(
            IReadOnlyDictionary<string, string> names,
            IReadOnlyDictionary<string, string> wanted) =>
            names.ToDictionary(
                name => name.Key,
                name => Name(name.Value, wanted.GetValueOrDefault(name.Key))!);

        return actual with
        {
            Name = Name(actual.Name, expected.Name),
            PublishedName = Name(actual.PublishedName, expected.PublishedName),
            CultureNames = Names(actual.CultureNames, expected.CultureNames),
            PublishedCultureNames = Names(actual.PublishedCultureNames, expected.PublishedCultureNames),
        };
    }

    /// <summary>Whether the key is one of the recycle bins'.</summary>
    internal static bool IsBin(Guid? key) =>
        key == Constants.System.RecycleBinContentKey
        || key == Constants.System.RecycleBinMediaKey
        || key == Constants.System.RecycleBinElementKey;
}

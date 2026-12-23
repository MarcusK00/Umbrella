namespace Umbraco.Mcp.Rewind;

/// <summary>A kind of change, as the dashboard counts and filters them. One change can be of several.</summary>
public enum RewindKind { Created, Edited, Published, Moved }

/// <summary>How much of a session has been undone, by what is stored; <see cref="Any"/> doesn't filter.</summary>
public enum RewindUndoState { Any, NotUndone, PartlyUndone, Undone }

/// <summary>
/// Which sessions to list. A session matches when it matches the session's own filters and one of its changes matches
/// every change filter (<paramref name="Kind"/>, <paramref name="Search"/>, <paramref name="From"/>,
/// <paramref name="To"/>) at once. <paramref name="Search"/> is part of an item's name; <paramref name="From"/> is included
/// and <paramref name="To"/> is not, both UTC.
/// </summary>
public sealed record RewindSessionFilter(
    Guid? UserKey = null,
    string? Client = null,
    string? Search = null,
    RewindKind? Kind = null,
    RewindUndoState State = RewindUndoState.Any,
    DateTime? From = null,
    DateTime? To = null);

/// <summary>A search as a <c>LIKE</c> pattern, with <c>\</c> as the escape character.</summary>
internal static class RewindSearch
{
    // "[" is a wildcard on SQL Server only; SQLite reads the escaped one as itself.
    public static string Pattern(string search) =>
        "%" + search.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_").Replace("[", @"\[") + "%";
}

/// <summary>How many changes there are of each kind.</summary>
public sealed record RewindKinds(int Created, int Edited, int Published, int Moved)
{
    /// <summary>What a change must have done, at least one of, to be of the kind.</summary>
    public static RewindWhat Flags(RewindKind kind) => kind switch
    {
        RewindKind.Created => RewindWhat.Created,
        RewindKind.Edited => RewindWhat.Edited,
        RewindKind.Published => RewindWhat.Published | RewindWhat.Unpublished,
        _ => RewindWhat.Moved | RewindWhat.Trashed | RewindWhat.Deleted,
    };

    public static RewindKinds Of(IEnumerable<RewindWhat> changes)
    {
        var all = changes.ToList();
        int Count(RewindKind kind) => all.Count(what => (what & Flags(kind)) != 0);

        return new RewindKinds(
            Count(RewindKind.Created), Count(RewindKind.Edited), Count(RewindKind.Published), Count(RewindKind.Moved));
    }
}

/// <summary>What the list needs to know about one change.</summary>
public sealed record RewindRowChange(RewindItemType Type, Guid Key, string Name, RewindWhat What, bool Undone = false);

/// <summary>
/// A session as the list shows it: its changes, the distinct items they are about, the names of at most three of those,
/// first changed first, its changes of each kind and how many are undone. An item without a name is counted and not named.
/// </summary>
public sealed record RewindSessionRow(
    RewindSession Session,
    int Changes,
    int Items,
    IReadOnlyList<string> Names,
    RewindKinds Kinds,
    int Undone)
{
    private const int MaxNames = 3;

    /// <param name="session">The session the changes belong to.</param>
    /// <param name="changes">Its changes, oldest first.</param>
    public static RewindSessionRow Of(RewindSession session, IEnumerable<RewindRowChange> changes)
    {
        var all = changes.ToList();
        var items = all.DistinctBy(change => (change.Type, change.Key)).ToList();

        return new RewindSessionRow(
            session,
            all.Count,
            items.Count,
            items.Select(item => item.Name).Where(name => !string.IsNullOrWhiteSpace(name)).Take(MaxNames).ToList(),
            RewindKinds.Of(all.Select(change => change.What)),
            all.Count(change => change.Undone));
    }
}

/// <summary>One change as the summary counts it.</summary>
public sealed record RewindActivityChange(Guid SessionId, RewindWhat What, DateTime At);

/// <summary>
/// The changes made in one UTC hour, and the sessions they belong to as numbers that are the same from hour to hour, so
/// that a day's sessions can be counted once.
/// </summary>
public sealed record RewindHour(DateTime Hour, int Changes, IReadOnlyList<int> Sessions);

/// <summary>Everything stored, summed up for the dashboard. It holds no item names.</summary>
public sealed record RewindSummary(
    int Sessions,
    int Changes,
    RewindSession? Latest,
    RewindKinds Kinds,
    IReadOnlyList<string> Clients,
    IReadOnlyList<RewindHour> Hours)
{
    public static RewindSummary Of(IReadOnlyList<RewindSession> sessions, IReadOnlyList<RewindActivityChange> changes)
    {
        var numbers = new Dictionary<Guid, int>();
        foreach (RewindSession session in sessions)
        {
            numbers[session.Id] = numbers.Count;
        }

        List<RewindHour> hours = changes
            .GroupBy(change => new DateTime(change.At.Ticks - (change.At.Ticks % TimeSpan.TicksPerHour), DateTimeKind.Utc))
            .OrderBy(hour => hour.Key)
            .Select(hour => new RewindHour(
                hour.Key,
                hour.Count(),
                // A change without its session is one that is just being removed.
                hour.Select(change => change.SessionId).Distinct().Where(numbers.ContainsKey).Select(id => numbers[id]).ToList()))
            .ToList();

        return new RewindSummary(
            sessions.Count,
            changes.Count,
            sessions.MaxBy(session => session.LastChange),
            RewindKinds.Of(changes.Select(change => change.What)),
            sessions
                .Select(session => session.ClientName)
                .Where(client => !string.IsNullOrWhiteSpace(client))
                .Distinct()
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList()!,
            hours);
    }
}

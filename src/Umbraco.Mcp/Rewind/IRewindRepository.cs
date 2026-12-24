namespace Umbraco.Mcp.Rewind;

/// <summary>Where Rewind's sessions and changes are stored. Times go in and come out as UTC.</summary>
public interface IRewindRepository
{
    /// <summary>
    /// Whether the tables exist, with every column, so the other members can be used: false until the package migration has run, and whenever
    /// the database can't be asked. Never throws.
    /// </summary>
    bool IsReady { get; }

    /// <summary>The session with this id, or null.</summary>
    RewindSession? GetSession(Guid id);

    /// <summary>
    /// The user's session with the newest last change, closed ones included, or null. With <paramref name="anyClient"/> the
    /// client session id is ignored; otherwise null only matches sessions without one.
    /// </summary>
    RewindSession? FindLatestSession(Guid userKey, Guid? clientSessionId, bool anyClient);

    /// <summary>Inserts the session, or updates the one with its id.</summary>
    void SaveSession(RewindSession session);

    /// <summary>The session's change for this item, or null.</summary>
    RewindChange? FindChange(Guid sessionId, RewindItemType type, Guid itemKey);

    /// <summary>The change with this id, or null when the session doesn't have it.</summary>
    RewindChange? GetChange(Guid sessionId, Guid changeId);

    /// <summary>The session's changes, oldest first.</summary>
    IReadOnlyList<RewindChange> GetChanges(Guid sessionId);

    /// <summary>
    /// Inserts the change, or updates the one with its id. Throws when it would be the session's second change for the
    /// same item.
    /// </summary>
    void SaveChange(RewindChange change);

    /// <summary>
    /// One page of the sessions that match, newest last change first, each as the list shows it, and how many match.
    /// </summary>
    (IReadOnlyList<RewindSessionRow> Items, int Total) GetSessions(int skip, int take, RewindSessionFilter filter);

    /// <summary>Every session, and every change as the summary counts it, without names or snapshots.</summary>
    (IReadOnlyList<RewindSession> Sessions, IReadOnlyList<RewindActivityChange> Changes) GetActivity();

    /// <summary>
    /// For items that are deleted for good: drops every session's snapshots of them, so no copy of their content stays
    /// behind, and marks those changes <see cref="RewindWhat.Deleted"/>.
    /// </summary>
    void ForgetItems(RewindItemType type, IReadOnlyCollection<Guid> itemKeys);

    /// <summary>Removes the sessions whose last change is before the cutoff, with their changes; returns how many sessions.</summary>
    int DeleteOlderThan(DateTime cutoffUtc);
}

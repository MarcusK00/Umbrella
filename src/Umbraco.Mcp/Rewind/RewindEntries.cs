using System.Text;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// A session's entry for an item, worked out from all the writes kept about the item, so that the order their callbacks
/// run in makes no difference. The rules:
/// Writes that stored nothing or were rolled back are not among them.
/// <list type="number">
/// <item>A write changed something unless it left the item as it found it. What it left is what the next write found, if
/// one had been noted by the time of its callback, and else what was read then. If somebody else had written by then, it
/// can't be told, and counts as a change.</item>
/// <item>The snapshot is what the first write that changed something found. An entry from before these writes keeps its
/// own.</item>
/// <item>The fingerprint is of the item as just read. It stays as it was when the writes changed nothing and the item was
/// not the session's to begin with, so that undo can still tell.</item>
/// <item>Somebody else is named when a write after the session's first found them, when they wrote last before a read, or
/// when the item was not as the session had left it. A session that had an entry before the writes kept is taken to
/// have written before all of them. A name is never removed.</item>
/// </list>
/// </summary>
internal static class RewindEntries
{
    private const int MaxSnapshotBytes = 2 * 1024 * 1024;

    public static RewindChange New(
        Guid sessionId,
        RewindItemType type,
        Guid key,
        string name,
        RewindWhat what,
        DateTime now) =>
        new(Guid.NewGuid(), sessionId, type, key, name, what, null, null, false, null, now, now, null, null);

    /// <summary>
    /// The entry to store, or null to leave it as it is. <paramref name="stored"/> is the entry now and
    /// <paramref name="start"/> the entry before the writes kept in full; <paramref name="current"/> is the item as just
    /// read, or null when a write turned out never to have happened: then only a name can be new.
    /// </summary>
    public static RewindChange? Work(
        RewindChange? stored,
        RewindChange? start,
        Guid sessionId,
        RewindItemType type,
        Guid key,
        RewindCaller caller,
        IReadOnlyList<RewindWrite> writes,
        RewindCurrent? current,
        DateTime now)
    {
        // A write on its way has no session yet: it is this one's when it is by the same client.
        bool Mine(RewindWrite write) => write.SessionId is { } id
            ? id == sessionId
            : write.Caller.UserKey == caller.UserKey && write.Caller.ClientSessionId == caller.ClientSessionId;

        RewindWrite[] open = writes.Where(write => !write.Folded && Mine(write)).ToArray();
        RewindWrite[] done = open.Where(write => write.SessionId is not null).ToArray();
        if (done.Length == 0)
        {
            return null;
        }

        // What a committed write left, or null when somebody else has written since.
        static RewindCurrent? Left(RewindWrite write) =>
            write.Left?.WriterId == write.Caller.UserId ? write.Left : null;

        RewindWrite[] changed = done
            .Where(write => write.Before is null
                || Left(write) is not { } left
                || RewindState.Compare(write.Before.State, left.State) != RewindWhat.None)
            .ToArray();

        if (changed.Length == 0)
        {
            // Nothing an editor would notice. An entry that matched the item must still go on matching it.
            var follows = current is not null
                && stored is not null
                && (start is null || open[0].Before?.State.Fingerprint() == start.Fingerprint)
                && done.Any(write => write.Before is not null
                    && Left(write)?.State.Fingerprint() != write.Before.State.Fingerprint());
            if (!follows)
            {
                return null;
            }
        }

        if (current is null)
        {
            return stored is { EditedInBetweenBy: null } && SomebodyElse() is { } name
                ? stored with { EditedInBetweenBy = name }
                : null;
        }

        var what = stored?.What ?? RewindWhat.None;
        foreach (RewindWrite write in changed)
        {
            RewindState left = (Left(write) ?? write.Read!).State;
            what |= write.Before is null
                ? RewindWhat.Created | (left.Published ? RewindWhat.Published : RewindWhat.None)
                : RewindState.Compare(write.Before.State, left);
        }

        RewindChange? keeps = start ?? (changed.Length == 0 ? stored : null);
        var (snapshot, tooLarge) = keeps is null ? Snapshot(changed[0].Before) : (keeps.Snapshot, keeps.TooLarge);

        return (stored ?? New(sessionId, type, key, current.Name, what, now)) with
        {
            Name = current.Name,
            What = what,
            // No copy is kept of what has been deleted for good.
            Snapshot = stored?.What.HasFlag(RewindWhat.Deleted) == true ? null : snapshot,
            TooLarge = tooLarge,
            Fingerprint = current.State.Fingerprint(),
            EditedInBetweenBy = stored?.EditedInBetweenBy ?? SomebodyElse(),
            LastAt = now,
        };

        string? SomebodyElse()
        {
            // After a restart or a long pause, the session's first write is no longer known, only that there was one.
            // Only a write that has called back is known to have happened.
            RewindWrite earliest = writes.First(write => write.SessionId == sessionId);
            var first = (earliest.Folded ? earliest.Continues : start is not null) ? 0 : earliest.Sequence;
            RewindWrite? after = writes.FirstOrDefault(write =>
                write.Sequence > first && write.Found is not null && write.Found.UserId != caller.UserId);
            if (after is not null)
            {
                return after.Found!.Name;
            }

            // What a write left was theirs, though a sort by the API user may have signed the item since.
            RewindWrite? taken = done.FirstOrDefault(write => write.Left!.WriterId != caller.UserId);
            if (taken is not null)
            {
                return RewindHistory.Name(taken.Left!);
            }

            // They saved before the item was read: what was read is theirs.
            RewindWrite? overwritten = done.FirstOrDefault(write => write.Read!.WriterId != caller.UserId);
            if (overwritten is not null)
            {
                return RewindHistory.Name(overwritten.Read!);
            }

            // The session left the item one way and then found it another. This one can name the API user itself.
            if (start?.Fingerprint is { } expected
                && open[0].Before is { } before
                && before.State.Fingerprint() != expected)
            {
                return RewindHistory.Name(before);
            }

            // Another client of the API user wrote in between: named by who was found on coming back.
            RewindWrite? other = writes.FirstOrDefault(write => !write.Folded
                && (write.Caller.UserKey != caller.UserKey || write.Caller.ClientSessionId != caller.ClientSessionId)
                && write.Sequence > done[0].Sequence
                && write.Sequence < done[^1].Sequence);

            return other is null ? null : open.First(write => write.Sequence > other.Sequence).Found?.Name;
        }
    }

    private static (string? Snapshot, bool TooLarge) Snapshot(RewindCurrent? before)
    {
        string? snapshot = before?.State.ToJson();
        bool tooLarge = snapshot is not null && Encoding.UTF8.GetByteCount(snapshot) > MaxSnapshotBytes;

        return (tooLarge ? null : snapshot, tooLarge);
    }
}

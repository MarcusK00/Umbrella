using System.Text;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// What is remembered about one session's writes to one item, as callbacks of writes made at nearly the same moment can
/// run in any order. <paramref name="Touch"/> is the number of the write the snapshot came from (without an entry, of the
/// first that was found to change nothing; 0 for a snapshot from before anything remembered), and
/// <paramref name="Writer"/> names somebody else who wrote what that write found. <paramref name="ReadAt"/> is the last
/// number given out when the entry's fingerprint was read, and <paramref name="Between"/> names somebody else who wrote
/// between two of the session's writes.
/// </summary>
internal sealed record RewindSeen(Guid? EntryId, long Touch, string? Writer, long ReadAt, string? Between, DateTime At);

/// <summary>What one write of a recorded caller does to the session's entry for the item.</summary>
internal static class RewindEntries
{
    private const int MaxSnapshotBytes = 2 * 1024 * 1024;
    private const string UnknownWriter = "Unknown user";

    public static RewindChange New(
        Guid sessionId,
        RewindItemType type,
        Guid key,
        string name,
        RewindWhat what,
        DateTime now) =>
        new(Guid.NewGuid(), sessionId, type, key, name, what, null, null, false, null, now, now, null, null);

    /// <summary>
    /// <paramref name="after"/> is the item as it was read once the write had committed, when <paramref name="readAt"/>
    /// was the last number given out: it can hold later writes too, other people's included. Returns the entry to store,
    /// or null to leave it as it is, and what to remember.
    /// </summary>
    public static (RewindChange? Change, RewindSeen Seen) Write(
        RewindChange? entry,
        RewindSeen? seen,
        Guid sessionId,
        RewindItemType type,
        Guid key,
        RewindCaller caller,
        RewindTouch touch,
        RewindCurrent after,
        long readAt,
        DateTime now)
    {
        // What was remembered about another entry, of an earlier session, says nothing about this one.
        if (seen?.EntryId is { } id && id != entry?.Id)
        {
            seen = null;
        }

        RewindCurrent? before = touch.Before;
        string fingerprint = after.State.Fingerprint();
        string? previous = before?.State.Fingerprint();
        RewindWhat what = before is null
            ? RewindWhat.Created | (after.State.Published ? RewindWhat.Published : RewindWhat.None)
            : RewindState.Compare(before.State, after.State);

        string? other = before is not null && before.WriterId != caller.UserId ? Name(before) : null;
        // A write that began before the fingerprint was read is in it already, so comparing the two says nothing.
        bool concurrent = seen is not null && touch.Sequence <= seen.ReadAt;
        bool earlier = seen is not null && touch.Sequence < seen.Touch;
        bool differs = entry?.Fingerprint is not null && previous is not null && previous != entry.Fingerprint;

        RewindSeen next;
        if (seen is null)
        {
            next = entry is null
                ? new RewindSeen(null, touch.Sequence, other, 0, null, now)
                : new RewindSeen(entry.Id, 0, null, 0, differs ? other : null, now);
        }
        else if (earlier)
        {
            // Whoever wrote what the later write found did so after this one.
            next = seen with { Touch = touch.Sequence, Writer = other, Between = seen.Between ?? seen.Writer, At = now };
        }
        else if (entry is not null)
        {
            next = seen with { Between = seen.Between ?? (concurrent || differs ? other : null), At = now };
        }
        else
        {
            next = seen with
            {
                Touch = what == RewindWhat.None ? seen.Touch : touch.Sequence,
                Writer = seen.Writer ?? other,
                At = now,
            };
        }

        // Somebody else saved before the item was read: what was read is theirs.
        string? overwrittenBy = after.WriterId != caller.UserId ? Name(after) : null;

        if (entry is null)
        {
            if (what == RewindWhat.None)
            {
                return (null, next);
            }

            (string? snapshot, bool tooLarge) = Snapshot(before);
            RewindChange created = New(sessionId, type, key, after.Name, what, now) with
            {
                Snapshot = snapshot,
                TooLarge = tooLarge,
                Fingerprint = fingerprint,
                EditedInBetweenBy = next.Between ?? overwrittenBy,
            };

            return (created, next with { EntryId = created.Id, ReadAt = readAt });
        }

        if (!earlier && what == RewindWhat.None)
        {
            // Nothing an editor would notice. An entry that matched the item must go on matching it, and a person's edit
            // that the fingerprint already holds can only be told by name.
            bool matched = previous == entry.Fingerprint && fingerprint != previous;
            bool unnamed = concurrent && next.Between is not null && entry.EditedInBetweenBy is null;
            if (!matched && !unnamed)
            {
                return (null, next);
            }

            RewindChange kept = entry with { EditedInBetweenBy = entry.EditedInBetweenBy ?? next.Between, LastAt = now };

            return matched
                ? (kept with { Fingerprint = fingerprint }, next with { ReadAt = readAt })
                : (kept, next);
        }

        // The session left the item one way and now finds it another: somebody else has been there. Not so when the
        // difference is this session's own next write, which was in the fingerprint before it was recorded.
        bool mismatch = !earlier && differs && !(concurrent && touch.FollowsOwn);

        RewindChange updated = entry with
        {
            Name = after.Name,
            What = entry.What | what,
            EditedInBetweenBy = entry.EditedInBetweenBy ?? next.Between ?? (mismatch ? Name(before!) : null) ?? overwrittenBy,
            Fingerprint = fingerprint,
            LastAt = now,
        };

        if (earlier)
        {
            // This is the older state, so it is the one to restore.
            (string? snapshot, bool tooLarge) = Snapshot(before);
            updated = updated with { Snapshot = snapshot, TooLarge = tooLarge };
        }

        return (updated, next with { ReadAt = readAt });
    }

    private static string Name(RewindCurrent item) => item.WriterName ?? UnknownWriter;

    private static (string? Snapshot, bool TooLarge) Snapshot(RewindCurrent? before)
    {
        string? snapshot = before?.State.ToJson();
        bool tooLarge = snapshot is not null && Encoding.UTF8.GetByteCount(snapshot) > MaxSnapshotBytes;

        return (tooLarge ? null : snapshot, tooLarge);
    }
}

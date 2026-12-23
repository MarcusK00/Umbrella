using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// Turns what an API user writes into sessions and changes. <see cref="Touching"/> only reads, as it runs inside the
/// save's transaction; everything is stored once that has committed. No method throws: an exception would fail a save,
/// or turn a stored one into an error. There is one recorder in the process, as its lock and the states of background
/// work must be shared.
/// </summary>
public sealed class RewindRecorder(
    IRewindRepository repository,
    IRewindContentAccess content,
    IRewindScope scope,
    IRewindCallerProvider callers,
    IOptions<RewindOptions> options,
    TimeProvider time,
    ILogger<RewindRecorder> logger)
{
    private const int MaxSnapshotBytes = 2 * 1024 * 1024;
    private const string UnknownWriter = "Unknown user";

    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MaxSessionLength = TimeSpan.FromHours(24);
    private static readonly TimeSpan BackgroundStateLifetime = TimeSpan.FromMinutes(10);

    // Held while entries are read and written, so parallel changes to one item end up in one entry. A person's save
    // never waits for it.
    private readonly Lock _gate = new();

    private readonly ConcurrentDictionary<Guid, (RewindTouch Touch, DateTime At)> _background = new();

    /// <summary>One thing to store: gives the row to save from the session's entry for the item, or null for none.</summary>
    private sealed record Pending(RewindItemType Type, Guid Key, Func<RewindChange?, Guid, DateTime, RewindChange?> Apply);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Call before items are written. <paramref name="existing"/> are read as they are now; <paramref name="created"/>
    /// are new. With nobody signed in only <paramref name="background"/> writes are kept, until
    /// <see cref="BackgroundPublished"/> says who they belong to.
    /// </summary>
    public void Touching(
        RewindItemType type,
        IReadOnlyCollection<Guid> existing,
        IReadOnlyCollection<Guid> created,
        bool background = false)
    {
        try
        {
            if (!options.Value.Enabled)
            {
                return;
            }

            RewindCaller? caller = null;
            if (callers.HasCurrentUser)
            {
                caller = callers.Current();
                if (caller is null)
                {
                    return;
                }
            }
            else if (!background)
            {
                return;
            }

            if (!repository.IsReady)
            {
                return;
            }

            RewindBuffer buffer = scope.Buffer(Committed);
            Guid[] unseen = existing.Where(key => !buffer.Has(type, key)).Distinct().ToArray();
            if (unseen.Length > 0)
            {
                ReadBefore(buffer, type, unseen, caller);
            }

            foreach (Guid key in created)
            {
                buffer.Add(type, key, new RewindTouch(caller, null));
            }

            buffer.Filled();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Rewind could not record a change to {Type}. The save goes on.", type);
        }
    }

    /// <summary>
    /// Call when items are published with nobody signed in. Publishing with descendants runs in the background and is
    /// recorded for the API user who wrote the items; anything else, such as a scheduled publish, isn't.
    /// </summary>
    public void BackgroundPublished(IReadOnlyCollection<(Guid Key, int WriterId)> items, bool includeDescendants)
    {
        try
        {
            var published = new List<(Guid Key, int WriterId, RewindTouch Touch)>();
            foreach ((Guid key, int writerId) in items)
            {
                if (_background.TryRemove(key, out (RewindTouch Touch, DateTime At) state))
                {
                    published.Add((key, writerId, state.Touch));
                }
            }

            if (!includeDescendants || published.Count == 0 || !options.Value.Enabled || !repository.IsReady)
            {
                return;
            }

            foreach (var writer in published.GroupBy(item => item.WriterId))
            {
                if (callers.FromWriter(writer.Key) is { } caller)
                {
                    Record(caller, anyClient: true, writer.Select(item => (RewindItemType.Document, item.Key, item.Touch)).ToArray());
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Rewind could not record a background publish.");
        }
    }

    /// <summary>For items that have no snapshot and can't be undone; only notes that the session changed them.</summary>
    public void Listed(RewindItemType type, Guid key, string name, RewindWhat what)
    {
        try
        {
            if (!options.Value.Enabled || callers.Current() is not { } caller || !repository.IsReady)
            {
                return;
            }

            lock (_gate)
            {
                Store(caller, anyClient: false, [new Pending(type, key, (entry, sessionId, now) => entry is null
                    ? NewChange(sessionId, type, key, name, what, now)
                    : entry with { Name = name, What = entry.What | what, LastAt = now })]);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Rewind could not record a change to {Type}.", type);
        }
    }

    /// <summary>
    /// Call when items are deleted for good, whoever did it: no copy of their content is kept. For a recorded caller the
    /// delete is also listed.
    /// </summary>
    public void Deleted(RewindItemType type, IReadOnlyCollection<(Guid Key, string Name)> items)
    {
        try
        {
            if (items.Count == 0 || !repository.IsReady)
            {
                return;
            }

            // Also while recording is off, and without the lock: a person's delete must not wait.
            foreach ((Guid key, _) in items)
            {
                try
                {
                    repository.ForgetItem(type, key);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Rewind could not forget the deleted {Type} {Key}.", type, key);
                }
            }

            if (!options.Value.Enabled || callers.Current() is not { } caller)
            {
                return;
            }

            lock (_gate)
            {
                Store(caller, anyClient: false, items.Select(item => new Pending(type, item.Key, (entry, sessionId, now) => entry is null
                    ? NewChange(sessionId, type, item.Key, item.Name, RewindWhat.Deleted, now)
                    : entry with
                    {
                        Name = item.Name,
                        What = entry.What | RewindWhat.Deleted,
                        Snapshot = null,
                        LastAt = now,
                    })).ToArray());
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Rewind could not record a delete of {Type}.", type);
        }
    }

    private void ReadBefore(RewindBuffer buffer, RewindItemType type, Guid[] keys, RewindCaller? caller)
    {
        IReadOnlyDictionary<Guid, RewindCurrent>? before = null;
        try
        {
            before = content.Read(type, keys);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Rewind could not read {Type} before a save. The save goes on.", type);
        }

        foreach (Guid key in keys)
        {
            buffer.Add(type, key, before is null
                ? new RewindTouch(caller, null, Unreadable: true)
                : new RewindTouch(caller, before.GetValueOrDefault(key)));
        }
    }

    private void Committed(RewindBuffer buffer)
    {
        try
        {
            DateTime now = Now;
            if (buffer.Items.Any(item => item.Value.Caller is null))
            {
                // Publishes that never said who they were for.
                foreach (var state in _background.Where(state => now - state.Value.At > BackgroundStateLifetime))
                {
                    _background.TryRemove(state);
                }
            }

            foreach (var ((_, key), touch) in buffer.Items.Where(item => item.Value.Caller is null))
            {
                _background[key] = (touch, now);
            }

            foreach (var caller in buffer.Items.Where(item => item.Value.Caller is not null).GroupBy(item => item.Value.Caller!))
            {
                Record(caller.Key, anyClient: false, caller.Select(item => (item.Key.Type, item.Key.Key, item.Value)).ToArray());
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Rewind could not record a save.");
        }
    }

    // Reads the items as they are now and stores what differs from before. The read is inside the lock, so the entry
    // stored last describes the newest state.
    private void Record(
        RewindCaller caller,
        bool anyClient,
        IReadOnlyCollection<(RewindItemType Type, Guid Key, RewindTouch Touch)> items)
    {
        lock (_gate)
        {
            var pending = new List<Pending>();
            var incomplete = items.Any(item => item.Touch.Unreadable);
            foreach (var type in items.Where(item => !item.Touch.Unreadable).GroupBy(item => item.Type))
            {
                try
                {
                    IReadOnlyDictionary<Guid, RewindCurrent> after = content.Read(type.Key, type.Select(item => item.Key).ToArray());
                    foreach ((RewindItemType itemType, Guid key, RewindTouch touch) in type)
                    {
                        if (after.TryGetValue(key, out RewindCurrent? current))
                        {
                            pending.Add(new Pending(itemType, key, (entry, sessionId, now) =>
                                Changed(entry, sessionId, itemType, key, touch.Before, current, now)));
                        }
                    }
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Rewind could not read {Type} after a save.", type.Key);
                    incomplete = true;
                }
            }

            Store(caller, anyClient, pending, incomplete);
        }
    }

    private static RewindChange? Changed(
        RewindChange? entry,
        Guid sessionId,
        RewindItemType type,
        Guid key,
        RewindCurrent? before,
        RewindCurrent after,
        DateTime now)
    {
        string fingerprint = after.State.Fingerprint();
        string? previous = before?.State.Fingerprint();
        RewindWhat what = before is null
            ? RewindWhat.Created | (after.State.Published ? RewindWhat.Published : RewindWhat.None)
            : RewindState.Compare(before.State, after.State);

        if (what == RewindWhat.None)
        {
            // Nothing an editor would notice, but an entry that matched the item must go on matching it.
            return entry is not null && previous == entry.Fingerprint && fingerprint != previous
                ? entry with { Fingerprint = fingerprint, LastAt = now }
                : null;
        }

        if (entry is null)
        {
            string? snapshot = before?.State.ToJson();
            bool tooLarge = snapshot is not null && Encoding.UTF8.GetByteCount(snapshot) > MaxSnapshotBytes;

            return NewChange(sessionId, type, key, after.Name, what, now) with
            {
                Snapshot = tooLarge ? null : snapshot,
                TooLarge = tooLarge,
                Fingerprint = fingerprint,
            };
        }

        // The session left the item one way and now finds it another: somebody else has been there.
        bool editedInBetween = entry.Fingerprint is not null && previous is not null && previous != entry.Fingerprint;

        return entry with
        {
            Name = after.Name,
            What = entry.What | what,
            EditedInBetweenBy = entry.EditedInBetweenBy ?? (editedInBetween ? before!.WriterName ?? UnknownWriter : null),
            Fingerprint = fingerprint,
            LastAt = now,
        };
    }

    private static RewindChange NewChange(
        Guid sessionId,
        RewindItemType type,
        Guid key,
        string name,
        RewindWhat what,
        DateTime now) =>
        new(Guid.NewGuid(), sessionId, type, key, name, what, null, null, false, null, now, now, null, null);

    // Only under the lock. One item that can't be stored doesn't stop the others, but the session then says it is
    // missing some.
    private void Store(RewindCaller caller, bool anyClient, IReadOnlyCollection<Pending> items, bool incomplete = false)
    {
        if (items.Count == 0 && !incomplete)
        {
            return;
        }

        DateTime now = Now;
        RewindSession session = CurrentSession(caller, anyClient, now);
        var saved = false;
        foreach (Pending item in items)
        {
            try
            {
                RewindChange? change = item.Apply(repository.FindChange(session.Id, item.Type, item.Key), session.Id, now);
                if (change is null)
                {
                    continue;
                }

                if (!saved)
                {
                    repository.SaveSession(session);
                    saved = true;
                }

                Save(change, item, now);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Rewind could not store a change to {Type} {Key}.", item.Type, item.Key);
                incomplete = true;
            }
        }

        if (!incomplete)
        {
            return;
        }

        try
        {
            repository.SaveSession(session with { Incomplete = true });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Rewind could not mark session {Session} as incomplete.", session.Id);
        }
    }

    // Another server can have added the entry since it was looked for: then that one is updated, once.
    private void Save(RewindChange change, Pending item, DateTime now)
    {
        try
        {
            repository.SaveChange(change);
        }
        catch (Exception)
        {
            if (repository.FindChange(change.SessionId, item.Type, item.Key) is not { } other || other.Id == change.Id)
            {
                throw;
            }

            if (item.Apply(other, change.SessionId, now) is { } again)
            {
                repository.SaveChange(again);
            }
        }
    }

    // The session to write to now, not yet saved: the latest one while it is still going, otherwise a new one.
    private RewindSession CurrentSession(RewindCaller caller, bool anyClient, DateTime now)
    {
        RewindSession? latest = repository.FindLatestSession(caller.UserKey, caller.ClientSessionId, anyClient);
        if (latest is { Closed: false } && now - latest.LastChange <= Pause && now - latest.FirstChange < MaxSessionLength)
        {
            return latest with { LastChange = now, ClientName = latest.ClientName ?? caller.ClientName };
        }

        return new RewindSession(Guid.NewGuid(), caller.UserKey, caller.ClientSessionId, caller.ClientName, now, now, false, false);
    }
}

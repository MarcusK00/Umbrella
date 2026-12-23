using System.Collections.Concurrent;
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
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MaxSessionLength = TimeSpan.FromHours(24);
    // No callback runs this long after its write, so nothing older is needed to put writes in order.
    private static readonly TimeSpan MemoryLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Tidying = TimeSpan.FromMinutes(1);

    // Held while entries are read and written, so parallel changes to one item end up in one entry. A person's save
    // never waits for it.
    private readonly Lock _gate = new();

    private readonly ConcurrentDictionary<Guid, (RewindTouch Touch, DateTime At)> _background = new();

    // Numbers writes and deletes in the order they happen.
    private long _sequence;

    // The caller of each item's latest write, to tell a session's own next write from another session's.
    private readonly ConcurrentDictionary<(RewindItemType Type, Guid Key), (Guid? User, Guid? Client, DateTime At)> _lastWrite = new();

    // By user, client session and item. Only used under the lock.
    private readonly ConcurrentDictionary<(Guid User, Guid? Client, RewindItemType Type, Guid Key), RewindSeen> _seen = new();

    // Items deleted for good, noted without the lock.
    private readonly ConcurrentDictionary<(RewindItemType Type, Guid Key), (long Sequence, DateTime At)> _deleted = new();

    private DateTime _tidied;

    /// <summary>
    /// One thing to store. <paramref name="Apply"/> gives the row to save, or null for none, from the session's entry for
    /// the item and what is remembered about it, and what to remember from now on. <paramref name="Sequence"/> is the
    /// write's number.
    /// </summary>
    private sealed record Pending(
        RewindItemType Type,
        Guid Key,
        long Sequence,
        Func<RewindChange?, RewindSeen?, Guid, DateTime, (RewindChange? Change, RewindSeen? Seen)> Apply);

    // For entries without content: there is nothing to remember about them, and nothing to forget after a delete.
    private static Pending Plain(RewindItemType type, Guid key, Func<RewindChange?, Guid, DateTime, RewindChange> apply) =>
        new(type, key, long.MaxValue, (entry, _, sessionId, now) => (apply(entry, sessionId, now), null));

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

            foreach (Guid key in created.Where(key => !buffer.Has(type, key)))
            {
                buffer.Add(type, key, Touch(type, key, caller, null));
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
                Store(caller, anyClient: false, [Plain(type, key, (entry, sessionId, now) => entry is null
                    ? RewindEntries.New(sessionId, type, key, name, what, now)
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
            DateTime at = Now;
            foreach ((Guid key, _) in items)
            {
                // Noted first: a change being stored right now is forgotten by whoever stores it.
                _deleted[(type, key)] = (Interlocked.Increment(ref _sequence), at);
                try
                {
                    repository.ForgetItem(type, key);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Rewind could not forget the deleted {Type} {Key}.", type, key);
                }
            }

            Tidy(at);

            if (!options.Value.Enabled || callers.Current() is not { } caller)
            {
                return;
            }

            lock (_gate)
            {
                Store(caller, anyClient: false, items.Select(item => Plain(type, item.Key, (entry, sessionId, now) => entry is null
                    ? RewindEntries.New(sessionId, type, item.Key, item.Name, RewindWhat.Deleted, now)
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
                ? Touch(type, key, caller, null) with { Unreadable = true }
                : Touch(type, key, caller, before.GetValueOrDefault(key)));
        }
    }

    // Numbers a write. Called while its transaction holds the tree's write lock, so no other write of the item gets in
    // between.
    private RewindTouch Touch(RewindItemType type, Guid key, RewindCaller? caller, RewindCurrent? before)
    {
        bool followsOwn = caller is not null
            && _lastWrite.TryGetValue((type, key), out (Guid? User, Guid? Client, DateTime At) last)
            && last.User == caller.UserKey
            && last.Client == caller.ClientSessionId;
        _lastWrite[(type, key)] = (caller?.UserKey, caller?.ClientSessionId, Now);

        return new RewindTouch(caller, before, Sequence: Interlocked.Increment(ref _sequence), FollowsOwn: followsOwn);
    }

    // What is kept in memory stays small: entries older than any write still on its way are dropped, now and then.
    private void Tidy(DateTime now)
    {
        if (now - _tidied < Tidying)
        {
            return;
        }

        _tidied = now;
        DateTime oldest = now - MemoryLifetime;
        Drop(_background, state => state.At < oldest);
        Drop(_lastWrite, write => write.At < oldest);
        Drop(_seen, seen => seen.At < oldest);
        Drop(_deleted, gone => gone.At < oldest);
    }

    private static void Drop<TKey, TValue>(ConcurrentDictionary<TKey, TValue> memory, Func<TValue, bool> old)
        where TKey : notnull
    {
        // Removed only if it is still the value that was looked at.
        foreach (KeyValuePair<TKey, TValue> item in memory.Where(item => old(item.Value)))
        {
            memory.TryRemove(item);
        }
    }

    private void Committed(RewindBuffer buffer)
    {
        try
        {
            DateTime now = Now;
            // Publishes that never said who they were for go too.
            Tidy(now);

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
                    // Taken after the read: a write numbered by now may be in what was read.
                    long readAt = Interlocked.Read(ref _sequence);
                    foreach ((RewindItemType itemType, Guid key, RewindTouch touch) in type)
                    {
                        if (after.TryGetValue(key, out RewindCurrent? current))
                        {
                            pending.Add(new Pending(itemType, key, touch.Sequence, (entry, seen, sessionId, now) =>
                                RewindEntries.Write(entry, seen, sessionId, itemType, key, caller, touch, current, readAt, now)));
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
                var remembered = (session.UserKey, session.ClientSessionId, item.Type, item.Key);
                RewindSeen? seen = _seen.GetValueOrDefault(remembered);
                (RewindChange? change, RewindSeen? next) = item.Apply(
                    repository.FindChange(session.Id, item.Type, item.Key), seen, session.Id, now);
                if (change is not null)
                {
                    if (!saved)
                    {
                        repository.SaveSession(session);
                        saved = true;
                    }

                    next = Save(change, next, seen, item, now);

                    // Deleted for good after this write: the delete may have looked before there was anything to forget.
                    if (_deleted.TryGetValue((item.Type, item.Key), out (long Sequence, DateTime At) gone)
                        && item.Sequence < gone.Sequence)
                    {
                        repository.ForgetItem(item.Type, item.Key);
                    }
                }

                if (next is not null)
                {
                    _seen[remembered] = next;
                }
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
    private RewindSeen? Save(RewindChange change, RewindSeen? next, RewindSeen? seen, Pending item, DateTime now)
    {
        try
        {
            repository.SaveChange(change);
            return next;
        }
        catch (Exception)
        {
            if (repository.FindChange(change.SessionId, item.Type, item.Key) is not { } other || other.Id == change.Id)
            {
                throw;
            }

            (RewindChange? again, RewindSeen? remember) = item.Apply(other, seen, change.SessionId, now);
            if (again is not null)
            {
                repository.SaveChange(again);
            }

            return remember;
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

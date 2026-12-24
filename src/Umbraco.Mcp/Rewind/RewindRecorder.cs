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

    // What is known about each item's recorded writes. The lock is held only to look or to change, never while anything
    // is read or stored: a save adds to it while it holds the tree's write lock, which a callback's reads wait for.
    private readonly Lock _memory = new();
    private readonly Dictionary<(RewindItemType Type, Guid Key), RewindHistory> _histories = new();

    // The ids of sessions that have nothing stored yet, by user and client session, so that the callbacks of their first
    // writes agree on the session.
    private readonly ConcurrentDictionary<(Guid User, Guid? Client), (Guid Id, DateTime At)> _unsaved = new();

    // Items deleted for good, noted without the lock.
    private readonly ConcurrentDictionary<(RewindItemType Type, Guid Key), (long Sequence, DateTime At)> _deleted = new();

    private DateTime _tidied;

    /// <summary>
    /// One thing to store. <paramref name="Apply"/> gives the row to save, or null for none, from the session's entry for
    /// the item. <paramref name="Sequence"/> is the write's number.
    /// </summary>
    private sealed record Pending(
        RewindItemType Type,
        Guid Key,
        long Sequence,
        Func<RewindChange?, Guid, DateTime, RewindChange?> Apply);

    // For entries without content: there is nothing to forget after a delete.
    private static Pending Plain(RewindItemType type, Guid key, Func<RewindChange?, Guid, DateTime, RewindChange> apply) =>
        new(type, key, long.MaxValue, apply);

    /// <summary>One write of a committed transaction. <paramref name="Stored"/> is false when it wrote nothing.</summary>
    private sealed record Written(RewindItemType Type, Guid Key, RewindTouch Touch, bool Stored);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Call before items are written. <paramref name="existing"/> are read as they are now; <paramref name="created"/>
    /// are new. With nobody signed in only <paramref name="background"/> writes are kept, until
    /// <see cref="BackgroundPublished"/> says who they belong to. <paramref name="stored"/> says for an item, once the
    /// write has committed, whether anything was stored for it (<see cref="RewindStored"/>).
    /// </summary>
    public void Touching(
        RewindItemType type,
        IReadOnlyCollection<Guid> existing,
        IReadOnlyCollection<Guid> created,
        bool background = false,
        IReadOnlyDictionary<Guid, Func<bool>>? stored = null)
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

            RewindBuffer buffer = scope.Buffer(Committed, RolledBack);
            Guid[] unseen = existing.Where(key => !buffer.Has(type, key)).Distinct().ToArray();
            if (unseen.Length > 0)
            {
                ReadBefore(buffer, type, unseen, caller);
            }

            foreach (Guid key in created.Where(key => !buffer.Has(type, key)))
            {
                buffer.Add(type, key, Touch(type, key, caller, null));
            }

            foreach (Guid key in existing.Concat(created).Where(key => buffer.Has(type, key)))
            {
                buffer.Watch(type, key, stored?.GetValueOrDefault(key));
            }

            buffer.Filled();
        }
        catch (Exception ex)
        {
            logger.LogError(
                "Rewind could not record a change to {Type}. The save goes on. {Failure}",
                type, RewindLog.Describe(ex));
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
                    Record(
                        caller,
                        anyClient: true,
                        writer.Select(item => new Written(RewindItemType.Document, item.Key, item.Touch, Stored: true)).ToArray());
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError("Rewind could not record a background publish. {Failure}", RewindLog.Describe(ex));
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
            logger.LogError("Rewind could not record a change to {Type}. {Failure}", type, RewindLog.Describe(ex));
        }
    }

    /// <summary>
    /// Call when something was changed that the CMS's notifications don't tell about, once it has succeeded.
    /// <paramref name="name"/> is null when it isn't known: the entry then keeps the name it has, or gets the
    /// <paramref name="label"/>. <paramref name="detail"/> gives the detail to store from the one that is.
    /// </summary>
    public void Noted(
        RewindItemType type, Guid key, string? name, string label, RewindWhat what, Func<string?, string> detail)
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
                    ? RewindEntries.New(sessionId, type, key, name ?? label, what, now) with { Detail = detail(null) }
                    : entry with
                    {
                        Name = name ?? entry.Name,
                        What = entry.What | what,
                        LastAt = now,
                        Detail = detail(entry.Detail),
                    })]);
            }
        }
        catch (Exception ex)
        {
            logger.LogError("Rewind could not record a change to {Type}. {Failure}", type, RewindLog.Describe(ex));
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
            }

            try
            {
                repository.ForgetItems(type, items.Select(item => item.Key).ToArray());
            }
            catch (Exception ex)
            {
                logger.LogError(
                    "Rewind could not forget {Count} deleted items of type {Type}. {Failure}",
                    items.Count, type, RewindLog.Describe(ex));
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
            logger.LogError("Rewind could not record a delete of {Type}. {Failure}", type, RewindLog.Describe(ex));
        }
    }

    /// <summary>
    /// Call before an undo changes the first item of a session, so that what the AI writes from then on goes into a new
    /// one. False when the session couldn't be closed. Never call it while holding a tree's lock: the recorder reads
    /// content while it holds its own.
    /// </summary>
    public bool CloseSession(Guid sessionId)
    {
        try
        {
            lock (_gate)
            {
                // Read here: storing a change rewrites the whole row, which would reopen a session closed outside.
                if (repository.GetSession(sessionId) is not { } session)
                {
                    return false;
                }

                if (!session.Closed)
                {
                    repository.SaveSession(session with { Closed = true });
                }

                return true;
            }
        }
        catch (Exception ex)
        {
            logger.LogError("Rewind could not close session {Session}. {Failure}", sessionId, RewindLog.Describe(ex));
            return false;
        }
    }

    /// <summary>
    /// Call once an undo has committed: notes on the session's entry for the item who undid it, and when. False when
    /// that couldn't be stored. Like <see cref="CloseSession"/>, never call it while holding a tree's lock.
    /// </summary>
    public bool MarkUndone(Guid sessionId, RewindItemType type, Guid itemKey, string by)
    {
        try
        {
            lock (_gate)
            {
                if (repository.FindChange(sessionId, type, itemKey) is not { } change)
                {
                    return false;
                }

                repository.SaveChange(change with { UndoneAt = Now, UndoneBy = by });

                // Deleted for good since the entry was read: its snapshot must not come back.
                if (_deleted.ContainsKey((type, itemKey)))
                {
                    repository.ForgetItems(type, [itemKey]);
                }

                return true;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(
                "Rewind could not mark {Type} {Key} as undone. {Failure}",
                type, itemKey, RewindLog.Describe(ex));
            return false;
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
            logger.LogError(
                "Rewind could not read {Type} before a save. The save goes on. {Failure}",
                type, RewindLog.Describe(ex));
        }

        foreach (Guid key in keys)
        {
            buffer.Add(type, key, Touch(type, key, caller, before?.GetValueOrDefault(key), unreadable: before is null));
        }
    }

    // Numbers a write and notes what it found. Called while its transaction holds the tree's write lock, so that no other
    // write of the item gets in between. A copy is the exception, and only ever a new item.
    private RewindTouch Touch(
        RewindItemType type,
        Guid key,
        RewindCaller? caller,
        RewindCurrent? before,
        bool unreadable = false)
    {
        var touch = new RewindTouch(caller, before, unreadable, Interlocked.Increment(ref _sequence));
        if (caller is not null && !unreadable)
        {
            lock (_memory)
            {
                History(type, key).Add(touch.Sequence, caller, before, Now);
            }
        }

        return touch;
    }

    // Only under _memory.
    private RewindHistory History(RewindItemType type, Guid key)
    {
        if (!_histories.TryGetValue((type, key), out RewindHistory? history))
        {
            _histories[(type, key)] = history = new RewindHistory();
        }

        return history;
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
        Drop(_deleted, gone => gone.At < oldest);
        Drop(_unsaved, session => session.At < oldest);
        lock (_memory)
        {
            foreach (var item in _histories.Keys.ToArray())
            {
                if (_histories[item].Expire(oldest, now - MaxSessionLength))
                {
                    _histories.Remove(item);
                }
            }
        }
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

            Written[] items = buffer.Items
                .Select(item => new Written(item.Key.Type, item.Key.Key, item.Value, Stored(buffer, item.Key.Type, item.Key.Key)))
                .ToArray();

            foreach (Written item in items.Where(item => item.Touch.Caller is null && item.Stored))
            {
                _background[item.Key] = (item.Touch, now);
            }

            foreach (var caller in items.Where(item => item.Touch.Caller is not null).GroupBy(item => item.Touch.Caller!))
            {
                Record(caller.Key, anyClient: false, caller.ToArray());
            }
        }
        catch (Exception ex)
        {
            logger.LogError("Rewind could not record a save. {Failure}", RewindLog.Describe(ex));
        }
    }

    // What can't be told counts as stored.
    private bool Stored(RewindBuffer buffer, RewindItemType type, Guid key)
    {
        try
        {
            return buffer.Wrote(type, key);
        }
        catch (Exception ex)
        {
            logger.LogError(
                "Rewind could not tell whether {Type} {Key} was written. {Failure}",
                type, key, RewindLog.Describe(ex));
            return true;
        }
    }

    // Nothing of the transaction was written, so its writes never happened.
    private void RolledBack(RewindBuffer buffer)
    {
        try
        {
            Written[] items = buffer.Items
                .Select(item => new Written(item.Key.Type, item.Key.Key, item.Value, Stored: false))
                .ToArray();

            // Only recorded callers' writes are kept, so nobody else waits for the lock here.
            foreach (var caller in items.Where(item => item.Touch.Caller is not null).GroupBy(item => item.Touch.Caller!))
            {
                lock (_gate)
                {
                    Forget(caller.Key, caller.ToArray());
                    Close(caller);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError("Rewind could not drop a save that was rolled back. {Failure}", RewindLog.Describe(ex));
        }
    }

    // Reads the items as they are now and stores what differs from before. The read is inside the lock, so the entry
    // stored last describes the newest state.
    private void Record(RewindCaller caller, bool anyClient, IReadOnlyCollection<Written> items)
    {
        lock (_gate)
        {
            try
            {
                Update(caller, anyClient, items);
            }
            finally
            {
                Close(items);
            }
        }
    }

    // Only under _gate.
    private void Update(RewindCaller caller, bool anyClient, IReadOnlyCollection<Written> items)
    {
        Forget(caller, items.Where(item => !item.Stored).ToArray());

        var pending = new List<Pending>();
        Written[] written = items.Where(item => item.Stored).ToArray();
        var incomplete = written.Any(item => item.Touch.Unreadable);
        foreach (var type in written.Where(item => !item.Touch.Unreadable).GroupBy(item => item.Type))
        {
            try
            {
                IReadOnlyDictionary<Guid, RewindCurrent> after = content.Read(type.Key, type.Select(item => item.Key).ToArray());
                foreach (Written item in type)
                {
                    if (after.TryGetValue(item.Key, out RewindCurrent? current))
                    {
                        pending.Add(new Pending(item.Type, item.Key, item.Touch.Sequence, (entry, sessionId, now) =>
                            Work(entry, sessionId, item.Type, item.Key, caller, item.Touch, current, now)));
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogError(
                    "Rewind could not read {Type} after a save. {Failure}",
                    type.Key, RewindLog.Describe(ex));
                incomplete = true;
            }
        }

        Store(caller, anyClient, pending, incomplete);
    }

    // Only under _gate. These writes never happened. The session's entry for such an item is worked out again, as a
    // person's edit can have been taken for one the write that never was had seen first.
    private void Forget(RewindCaller caller, IReadOnlyCollection<Written> items)
    {
        foreach (Written item in items)
        {
            IReadOnlyList<RewindWrite> writes;
            RewindHistory? history;
            lock (_memory)
            {
                if (!_histories.TryGetValue((item.Type, item.Key), out history))
                {
                    continue;
                }

                history.Drop(item.Touch.Sequence);
                writes = history.Writes;
            }

            foreach (Guid sessionId in writes
                .Where(write => !write.Folded
                    && write.SessionId is not null
                    && write.Caller.UserKey == caller.UserKey
                    && write.Caller.ClientSessionId == caller.ClientSessionId)
                .Select(write => write.SessionId!.Value)
                .Distinct())
            {
                try
                {
                    if (repository.FindChange(sessionId, item.Type, item.Key) is not { } stored)
                    {
                        continue;
                    }

                    RewindChange? start;
                    lock (_memory)
                    {
                        start = history.Start(sessionId, stored);
                    }

                    if (RewindEntries.Work(stored, start, sessionId, item.Type, item.Key, caller, writes, null, Now)
                        is { } named)
                    {
                        repository.SaveChange(named);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogError(
                        "Rewind could not update the change to {Type} {Key}. {Failure}",
                        item.Type, item.Key, RewindLog.Describe(ex));
                }
            }
        }
    }

    // Ends the writes: one that didn't get recorded isn't waited for, and an item with nothing on its way is folded.
    private void Close(IEnumerable<Written> items)
    {
        lock (_memory)
        {
            foreach (Written item in items)
            {
                if (_histories.TryGetValue((item.Type, item.Key), out RewindHistory? history))
                {
                    history.Drop(item.Touch.Sequence);
                    history.FoldIfQuiet();
                }
            }
        }
    }

    // The entry for one item after one of its writes has committed, from everything known about its writes.
    private RewindChange? Work(
        RewindChange? stored,
        Guid sessionId,
        RewindItemType type,
        Guid key,
        RewindCaller caller,
        RewindTouch touch,
        RewindCurrent current,
        DateTime now)
    {
        IReadOnlyList<RewindWrite> writes;
        RewindChange? start;
        lock (_memory)
        {
            RewindHistory history = History(type, key);
            start = history.Start(sessionId, stored);
            history.Committed(touch.Sequence, caller, touch.Before, sessionId, current, start is not null, now);
            writes = history.Writes;
        }

        return RewindEntries.Work(stored, start, sessionId, type, key, caller, writes, current, now);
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
                RewindChange? change = item.Apply(repository.FindChange(session.Id, item.Type, item.Key), session.Id, now);
                if (change is null)
                {
                    continue;
                }

                if (!saved)
                {
                    SaveSession(session);
                    saved = true;
                }

                Save(change, item, now);

                // Deleted for good after this write: the delete may have looked before there was anything to forget.
                if (_deleted.TryGetValue((item.Type, item.Key), out (long Sequence, DateTime At) gone)
                    && item.Sequence < gone.Sequence)
                {
                    repository.ForgetItems(item.Type, [item.Key]);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(
                    "Rewind could not store a change to {Type} {Key}. {Failure}",
                    item.Type, item.Key, RewindLog.Describe(ex));
                incomplete = true;
            }
        }

        if (!incomplete)
        {
            return;
        }

        try
        {
            SaveSession(session with { Incomplete = true });
        }
        catch (Exception ex)
        {
            logger.LogError(
                "Rewind could not mark session {Session} as incomplete. {Failure}",
                session.Id, RewindLog.Describe(ex));
        }
    }

    private void SaveSession(RewindSession session)
    {
        repository.SaveSession(session);
        _unsaved.TryRemove((session.UserKey, session.ClientSessionId), out _);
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

            lock (_memory)
            {
                if (_histories.TryGetValue((item.Type, item.Key), out RewindHistory? history))
                {
                    history.Adopt(change.SessionId, other);
                }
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

        var client = (caller.UserKey, caller.ClientSessionId);
        Guid id = _unsaved.TryGetValue(client, out (Guid Id, DateTime At) unsaved) ? unsaved.Id : Guid.NewGuid();
        _unsaved[client] = (id, now);

        return new RewindSession(id, caller.UserKey, caller.ClientSessionId, caller.ClientName, now, now, false, false);
    }
}

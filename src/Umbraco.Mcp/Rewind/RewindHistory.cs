namespace Umbraco.Mcp.Rewind;

/// <summary>Whoever wrote an item last, as a write found it.</summary>
internal sealed record RewindWriter(int UserId, string Name);

/// <summary>
/// One write of a recorded caller. <paramref name="Before"/> is the item as the write found it (null for a new item) and
/// <paramref name="Found"/> who had written that. <see cref="SessionId"/> and <see cref="Read"/> are set by the write's
/// callback: the session it is recorded in, and the item as it was read then. Until then the write is on its way.
/// </summary>
internal sealed record RewindWrite(
    long Sequence,
    RewindCaller Caller,
    RewindCurrent? Before,
    RewindWriter? Found,
    DateTime At)
{
    public Guid? SessionId { get; init; }

    public RewindCurrent? Read { get; init; }

    /// <summary>No later write had been noted when it was read, so what was read is what this write left.</summary>
    public bool Alone { get; init; }

    /// <summary>
    /// The session had an entry for the item before this write was kept, so it has written the item before this.
    /// </summary>
    public bool Continues { get; init; }

    /// <summary>Its states are dropped: only its number, session and finding still matter.</summary>
    public bool Folded { get; init; }
}

/// <summary>
/// The recorded writes of one item, by all sessions, in the order of their numbers. While any of them is on its way, all
/// are kept in full, together with each session's entry as it was before them. After that only who was found, and each
/// session's first number, are kept. Not thread-safe.
/// </summary>
internal sealed class RewindHistory
{
    private const string UnknownWriter = "Unknown user";

    private readonly List<RewindWrite> _writes = new();
    private readonly Dictionary<Guid, RewindChange?> _start = new();
    private DateTime _used;

    public IReadOnlyList<RewindWrite> Writes => _writes.ToArray();

    public static string Name(RewindCurrent item) => item.WriterName ?? UnknownWriter;

    public RewindWrite Add(long sequence, RewindCaller caller, RewindCurrent? before, DateTime now)
    {
        _used = now;
        var index = _writes.FindIndex(write => write.Sequence >= sequence);
        if (index >= 0 && _writes[index].Sequence == sequence)
        {
            return _writes[index];
        }

        var added = new RewindWrite(
            sequence,
            caller,
            before,
            before is null ? null : new RewindWriter(before.WriterId, Name(before)),
            now);
        _writes.Insert(index < 0 ? _writes.Count : index, added);

        return added;
    }

    /// <summary>The write's callback: it is added if it is not there, as with a background publish.</summary>
    public void Committed(
        long sequence,
        RewindCaller caller,
        RewindCurrent? before,
        Guid sessionId,
        RewindCurrent read,
        bool continues,
        DateTime now)
    {
        RewindWrite write = Add(sequence, caller, before, now);
        var index = _writes.IndexOf(write);
        _writes[index] = write with
        {
            SessionId = sessionId,
            Read = read,
            Alone = index == _writes.Count - 1,
            Continues = continues,
        };
    }

    /// <summary>
    /// The session's entry before the writes kept in full, which is <paramref name="stored"/> the first time.
    /// </summary>
    public RewindChange? Start(Guid sessionId, RewindChange? stored)
    {
        if (!_start.TryGetValue(sessionId, out RewindChange? start))
        {
            _start[sessionId] = start = stored;
        }

        return start;
    }

    /// <summary>For an entry that another server added: it is older than anything kept here.</summary>
    public void Adopt(Guid sessionId, RewindChange other) => _start[sessionId] = other;

    /// <summary>With no write on its way, the entries as stored say all there is to say about the states.</summary>
    public void FoldIfQuiet()
    {
        if (_writes.Any(write => write.SessionId is null))
        {
            return;
        }

        _start.Clear();
        var sessions = new HashSet<Guid?>();
        _writes.RemoveAll(write =>
        {
            var first = sessions.Add(write.SessionId);
            return !first && (write.Found is null || write.Found.UserId == write.Caller.UserId);
        });

        for (var i = 0; i < _writes.Count; i++)
        {
            _writes[i] = _writes[i] with { Before = null, Read = null, Alone = false, Folded = true };
        }
    }

    /// <summary>
    /// Gives up on writes that have been on their way since before <paramref name="oldest"/>, as a save that was rolled
    /// back never calls back. Returns true when nothing has used the history since then.
    /// </summary>
    public bool Expire(DateTime oldest)
    {
        if (_writes.RemoveAll(write => write.SessionId is null && write.At < oldest) > 0)
        {
            FoldIfQuiet();
        }

        return _used < oldest;
    }
}

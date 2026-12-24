namespace Umbraco.Mcp.PointAndAsk;

/// <summary>
/// The requests of each person, in memory. Every call names the person, and one person's requests are never read or changed
/// through another's. The methods that return a bool give false for an unknown request, or one in another state.
/// </summary>
public interface IAskQueue
{
    /// <summary>Throws <see cref="InvalidOperationException"/> when the person's list is full, or when
    /// <paramref name="replyTo"/> isn't an unanswered question of theirs.</summary>
    Ask Add(Guid person, IReadOnlyList<AskPlace> places, string text, IReadOnlyList<AskPicture> pictures, Guid? replyTo);

    /// <summary>Oldest first.</summary>
    IReadOnlyList<Ask> GetAll(Guid person);

    /// <summary>Gives the next waiting request to the person's AI tool, once, and notes that the tool is listening.</summary>
    Ask? TakeNext(Guid person, Guid? sessionId);

    /// <summary>Working (a progress message), Done, Question or Failed, for a request that is being worked on.</summary>
    bool Answer(Guid person, Guid id, AskStatus status, string message);

    bool ShowOptions(Guid person, Guid id, IReadOnlyList<AskOption> options);

    /// <summary>Sends the request back with the kept option, ahead of the other waiting requests.</summary>
    bool Keep(Guid person, Guid id, AskKept kept);

    bool NoneOfThese(Guid person, Guid id, string comment);

    bool SendAgain(Guid person, Guid id);

    /// <summary>Only while nobody is working on it.</summary>
    bool Remove(Guid person, Guid id);

    void Clear(Guid person);

    bool IsListening(Guid person);
}

/// <summary>
/// A single process holds the requests, so a restart drops them. Nothing runs in the background: time that has passed is
/// worked out when somebody reads.
/// </summary>
public sealed class AskQueue(TimeProvider clock) : IAskQueue
{
    private const int MaxAsks = 50;
    private const long MaxPictureBytes = 30 * 1024 * 1024;

    private static readonly TimeSpan NoAnswerAfter = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan KeptFor = TimeSpan.FromHours(24);
    private static readonly TimeSpan ListeningFor = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, List<Ask>> _asks = new();
    private readonly Dictionary<Guid, DateTimeOffset> _lastCall = new();

    public Ask Add(
        Guid person, IReadOnlyList<AskPlace> places, string text, IReadOnlyList<AskPicture> pictures, Guid? replyTo)
    {
        lock (_lock)
        {
            List<Ask> asks = Current(person);
            if (replyTo is { } question
                && !asks.Exists(m => m.Id == question && m.Status == AskStatus.Question && !IsClosed(m, asks)))
            {
                throw new InvalidOperationException("The question is not open any more.");
            }

            // Worked out on a copy, so a refused request drops nothing.
            var kept = asks.ToList();
            long size = Size(pictures);
            while (kept.Count >= MaxAsks || kept.Sum(m => Size(m.Pictures)) + size > MaxPictureBytes)
            {
                bool tooMany = kept.Count >= MaxAsks;
                int closed = kept.FindIndex(m =>
                    m.Id != replyTo && IsClosed(m, kept) && (tooMany || m.Pictures.Count > 0));
                if (closed < 0)
                {
                    throw new InvalidOperationException(tooMany
                        ? "There are too many open requests. Wait for some to finish, or remove some."
                        : "The pictures of your open requests take up too much space. Wait for some to finish, or remove some.");
                }

                kept.RemoveAt(closed);
            }

            DateTimeOffset now = clock.GetUtcNow();
            var ask = new Ask(
                Guid.NewGuid(), places, text, pictures, replyTo, AskStatus.Waiting, null, [], null, null, now, now);
            kept.Add(ask);
            _asks[person] = kept;
            return ask;
        }
    }

    public IReadOnlyList<Ask> GetAll(Guid person)
    {
        lock (_lock)
        {
            return Current(person).ToList();
        }
    }

    public Ask? TakeNext(Guid person, Guid? sessionId)
    {
        lock (_lock)
        {
            _lastCall[person] = clock.GetUtcNow();
            List<Ask> asks = Current(person);
            Ask? next = asks.Find(m => m.Status == AskStatus.Waiting && m.Kept is not null)
                ?? asks.Find(m => m.Status == AskStatus.Waiting);
            return next is null
                ? null
                : Replace(asks, next with { Status = AskStatus.Working, Message = null, SessionId = sessionId });
        }
    }

    public bool Answer(Guid person, Guid id, AskStatus status, string message) =>
        status is AskStatus.Working or AskStatus.Done or AskStatus.Question or AskStatus.Failed
            ? Change(person, id, m => m.Status == AskStatus.Working, m => m with { Status = status, Message = message })
            : throw new ArgumentOutOfRangeException(nameof(status), status, "Not an answer.");

    public bool ShowOptions(Guid person, Guid id, IReadOnlyList<AskOption> options) => Change(
        person,
        id,
        m => m.Status == AskStatus.Working,
        m => m with { Status = AskStatus.Options, Message = null, Options = options, Kept = null });

    public bool Keep(Guid person, Guid id, AskKept kept) => Change(
        person,
        id,
        m => m.Status == AskStatus.Options,
        m => m with { Status = AskStatus.Waiting, Options = [], Kept = kept });

    public bool NoneOfThese(Guid person, Guid id, string comment) => Change(
        person,
        id,
        m => m.Status == AskStatus.Options,
        m => m with
        {
            Status = AskStatus.Waiting,
            Options = [],
            Kept = null,
            Text = m.Text + "\n\nNone of the versions fitted. " + comment,
        });

    public bool SendAgain(Guid person, Guid id) => Change(
        person,
        id,
        m => m.Status is AskStatus.Failed or AskStatus.NoAnswer,
        m => m with { Status = AskStatus.Waiting, Message = null });

    public bool Remove(Guid person, Guid id)
    {
        lock (_lock)
        {
            return Current(person).RemoveAll(m =>
                m.Id == id && m.Status != AskStatus.Working) > 0;
        }
    }

    public void Clear(Guid person)
    {
        lock (_lock)
        {
            _asks.Remove(person);
            _lastCall.Remove(person);
        }
    }

    public bool IsListening(Guid person)
    {
        lock (_lock)
        {
            return (_lastCall.TryGetValue(person, out DateTimeOffset last) && clock.GetUtcNow() - last <= ListeningFor)
                || Current(person).Exists(m => m.Status == AskStatus.Working);
        }
    }

    // A question is closed once it has been answered.
    private static bool IsClosed(Ask ask, List<Ask> all) =>
        ask.Status is AskStatus.Done or AskStatus.Failed or AskStatus.NoAnswer
        || (ask.Status == AskStatus.Question && all.Exists(m => m.ReplyTo == ask.Id));

    private static long Size(IReadOnlyList<AskPicture> pictures) => pictures.Sum(p => (long)p.Data.Length);

    private bool Change(Guid person, Guid id, Func<Ask, bool> from, Func<Ask, Ask> change)
    {
        lock (_lock)
        {
            List<Ask> asks = Current(person);
            if (asks.Find(m => m.Id == id) is not { } ask || !from(ask))
            {
                return false;
            }

            Replace(asks, change(ask));
            return true;
        }
    }

    private Ask Replace(List<Ask> asks, Ask ask)
    {
        Ask changed = ask with { ChangedAt = clock.GetUtcNow() };
        asks[asks.FindIndex(m => m.Id == ask.Id)] = changed;
        return changed;
    }

    /// <summary>The person's requests as they are now: the old ones gone, and those without an answer noted as such.</summary>
    private List<Ask> Current(Guid person)
    {
        if (!_asks.TryGetValue(person, out List<Ask>? asks))
        {
            _asks[person] = asks = [];
        }

        DateTimeOffset now = clock.GetUtcNow();
        asks.RemoveAll(m => now - m.CreatedAt >= KeptFor);
        for (var i = 0; i < asks.Count; i++)
        {
            if (asks[i].Status == AskStatus.Working && now - asks[i].ChangedAt >= NoAnswerAfter)
            {
                asks[i] = asks[i] with { Status = AskStatus.NoAnswer, Message = null, ChangedAt = asks[i].ChangedAt + NoAnswerAfter };
            }
        }

        return asks;
    }
}

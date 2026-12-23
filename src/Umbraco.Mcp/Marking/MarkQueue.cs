namespace Umbraco.Mcp.Marking;

/// <summary>
/// The marks of each person, in memory. Every call names the person, and one person's marks are never read or changed
/// through another's. The methods that return a bool give false for an unknown mark, or one in another state.
/// </summary>
public interface IMarkQueue
{
    /// <summary>Throws <see cref="InvalidOperationException"/> when the person's list is full, or when
    /// <paramref name="replyTo"/> isn't an unanswered question of theirs.</summary>
    Mark Add(Guid person, IReadOnlyList<MarkPlace> places, string wish, IReadOnlyList<MarkPicture> pictures, Guid? replyTo);

    /// <summary>Oldest first.</summary>
    IReadOnlyList<Mark> GetAll(Guid person);

    /// <summary>Gives the next waiting mark to the person's AI tool, once, and notes that the tool is listening.</summary>
    Mark? TakeNext(Guid person, Guid? sessionId);

    /// <summary>Working (a progress message), Done, Question or Failed, for a mark that is being worked on.</summary>
    bool Answer(Guid person, Guid id, MarkStatus status, string message);

    bool ShowOptions(Guid person, Guid id, IReadOnlyList<MarkOption> options);

    /// <summary>Sends the mark back with the kept option, ahead of the other waiting marks.</summary>
    bool Keep(Guid person, Guid id, MarkKept kept);

    bool NoneOfThese(Guid person, Guid id, string comment);

    bool SendAgain(Guid person, Guid id);

    /// <summary>Only while nobody is working on it.</summary>
    bool Remove(Guid person, Guid id);

    void Clear(Guid person);

    bool IsListening(Guid person);
}

/// <summary>
/// A single process holds the marks, so a restart drops them. Nothing runs in the background: time that has passed is
/// worked out when somebody reads.
/// </summary>
public sealed class MarkQueue(TimeProvider clock) : IMarkQueue
{
    private const int MaxMarks = 50;
    private const long MaxPictureBytes = 30 * 1024 * 1024;

    private static readonly TimeSpan NoAnswerAfter = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan KeptFor = TimeSpan.FromHours(24);
    private static readonly TimeSpan ListeningFor = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, List<Mark>> _marks = new();
    private readonly Dictionary<Guid, DateTimeOffset> _lastCall = new();

    public Mark Add(
        Guid person, IReadOnlyList<MarkPlace> places, string wish, IReadOnlyList<MarkPicture> pictures, Guid? replyTo)
    {
        lock (_lock)
        {
            List<Mark> marks = Current(person);
            if (replyTo is { } question
                && !marks.Exists(m => m.Id == question && m.Status == MarkStatus.Question && !IsClosed(m, marks)))
            {
                throw new InvalidOperationException("The question is not open any more.");
            }

            // Worked out on a copy, so a refused mark drops nothing.
            var kept = marks.ToList();
            long size = Size(pictures);
            while (kept.Count >= MaxMarks || kept.Sum(m => Size(m.Pictures)) + size > MaxPictureBytes)
            {
                bool tooMany = kept.Count >= MaxMarks;
                int closed = kept.FindIndex(m =>
                    m.Id != replyTo && IsClosed(m, kept) && (tooMany || m.Pictures.Count > 0));
                if (closed < 0)
                {
                    throw new InvalidOperationException(tooMany
                        ? "There are too many open marks. Wait for some to finish, or remove some."
                        : "The pictures of your open marks take up too much space. Wait for some to finish, or remove some.");
                }

                kept.RemoveAt(closed);
            }

            DateTimeOffset now = clock.GetUtcNow();
            var mark = new Mark(
                Guid.NewGuid(), places, wish, pictures, replyTo, MarkStatus.Waiting, null, [], null, null, now, now);
            kept.Add(mark);
            _marks[person] = kept;
            return mark;
        }
    }

    public IReadOnlyList<Mark> GetAll(Guid person)
    {
        lock (_lock)
        {
            return Current(person).ToList();
        }
    }

    public Mark? TakeNext(Guid person, Guid? sessionId)
    {
        lock (_lock)
        {
            _lastCall[person] = clock.GetUtcNow();
            List<Mark> marks = Current(person);
            Mark? next = marks.Find(m => m.Status == MarkStatus.Waiting && m.Kept is not null)
                ?? marks.Find(m => m.Status == MarkStatus.Waiting);
            return next is null
                ? null
                : Replace(marks, next with { Status = MarkStatus.Working, Message = null, SessionId = sessionId });
        }
    }

    public bool Answer(Guid person, Guid id, MarkStatus status, string message) =>
        status is MarkStatus.Working or MarkStatus.Done or MarkStatus.Question or MarkStatus.Failed
            ? Change(person, id, m => m.Status == MarkStatus.Working, m => m with { Status = status, Message = message })
            : throw new ArgumentOutOfRangeException(nameof(status), status, "Not an answer.");

    public bool ShowOptions(Guid person, Guid id, IReadOnlyList<MarkOption> options) => Change(
        person,
        id,
        m => m.Status == MarkStatus.Working,
        m => m with { Status = MarkStatus.Options, Message = null, Options = options, Kept = null });

    public bool Keep(Guid person, Guid id, MarkKept kept) => Change(
        person,
        id,
        m => m.Status == MarkStatus.Options,
        m => m with { Status = MarkStatus.Waiting, Options = [], Kept = kept });

    public bool NoneOfThese(Guid person, Guid id, string comment) => Change(
        person,
        id,
        m => m.Status == MarkStatus.Options,
        m => m with
        {
            Status = MarkStatus.Waiting,
            Options = [],
            Kept = null,
            Wish = m.Wish + "\n\nNone of the versions fitted. " + comment,
        });

    public bool SendAgain(Guid person, Guid id) => Change(
        person,
        id,
        m => m.Status is MarkStatus.Failed or MarkStatus.NoAnswer,
        m => m with { Status = MarkStatus.Waiting, Message = null });

    public bool Remove(Guid person, Guid id)
    {
        lock (_lock)
        {
            return Current(person).RemoveAll(m =>
                m.Id == id && m.Status is MarkStatus.Waiting or MarkStatus.Options) > 0;
        }
    }

    public void Clear(Guid person)
    {
        lock (_lock)
        {
            _marks.Remove(person);
            _lastCall.Remove(person);
        }
    }

    public bool IsListening(Guid person)
    {
        lock (_lock)
        {
            return (_lastCall.TryGetValue(person, out DateTimeOffset last) && clock.GetUtcNow() - last <= ListeningFor)
                || Current(person).Exists(m => m.Status == MarkStatus.Working);
        }
    }

    // A question is closed once it has been answered.
    private static bool IsClosed(Mark mark, List<Mark> all) =>
        mark.Status is MarkStatus.Done or MarkStatus.Failed or MarkStatus.NoAnswer
        || (mark.Status == MarkStatus.Question && all.Exists(m => m.ReplyTo == mark.Id));

    private static long Size(IReadOnlyList<MarkPicture> pictures) => pictures.Sum(p => (long)p.Data.Length);

    private bool Change(Guid person, Guid id, Func<Mark, bool> from, Func<Mark, Mark> change)
    {
        lock (_lock)
        {
            List<Mark> marks = Current(person);
            if (marks.Find(m => m.Id == id) is not { } mark || !from(mark))
            {
                return false;
            }

            Replace(marks, change(mark));
            return true;
        }
    }

    private Mark Replace(List<Mark> marks, Mark mark)
    {
        Mark changed = mark with { ChangedAt = clock.GetUtcNow() };
        marks[marks.FindIndex(m => m.Id == mark.Id)] = changed;
        return changed;
    }

    /// <summary>The person's marks as they are now: the old ones gone, and those without an answer marked so.</summary>
    private List<Mark> Current(Guid person)
    {
        if (!_marks.TryGetValue(person, out List<Mark>? marks))
        {
            _marks[person] = marks = [];
        }

        DateTimeOffset now = clock.GetUtcNow();
        marks.RemoveAll(m => now - m.CreatedAt >= KeptFor);
        for (var i = 0; i < marks.Count; i++)
        {
            if (marks[i].Status == MarkStatus.Working && now - marks[i].ChangedAt >= NoAnswerAfter)
            {
                marks[i] = marks[i] with { Status = MarkStatus.NoAnswer, Message = null, ChangedAt = marks[i].ChangedAt + NoAnswerAfter };
            }
        }

        return marks;
    }
}

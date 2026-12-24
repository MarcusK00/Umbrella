using NUnit.Framework;
using Umbraco.Mcp.PointAndAsk;

namespace Umbraco.Mcp.Tests;

[TestFixture]
public class AskQueueTests
{
    private static readonly Guid Anna = Guid.Parse("6f1c3b0e-8a2d-4e57-9b14-2c7d5a9e0f31");
    private static readonly Guid Bo = Guid.Parse("a3e9d1f7-0b64-4c28-8e5a-71f2c6b4d093");
    private static readonly AskOption Bold = new("Bold", null, "&{font-size:var(--um-size)}", null, []);
    private static readonly AskKept Kept = new("Bold", Bold.Css, null, new Dictionary<string, string> { ["size"] = "56px" });

    private FakeClock _clock = null!;
    private AskQueue _queue = null!;

    [SetUp]
    public void SetUp()
    {
        _clock = new FakeClock { Now = new DateTimeOffset(2026, 12, 23, 20, 0, 0, TimeSpan.Zero) };
        _queue = new AskQueue(_clock);
    }

    [Test]
    public void Takes_the_oldest_waiting_request_once()
    {
        Ask first = Add(Anna, "first");
        Ask second = Add(Anna, "second");

        Assert.That(Take(Anna), Is.EqualTo(first.Id));
        Assert.That(Take(Anna), Is.EqualTo(second.Id));
        Assert.That(Take(Anna), Is.Null);
    }

    [Test]
    public async Task Two_calls_at_once_never_get_the_same_request()
    {
        for (var i = 0; i < 50; i++)
        {
            Add(Anna, $"text {i}");
        }

        Guid?[][] taken = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            var mine = new List<Guid?>();
            while (Take(Anna) is { } id)
            {
                mine.Add(id);
            }

            return mine.ToArray();
        })));

        Assert.That(taken.SelectMany(x => x).Distinct().Count(), Is.EqualTo(50));
        Assert.That(taken.Sum(x => x.Length), Is.EqualTo(50));
    }

    [Test]
    public void Never_gives_a_request_to_another_person()
    {
        Add(Anna, "Anna's");

        Assert.That(Take(Bo), Is.Null);
        Assert.That(_queue.GetAll(Bo), Is.Empty);
    }

    [Test]
    public void Another_person_cannot_answer_keep_or_remove_it()
    {
        Guid id = Add(Anna, "Anna's").Id;
        Assert.That(_queue.Remove(Bo, id), Is.False);
        Take(Anna);
        Assert.That(_queue.Answer(Bo, id, AskStatus.Done, "x"), Is.False);
        Assert.That(_queue.ShowOptions(Bo, id, [Bold]), Is.False);
        _queue.ShowOptions(Anna, id, [Bold]);
        Assert.That(_queue.Keep(Bo, id, Kept), Is.False);
        Assert.That(_queue.NoneOfThese(Bo, id, "x"), Is.False);

        Assert.That(One(Anna).Status, Is.EqualTo(AskStatus.Options));
    }

    [Test]
    public void Remembers_the_session_that_took_it()
    {
        Guid session = Guid.NewGuid();
        Add(Anna, "text");

        Assert.That(_queue.TakeNext(Anna, session)?.SessionId, Is.EqualTo(session));
        Assert.That(One(Anna).SessionId, Is.EqualTo(session));
    }

    [Test]
    public void Working_becomes_no_answer_after_ten_minutes()
    {
        Add(Anna, "text");
        Take(Anna);

        _clock.Now += TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1);
        Assert.That(One(Anna).Status, Is.EqualTo(AskStatus.Working));
        _clock.Now += TimeSpan.FromSeconds(1);
        Assert.That(One(Anna).Status, Is.EqualTo(AskStatus.NoAnswer));
    }

    [Test]
    public void A_progress_message_starts_the_ten_minutes_again()
    {
        Guid id = Add(Anna, "text").Id;
        Take(Anna);
        _clock.Now += TimeSpan.FromMinutes(9);

        Assert.That(_queue.Answer(Anna, id, AskStatus.Working, "Adding the form"), Is.True);
        _clock.Now += TimeSpan.FromMinutes(9);

        Assert.That(One(Anna).Status, Is.EqualTo(AskStatus.Working));
        Assert.That(One(Anna).Message, Is.EqualTo("Adding the form"));
    }

    [Test]
    public void A_late_answer_after_no_answer_is_refused()
    {
        Guid id = Add(Anna, "text").Id;
        Take(Anna);
        _clock.Now += TimeSpan.FromMinutes(11);

        Assert.That(_queue.Answer(Anna, id, AskStatus.Done, "Late"), Is.False);
        Assert.That(One(Anna).Status, Is.EqualTo(AskStatus.NoAnswer));
    }

    [TestCase(AskStatus.Waiting)]
    [TestCase(AskStatus.Options)]
    [TestCase(AskStatus.NoAnswer)]
    public void An_answer_cannot_set_a_status_that_is_not_an_answer(AskStatus status)
    {
        Guid id = Add(Anna, "text").Id;
        Take(Anna);

        Assert.That(() => _queue.Answer(Anna, id, status, "x"), Throws.InstanceOf<ArgumentException>());
    }

    [Test]
    public void Is_listening_for_five_seconds_after_a_call()
    {
        Assert.That(_queue.IsListening(Anna), Is.False);
        Take(Anna);

        _clock.Now += TimeSpan.FromSeconds(5);
        Assert.That(_queue.IsListening(Anna), Is.True);
        Assert.That(_queue.IsListening(Bo), Is.False);
        _clock.Now += TimeSpan.FromSeconds(1);
        Assert.That(_queue.IsListening(Anna), Is.False);
    }

    [Test]
    public void Is_listening_while_it_works()
    {
        Guid id = Add(Anna, "text").Id;
        Take(Anna);
        _clock.Now += TimeSpan.FromMinutes(5);

        Assert.That(_queue.IsListening(Anna), Is.True);
        _queue.Answer(Anna, id, AskStatus.Done, "Done");
        Assert.That(_queue.IsListening(Anna), Is.False);
    }

    [Test]
    public void A_kept_option_is_taken_before_other_waiting_requests_and_has_its_values()
    {
        Guid id = Add(Anna, "bolder").Id;
        Take(Anna);
        _queue.ShowOptions(Anna, id, [Bold]);
        Add(Anna, "another");

        Assert.That(_queue.Keep(Anna, id, Kept), Is.True);
        Ask? next = _queue.TakeNext(Anna, null);

        Assert.That(next?.Id, Is.EqualTo(id));
        Assert.That(next?.Kept?.Values["size"], Is.EqualTo("56px"));
    }

    [Test]
    public void None_of_these_sends_the_comment_back_with_the_text()
    {
        Guid id = Add(Anna, "bolder").Id;
        Take(Anna);
        _queue.ShowOptions(Anna, id, [Bold]);

        Assert.That(_queue.NoneOfThese(Anna, id, "less shouty"), Is.True);
        Ask? next = _queue.TakeNext(Anna, null);

        Assert.That(next?.Text, Does.StartWith("bolder").And.Contain("less shouty"));
        Assert.That(next?.Options, Is.Empty);
        Assert.That(next?.Kept, Is.Null);
    }

    [Test]
    public void Options_wait_without_becoming_no_answer()
    {
        Guid id = Add(Anna, "bolder").Id;
        Take(Anna);
        _queue.ShowOptions(Anna, id, [Bold]);
        _clock.Now += TimeSpan.FromHours(3);

        Assert.That(One(Anna).Status, Is.EqualTo(AskStatus.Options));
    }

    [Test]
    public void A_failed_request_can_be_sent_again_and_an_open_one_cannot()
    {
        Guid id = Add(Anna, "text").Id;
        Assert.That(_queue.SendAgain(Anna, id), Is.False);
        Take(Anna);
        _queue.Answer(Anna, id, AskStatus.Failed, "No stylesheet");

        Assert.That(_queue.SendAgain(Anna, id), Is.True);
        Assert.That(One(Anna).Message, Is.Null);
        Assert.That(Take(Anna), Is.EqualTo(id));
    }

    [Test]
    public void Only_a_request_nobody_works_on_can_be_removed()
    {
        Guid id = Add(Anna, "text").Id;
        Take(Anna);
        Assert.That(_queue.Remove(Anna, id), Is.False);
        _queue.ShowOptions(Anna, id, [Bold]);

        Assert.That(_queue.Remove(Anna, id), Is.True);
        Assert.That(_queue.GetAll(Anna), Is.Empty);
    }

    [Test]
    public void The_fifty_first_request_drops_the_oldest_closed_one()
    {
        Guid open = Add(Anna, "still open").Id;
        Take(Anna);
        _queue.ShowOptions(Anna, open, [Bold]);
        Guid closed = Add(Anna, "closed").Id;
        Take(Anna);
        _queue.Answer(Anna, closed, AskStatus.Done, "Done");
        for (var i = 0; i < 48; i++)
        {
            Add(Anna, $"text {i}");
        }

        Add(Anna, "one more");

        IEnumerable<Guid> ids = _queue.GetAll(Anna).Select(m => m.Id).ToList();
        Assert.That(ids.Count(), Is.EqualTo(50));
        Assert.That(ids, Does.Contain(open).And.Not.Contain(closed));
    }

    [Test]
    public void A_full_list_of_open_requests_refuses_a_new_one()
    {
        for (var i = 0; i < 50; i++)
        {
            Add(Anna, $"text {i}");
        }

        Assert.That(() => Add(Anna, "one more"), Throws.InvalidOperationException);
        Assert.That(() => Add(Bo, "Bo's first"), Throws.Nothing);
    }

    [Test]
    public void More_than_30_MB_of_pictures_is_refused()
    {
        for (var i = 0; i < 10; i++)
        {
            Add(Anna, $"text {i}", 3 * 1024 * 1024);
        }

        Assert.That(() => Add(Anna, "one more", 1), Throws.InvalidOperationException);
        Assert.That(() => Add(Anna, "without a picture"), Throws.Nothing);
    }

    [Test]
    public void Closed_requests_make_room_for_new_pictures()
    {
        for (var i = 0; i < 10; i++)
        {
            Guid id = Add(Anna, $"text {i}", 3 * 1024 * 1024).Id;
            Take(Anna);
            _queue.Answer(Anna, id, AskStatus.Done, "Done");
        }

        Assert.That(() => Add(Anna, "one more", 3 * 1024 * 1024), Throws.Nothing);
        Assert.That(_queue.GetAll(Anna), Has.Count.EqualTo(10));
    }

    [Test]
    public void A_reply_needs_ones_own_open_question()
    {
        Guid id = Add(Anna, "nicer").Id;
        Take(Anna);
        Assert.That(() => _queue.Add(Anna, [], "Bolder", [], id), Throws.InvalidOperationException);
        _queue.Answer(Anna, id, AskStatus.Question, "Better how?");

        Assert.That(() => _queue.Add(Bo, [], "Bolder", [], id), Throws.InvalidOperationException);
        Assert.That(_queue.Add(Anna, [], "Bolder", [], id).ReplyTo, Is.EqualTo(id));
        Assert.That(() => _queue.Add(Anna, [], "Calmer", [], id), Throws.InvalidOperationException);
    }

    [Test]
    public void Requests_are_gone_after_24_hours()
    {
        Add(Anna, "text");
        _clock.Now += TimeSpan.FromHours(24);

        Assert.That(_queue.GetAll(Anna), Is.Empty);
        Assert.That(Take(Anna), Is.Null);
    }

    [Test]
    public void Clearing_drops_the_requests_and_what_is_being_worked_on()
    {
        Guid id = Add(Anna, "text").Id;
        Take(Anna);

        _queue.Clear(Anna);

        Assert.That(_queue.GetAll(Anna), Is.Empty);
        Assert.That(_queue.IsListening(Anna), Is.False);
        Assert.That(_queue.Answer(Anna, id, AskStatus.Done, "Late"), Is.False);
    }

    private Ask Add(Guid person, string text, int pictureBytes = 0) => _queue.Add(
        person,
        [],
        text,
        pictureBytes == 0 ? [] : [new AskPicture(Guid.NewGuid(), "sketch.png", "image/png", new byte[pictureBytes])],
        null);

    private Guid? Take(Guid person) => _queue.TakeNext(person, null)?.Id;

    private Ask One(Guid person) => _queue.GetAll(person).Single();
}

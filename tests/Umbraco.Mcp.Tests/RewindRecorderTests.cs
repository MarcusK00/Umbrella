using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Strings;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public class RewindRecorderTests
{
    private const RewindItemType Document = RewindItemType.Document;
    private const string AiName = "MCP API User";

    // The user id is the writer of the items the AI saves; Current() gives everybody else another one.
    private static readonly RewindCaller Ai = new(Guid.NewGuid(), 1, Guid.NewGuid(), "claude-code");
    private static readonly Guid Page = Guid.NewGuid();

    private FakeRewindRepository _repository = null!;
    private FakeRewindContentAccess _content = null!;
    private FakeRewindScope _scope = null!;
    private FakeRewindCallerProvider _callers = null!;
    private FakeClock _clock = null!;
    private RewindOptions _options = null!;
    private RewindRecorder _recorder = null!;

    // A new process: what is stored stays, what was in memory is gone.
    private void Restart() => _recorder = new RewindRecorder(
        _repository,
        _content,
        _scope,
        _callers,
        Options.Create(_options),
        _clock,
        NullLogger<RewindRecorder>.Instance);

    [SetUp]
    public void SetUp()
    {
        _repository = new FakeRewindRepository();
        _content = new FakeRewindContentAccess();
        _scope = new FakeRewindScope();
        _callers = new FakeRewindCallerProvider { Caller = Ai };
        _clock = new FakeClock();
        _options = new RewindOptions();
        Restart();
    }

    private static RewindCurrent Current(string title, string writer = AiName, bool published = false) =>
        new(
            new RewindState(
                "Page",
                new Dictionary<string, string>(),
                published,
                published ? "Page" : null,
                new Dictionary<string, string>(),
                false,
                null,
                null,
                false,
                [new RewindValue("title", null, null, "string", title, published ? title : null)]),
            "Page",
            writer == AiName ? 1 : -1,
            writer,
            1);

    private void Set(string title, string writer = AiName, Guid? key = null, RewindItemType type = Document, bool published = false) =>
        _content.Items[(type, key ?? Page)] = Current(title, writer, published);

    // One save: the "-ing" notification, the write and the commit.
    private void Edit(string title, Guid? key = null, RewindItemType type = Document)
    {
        _recorder.Touching(type, [key ?? Page], []);
        Set(title, key: key, type: type);
        _scope.Commit();
    }

    private void Create(string title, Guid key, RewindItemType type = Document)
    {
        _recorder.Touching(type, [], [key]);
        Set(title, key: key, type: type);
        _scope.Commit();
    }

    private void Later(double minutes) => _clock.Now = _clock.Now.AddMinutes(minutes);

    private RewindChange Change => _repository.Changes.Values.Single();

    private static string? Title(string? snapshot) =>
        snapshot is null ? null : RewindState.FromJson(snapshot)!.Values.Single().Draft;

    [Test]
    public void Keeps_the_state_from_before_the_first_write()
    {
        Set("original");

        Edit("first");
        Edit("second");

        Assert.That(_repository.Sessions, Has.Count.EqualTo(1));
        Assert.That(Title(Change.Snapshot), Is.EqualTo("original"));
        Assert.That(Change.Fingerprint, Is.EqualTo(Current("second").State.Fingerprint()));
        Assert.That(Change.What, Is.EqualTo(RewindWhat.Edited));
        Assert.That(Change.Name, Is.EqualTo("Page"));
        Assert.That(Change.EditedInBetweenBy, Is.Null);
        Assert.That(_repository.Sessions.Values.Single().ClientName, Is.EqualTo("claude-code"));
    }

    [Test]
    public void Two_writes_in_one_save_compare_with_the_state_before_both()
    {
        Set("original");

        _recorder.Touching(Document, [Page], []);
        Set("first");
        _recorder.Touching(Document, [Page], []);
        Set("second", published: true);
        _scope.Commit();

        Assert.That(Title(Change.Snapshot), Is.EqualTo("original"));
        Assert.That(Change.What, Is.EqualTo(RewindWhat.Edited | RewindWhat.Published));
    }

    [Test]
    public void Records_nothing_for_a_person()
    {
        _callers.Person = true;
        Set("original");

        Edit("first");

        Assert.That(_repository.Sessions, Is.Empty);
        Assert.That(_content.Reads, Is.Zero);
        Assert.That(_repository.ReadyAsked, Is.Zero);
    }

    [Test]
    public void Records_nothing_when_switched_off()
    {
        _options.Enabled = false;
        Set("original");

        Edit("first");

        Assert.That(_repository.Sessions, Is.Empty);
        Assert.That(_content.Reads, Is.Zero);
    }

    [Test]
    public void Records_nothing_before_the_tables_exist()
    {
        _repository.IsReady = false;
        Set("original");

        Edit("first");

        Assert.That(_repository.Sessions, Is.Empty);
        Assert.That(_content.Reads, Is.Zero);
    }

    [Test]
    public void Records_nothing_when_the_save_is_rolled_back()
    {
        Set("original");

        _recorder.Touching(Document, [Page], []);
        _scope.RollBack();

        Assert.That(_repository.Sessions, Is.Empty);
        Assert.That(_repository.Changes, Is.Empty);
    }

    [Test]
    public void Records_nothing_when_nothing_changed()
    {
        Set("original");

        Edit("original");

        Assert.That(_repository.Sessions, Is.Empty);
        Assert.That(_repository.Changes, Is.Empty);
    }

    [Test]
    public void An_item_that_is_gone_after_the_save_gets_no_entry()
    {
        _recorder.Touching(Document, [], [Page]);
        _scope.Commit();

        Assert.That(_repository.Sessions, Is.Empty);
    }

    [Test]
    public void Marks_an_item_a_person_edited_in_between()
    {
        Set("original");
        Edit("ai");

        Set("anna", "Anna");
        Edit("ai again");
        Set("bo", "Bo");
        Edit("ai once more");

        Assert.That(Change.EditedInBetweenBy, Is.EqualTo("Anna"));
        Assert.That(Title(Change.Snapshot), Is.EqualTo("original"));
    }

    [Test]
    public void A_save_that_changes_nothing_does_not_mark_the_item()
    {
        Set("original");
        Edit("ai");

        Set("anna", "Anna");
        Edit("anna");

        Assert.That(Change.EditedInBetweenBy, Is.Null);
    }

    [Test]
    public void Created_item_has_no_snapshot()
    {
        Create("new", Page);
        Edit("edited");

        Assert.That(Change.Snapshot, Is.Null);
        Assert.That(Change.TooLarge, Is.False);
        Assert.That(Change.What, Is.EqualTo(RewindWhat.Created | RewindWhat.Edited));
    }

    [Test]
    public void An_item_without_a_stored_state_counts_as_created()
    {
        _recorder.Touching(Document, [Page], []);
        Set("new", published: true);
        _scope.Commit();

        Assert.That(Change.Snapshot, Is.Null);
        Assert.That(Change.What, Is.EqualTo(RewindWhat.Created | RewindWhat.Published));
    }

    [Test]
    public void A_state_that_cannot_be_read_is_never_taken_for_a_new_item()
    {
        Set("original");
        _content.Throws = new InvalidOperationException("No database.");
        _recorder.Touching(Document, [Page], []);
        _content.Throws = null;
        _recorder.Touching(Document, [Page], []);
        Set("first");
        _scope.Commit();

        Assert.That(_repository.Changes, Is.Empty);
        Assert.That(_repository.Sessions.Values.Single().Incomplete, Is.True);
    }

    [Test]
    public void A_state_that_cannot_be_read_after_the_save_marks_the_session_incomplete()
    {
        Set("original");
        _recorder.Touching(Document, [Page], []);
        _content.Throws = new InvalidOperationException("No database.");

        Assert.DoesNotThrow(() => _scope.Commit());

        Assert.That(_repository.Changes, Is.Empty);
        Assert.That(_repository.Sessions.Values.Single().Incomplete, Is.True);
    }

    [TestCase(29, 1)]
    [TestCase(31, 2)]
    public void Pause_of_30_minutes_starts_a_new_session(int minutes, int sessions)
    {
        Set("original");
        Edit("first");

        Later(minutes);
        Edit("second");

        Assert.That(_repository.Sessions, Has.Count.EqualTo(sessions));
    }

    [Test]
    public void A_session_lasts_at_most_24_hours()
    {
        Set("original");

        for (var minutes = 0; minutes <= 25 * 60; minutes += 20)
        {
            Edit($"v{minutes}");
            Later(20);
        }

        Assert.That(_repository.Sessions, Has.Count.EqualTo(2));
    }

    [Test]
    public void A_closed_session_is_not_continued()
    {
        Set("original");
        Edit("first");
        RewindSession session = _repository.Sessions.Values.Single();
        _repository.Sessions[session.Id] = session with { Closed = true };

        Later(1);
        Edit("second");

        Assert.That(_repository.Sessions, Has.Count.EqualTo(2));
        Assert.That(_repository.Changes, Has.Count.EqualTo(2));
    }

    [Test]
    public void Two_client_sessions_of_one_user_are_kept_apart()
    {
        var other = Ai with { ClientSessionId = Guid.NewGuid() };
        Set("original");
        Edit("first");

        _callers.Caller = other;
        Later(1);
        Edit("second");
        _callers.Caller = Ai;
        Later(1);
        Edit("third");

        Assert.That(_repository.Sessions.Values.Select(s => s.ClientSessionId),
            Is.EquivalentTo(new[] { Ai.ClientSessionId, other.ClientSessionId }));
        Assert.That(_repository.Changes, Has.Count.EqualTo(2));
    }

    [Test]
    public void The_clients_name_is_filled_in_when_it_arrives_later()
    {
        _callers.Caller = Ai with { ClientName = null };
        Set("original");
        Edit("first");

        _callers.Caller = Ai;
        Edit("second");

        Assert.That(_repository.Sessions.Values.Single().ClientName, Is.EqualTo("claude-code"));
    }

    private void BackgroundPublish(bool includeDescendants, int writerId = 1)
    {
        _callers.Caller = null;
        _recorder.Touching(Document, [Page], [], background: true);
        Set("original", published: true);
        _scope.Commit();
        _recorder.BackgroundPublished([(Page, writerId)], includeDescendants);
    }

    [Test]
    public void Background_publish_goes_to_the_writers_latest_session()
    {
        Set("start");
        Edit("original");
        _callers.Writers[1] = Ai with { ClientSessionId = null, ClientName = null };

        Later(1);
        BackgroundPublish(includeDescendants: true);

        Assert.That(_repository.Sessions, Has.Count.EqualTo(1));
        Assert.That(Change.What, Is.EqualTo(RewindWhat.Edited | RewindWhat.Published));
        Assert.That(Change.Fingerprint, Is.EqualTo(Current("original", published: true).State.Fingerprint()));
        Assert.That(Title(Change.Snapshot), Is.EqualTo("start"));
    }

    [Test]
    public void Background_publish_without_a_session_starts_one()
    {
        _callers.Writers[1] = Ai with { ClientSessionId = null, ClientName = null };
        Set("original");

        BackgroundPublish(includeDescendants: true);

        Assert.That(_repository.Sessions.Values.Single().ClientSessionId, Is.Null);
        Assert.That(Change.What, Is.EqualTo(RewindWhat.Published));
        Assert.That(Title(Change.Snapshot), Is.EqualTo("original"));
    }

    [Test]
    public void Background_publish_by_a_person_is_not_recorded()
    {
        Set("original");

        BackgroundPublish(includeDescendants: true, writerId: -1);

        Assert.That(_repository.Sessions, Is.Empty);
    }

    [Test]
    public void Scheduled_publish_is_not_recorded()
    {
        _callers.Writers[1] = Ai with { ClientSessionId = null };
        Set("original");

        BackgroundPublish(includeDescendants: false);
        // The state was taken out, so a later notification finds nothing either.
        _recorder.BackgroundPublished([(Page, 1)], includeDescendants: true);

        Assert.That(_repository.Sessions, Is.Empty);
    }

    [Test]
    public void Background_states_older_than_10_minutes_are_dropped()
    {
        var other = Guid.NewGuid();
        _callers.Caller = null;
        _callers.Writers[1] = Ai with { ClientSessionId = null };
        Set("original");
        Set("original", key: other);
        _recorder.Touching(Document, [Page], [], background: true);
        _scope.Commit();

        Later(11);
        _recorder.Touching(Document, [other], [], background: true);
        _scope.Commit();
        Set("original", published: true);
        Set("original", key: other, published: true);
        _recorder.BackgroundPublished([(Page, 1), (other, 1)], includeDescendants: true);

        Assert.That(Change.ItemKey, Is.EqualTo(other));
    }

    [Test]
    public void Snapshot_over_2_MB_is_not_stored()
    {
        // Two bytes each, so it is the size in bytes that counts, not the number of characters.
        Set(new string('æ', 1024 * 1024));

        Edit("short");

        Assert.That(Change.TooLarge, Is.True);
        Assert.That(Change.Snapshot, Is.Null);
        Assert.That(Change.Fingerprint, Is.Not.Null);
    }

    [Test]
    public void A_failing_store_never_throws_and_marks_the_session_incomplete()
    {
        var other = Guid.NewGuid();
        Set("original");
        Set("original", key: other);
        _repository.FailChange = change => change.ItemKey == Page;

        _recorder.Touching(Document, [Page, other], []);
        Set("first");
        Set("first", key: other);

        Assert.DoesNotThrow(() => _scope.Commit());

        Assert.That(Change.ItemKey, Is.EqualTo(other));
        Assert.That(_repository.Sessions.Values.Single().Incomplete, Is.True);
    }

    [Test]
    public void A_store_that_fails_completely_never_throws()
    {
        _repository.ThrowOnSave = true;
        Set("original");

        Assert.DoesNotThrow(() => Edit("first"));
        Assert.DoesNotThrow(() => _recorder.Listed(RewindItemType.DataType, Guid.NewGuid(), "Text", RewindWhat.Edited));
        Assert.DoesNotThrow(() => _recorder.Deleted(Document, [(Page, "Page")]));
    }

    [Test]
    public void Parallel_changes_to_one_item_make_one_entry()
    {
        Set("original");
        // Each write finds what the one before it left.
        var commits = Enumerable.Range(0, 20)
            .Select(i => Write($"v{i}"))
            .ToArray();

        Parallel.ForEach(commits, new ParallelOptions { MaxDegreeOfParallelism = 20 }, commit => commit());

        Assert.That(_repository.Sessions, Has.Count.EqualTo(1));
        Assert.That(_repository.Sessions.Values.Single().Incomplete, Is.False);
        Assert.That(Title(Change.Snapshot), Is.EqualTo("original"));
        Assert.That(Change.EditedInBetweenBy, Is.Null);
        Assert.That(Change.Fingerprint, Is.EqualTo(Current("v19").State.Fingerprint()));
    }

    // A save that has committed but is not recorded yet: the result is its callback.
    private Action Write(string title, Guid? key = null)
    {
        _recorder.Touching(Document, [key ?? Page], []);
        Set(title, key: key);
        return _scope.Detach();
    }

    private static void Run(bool reversed, params Action[] commits)
    {
        foreach (Action commit in reversed ? commits.Reverse() : commits)
        {
            commit();
        }
    }

    [Test]
    public void A_person_saving_right_after_the_AI_is_named([Values] bool existingEntry)
    {
        Set("original");
        if (existingEntry)
        {
            Edit("first");
        }

        Action commit = Write("ai");
        Set("anna", "Anna");
        commit();

        Assert.That(Change.EditedInBetweenBy, Is.EqualTo("Anna"));
        Assert.That(Title(Change.Snapshot), Is.EqualTo("original"));
    }

    [Test]
    public void A_person_saving_right_after_a_background_publish_is_named()
    {
        _callers.Writers[1] = Ai with { ClientSessionId = null };
        _callers.Caller = null;
        _recorder.Touching(Document, [Page], [], background: true);
        Set("original", published: true);
        _scope.Commit();
        Set("anna", "Anna", published: true);

        _recorder.BackgroundPublished([(Page, 1)], includeDescendants: true);

        Assert.That(Change.EditedInBetweenBy, Is.EqualTo("Anna"));
    }

    [Test]
    public void Parallel_changes_by_the_AI_are_not_flagged([Values] bool reversed)
    {
        Set("S0");
        Action first = Write("S1");
        Action second = Write("S2");

        Run(reversed, first, second);

        Assert.That(_repository.Sessions, Has.Count.EqualTo(1));
        Assert.That(Title(Change.Snapshot), Is.EqualTo("S0"));
        Assert.That(Change.EditedInBetweenBy, Is.Null);
        Assert.That(Change.Fingerprint, Is.EqualTo(Current("S2").State.Fingerprint()));
    }

    [Test]
    public void A_person_between_two_parallel_AI_writes_is_named([Values] bool reversed)
    {
        Set("S0");
        Action first = Write("S1");
        Set("S2", "Anna");
        Action second = Write("S3");

        Run(reversed, first, second);

        Assert.That(Change.EditedInBetweenBy, Is.EqualTo("Anna"));
        Assert.That(Title(Change.Snapshot), Is.EqualTo("S0"));
    }

    [Test]
    public void A_person_before_a_parallel_AI_save_that_changes_nothing_is_named([Values] bool reversed)
    {
        Set("S0");
        Action first = Write("S1");
        Set("S2", "Anna");
        Action second = Write("S2");

        Run(reversed, first, second);

        Assert.That(Change.EditedInBetweenBy, Is.EqualTo("Anna"));
        Assert.That(Title(Change.Snapshot), Is.EqualTo("S0"));
    }

    [Test]
    public void A_persons_edit_followed_by_an_identical_AI_save_is_still_flagged()
    {
        Set("original");
        Edit("ai");
        Set("anna", "Anna");
        Edit("anna");

        Edit("ai again");

        Assert.That(Change.EditedInBetweenBy, Is.EqualTo("Anna"));
    }

    [Test]
    public void Another_AI_sessions_write_between_two_parallel_ones_is_flagged()
    {
        Set("S0");
        Action first = Write("S1");
        _callers.Caller = Ai with { ClientSessionId = Guid.NewGuid() };
        Action other = Write("S2");
        _callers.Caller = Ai;
        Action second = Write("S3");

        Run(false, first, other, second);

        RewindChange mine = _repository.Changes.Values.Single(c => _repository.Sessions[c.SessionId].ClientSessionId == Ai.ClientSessionId);
        Assert.That(mine.EditedInBetweenBy, Is.EqualTo(AiName));
    }

    [Test]
    public void Parallel_changes_by_the_AI_to_an_item_it_has_changed_before_are_not_flagged(
        [Values] bool reversed,
        [Values(0, 11)] int minutes)
    {
        Set("S0");
        Edit("S1");
        Later(minutes);
        Action first = Write("S2");
        Action second = Write("S3");

        Run(reversed, first, second);

        Assert.That(Change.EditedInBetweenBy, Is.Null);
        Assert.That(Title(Change.Snapshot), Is.EqualTo("S0"));
        Assert.That(Change.Fingerprint, Is.EqualTo(Current("S3").State.Fingerprint()));
    }

    [Test]
    public void A_person_putting_the_state_back_before_the_AIs_save_is_recorded_is_named()
    {
        Set("S0");
        Edit("S1");
        Action commit = Write("S2");
        Set("S1", "Anna");

        commit();

        Assert.That(Change.EditedInBetweenBy, Is.EqualTo("Anna"));
        Assert.That(Title(Change.Snapshot), Is.EqualTo("S0"));
        Edit("S3");
        Assert.That(Change.EditedInBetweenBy, Is.EqualTo("Anna"));
    }

    [Test]
    public void The_state_from_before_a_write_is_kept_when_the_next_one_puts_it_back([Values] bool reversed)
    {
        Set("S0");
        Action first = Write("S1");
        Action second = Write("S0");

        Run(reversed, first, second);

        Assert.That(Title(Change.Snapshot), Is.EqualTo("S0"));
        Assert.That(Change.EditedInBetweenBy, Is.Null);
        Assert.That(Change.Fingerprint, Is.EqualTo(Current("S0").State.Fingerprint()));
    }

    [Test]
    public void A_person_between_two_client_sessions_of_the_AI_is_named([Values] bool reversed)
    {
        Set("S0");
        Action first = Write("S1");
        Set("S2", "Anna");
        _callers.Caller = Ai with { ClientSessionId = Guid.NewGuid() };
        Action second = Write("S3");
        _callers.Caller = Ai;

        Run(reversed, first, second);

        RewindChange mine = _repository.Changes.Values.Single(c => _repository.Sessions[c.SessionId].ClientSessionId == Ai.ClientSessionId);
        Assert.That(mine.EditedInBetweenBy, Is.EqualTo("Anna"));
        Assert.That(Title(mine.Snapshot), Is.EqualTo("S0"));
    }

    [Test]
    public void An_earlier_write_that_arrives_last_can_have_created_the_item()
    {
        _recorder.Touching(Document, [], [Page]);
        Set("new");
        Action create = _scope.Detach();
        Action edit = Write("edited");

        Run(true, create, edit);

        Assert.That(Change.Snapshot, Is.Null);
        Assert.That(Change.What, Is.EqualTo(RewindWhat.Created | RewindWhat.Edited));
        Assert.That(Change.EditedInBetweenBy, Is.Null);
    }

    [Test]
    public void An_earlier_write_that_arrives_last_can_be_too_large_to_keep()
    {
        Set(new string('a', 3 * 1024 * 1024));
        Action first = Write("S1");
        Action second = Write("S2");

        Run(true, first, second);

        Assert.That(Change.TooLarge, Is.True);
        Assert.That(Change.Snapshot, Is.Null);
    }

    [Test]
    public void An_earlier_write_that_was_undone_again_still_gives_the_snapshot()
    {
        Set("S0");
        Action first = Write("S1");
        Action second = Write("S0");

        Run(true, first, second);

        Assert.That(Title(Change.Snapshot), Is.EqualTo("S0"));
        Assert.That(Change.EditedInBetweenBy, Is.Null);
    }

    [Test]
    public void A_snapshot_from_before_a_restart_is_never_replaced()
    {
        Set("original");
        Edit("ai");
        Restart();

        Action first = Write("S1");
        Action second = Write("S2");
        Run(true, first, second);

        Assert.That(Title(Change.Snapshot), Is.EqualTo("original"));
    }

    [Test]
    public void A_persons_edit_from_before_a_restart_is_still_named()
    {
        Set("original");
        Edit("ai");
        Restart();

        Set("anna", "Anna");
        Edit("ai again");

        Assert.That(Change.EditedInBetweenBy, Is.EqualTo("Anna"));
    }

    [Test]
    public void A_delete_while_a_change_is_being_stored_leaves_no_snapshot([Values] bool existingEntry)
    {
        Set("original");
        if (existingEntry)
        {
            Edit("first");
        }

        _repository.BeforeSaveChange = () =>
        {
            _content.Items.Remove((Document, Page));
            _callers.Person = true;
            _recorder.Deleted(Document, [(Page, "Page")]);
            _callers.Person = false;
        };
        Edit("ai");

        Assert.That(Change.Snapshot, Is.Null);
        Assert.That(Change.What.HasFlag(RewindWhat.Deleted), Is.True);
    }

    [Test]
    public void An_item_created_again_after_a_delete_is_recorded_as_usual()
    {
        _callers.Person = true;
        _recorder.Deleted(Document, [(Page, "Page")]);
        _callers.Person = false;

        Create("new", Page);

        Assert.That(Change.What, Is.EqualTo(RewindWhat.Created));
    }

    [Test]
    public void Deleting_forgets_the_item_in_every_session([Values] bool byAPerson)
    {
        Set("original");
        Edit("first");
        Later(60);
        Edit("second");

        _callers.Person = byAPerson;
        _recorder.Deleted(Document, [(Page, "Page")]);

        Assert.That(_repository.Changes.Values.Select(c => c.Snapshot), Is.All.Null);
        Assert.That(_repository.Changes.Values.Select(c => c.What.HasFlag(RewindWhat.Deleted)), Is.All.True);
        Assert.That(_repository.Changes, Has.Count.EqualTo(2));
    }

    [Test]
    public void Deleting_forgets_the_item_while_recording_is_switched_off()
    {
        Set("original");
        Edit("first");

        _options.Enabled = false;
        _recorder.Deleted(Document, [(Page, "Page")]);

        Assert.That(Change.Snapshot, Is.Null);
    }

    [Test]
    public void A_delete_by_an_API_user_is_listed()
    {
        _recorder.Deleted(Document, [(Page, "Old page")]);

        Assert.That(Change.What, Is.EqualTo(RewindWhat.Deleted));
        Assert.That(Change.Name, Is.EqualTo("Old page"));
        Assert.That(Change.Snapshot, Is.Null);
    }

    [Test]
    public void A_delete_by_a_person_is_not_listed()
    {
        _callers.Person = true;

        _recorder.Deleted(Document, [(Page, "Old page")]);

        Assert.That(_repository.Sessions, Is.Empty);
    }

    [Test]
    public void Listed_items_have_no_snapshot_or_fingerprint()
    {
        var type = Guid.NewGuid();

        _recorder.Listed(RewindItemType.DocumentType, type, "Article", RewindWhat.Created);
        _recorder.Listed(RewindItemType.DocumentType, type, "Article page", RewindWhat.Edited);

        Assert.That(Change.What, Is.EqualTo(RewindWhat.Created | RewindWhat.Edited));
        Assert.That(Change.Name, Is.EqualTo("Article page"));
        Assert.That(Change.Snapshot, Is.Null);
        Assert.That(Change.Fingerprint, Is.Null);
    }

    [Test]
    public void Editing_media_created_in_the_session_keeps_the_fingerprint_current()
    {
        Create("upload", Page, RewindItemType.Media);
        Edit("renamed", type: RewindItemType.Media);
        Edit("renamed again", type: RewindItemType.Media);

        Assert.That(Change.EditedInBetweenBy, Is.Null);
        Assert.That(Change.Fingerprint, Is.EqualTo(Current("renamed again").State.Fingerprint()));
    }

    [Test]
    public void A_save_nobody_would_notice_keeps_the_fingerprint_current()
    {
        Set("original");
        Edit("ai");

        _recorder.Touching(Document, [Page], []);
        _content.Items[(Document, Page)] = Current("ai") with { State = Current("ai").State with { Edited = true } };
        _scope.Commit();
        Edit("ai again");

        Assert.That(Change.EditedInBetweenBy, Is.Null);
    }

    // An item as Umbraco loads it, which the "-ing" notification hands over.
    private static IContentBase Loaded(RewindItemType type, Guid key)
    {
        var strings = new DefaultShortStringHelper(new DefaultShortStringHelperConfig());
        ContentBase item = type == RewindItemType.Media
            ? new Media("Page", -1, new MediaType(strings, -1) { Alias = "image" })
            : new Content("Page", -1, new ContentType(strings, -1) { Alias = "page" });
        item.Key = key;
        item.Id = 1;
        item.SortOrder = 5;
        item.UpdateDate = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        item.ResetDirtyProperties(false);

        return item;
    }

    [TestCase(RewindItemType.Document)]
    [TestCase(RewindItemType.Media)]
    public void Sorting_doesnt_list_the_items_that_stay(RewindItemType type)
    {
        Guid stays = Guid.NewGuid(), moves = Guid.NewGuid();
        Set("Anna's", writer: "Anna", key: stays, type: type);
        Set("Anna's too", writer: "Anna", key: moves, type: type);
        IContentBase[] items = [Loaded(type, stays), Loaded(type, moves)];

        _recorder.Touching(
            type, [stays, moves], [], stored: items.ToDictionary(item => item.Key, RewindStored.Check));
        // As Umbraco sorts: only the item that moves is written, and only a content sort signs it.
        var moved = items[1];
        moved.SortOrder = 0;
        if (type == RewindItemType.Document)
        {
            moved.WriterId = Ai.UserId;
            Set("Anna's too", key: moves, type: type);
        }

        moved.UpdateDate = moved.UpdateDate.AddSeconds(1);
        ((ContentBase)moved).ResetDirtyProperties();
        _scope.Commit();

        Assert.That(_repository.Changes, Is.Empty);
        Assert.That(_repository.Sessions, Is.Empty);

        Set("Anna's last", writer: "Anna", key: stays, type: type);
        Edit("the AI's", key: stays, type: type);

        Assert.That(Title(Change.Snapshot), Is.EqualTo("Anna's last"));
        Assert.That(Change.EditedInBetweenBy, Is.Null);
    }

    [Test]
    public void A_rolled_back_save_leaves_nothing_behind()
    {
        Set("original");
        _recorder.Touching(Document, [Page], []);
        _scope.RollBack();

        Set("Anna's", writer: "Anna");
        Edit("the AI's");

        Assert.That(Title(Change.Snapshot), Is.EqualTo("Anna's"));
        Assert.That(Change.EditedInBetweenBy, Is.Null);
    }

    // The entry is worked out while the save that stored nothing is still waiting for its callback, as if it had seen the
    // item first. Once it turns out it never wrote, the other session's write is what came in between.
    [Test]
    public void A_save_that_stored_nothing_does_not_hide_another_sessions_write()
    {
        Set("original");
        Edit("first");
        _recorder.Touching(Document, [Page], [], stored: new Dictionary<Guid, Func<bool>> { [Page] = () => false });
        var nothing = _scope.Detach();
        _callers.Caller = Ai with { ClientSessionId = Guid.NewGuid() };
        Edit("theirs");
        _callers.Caller = Ai;
        Edit("third");

        nothing();

        var mine = _repository.Changes.Values.Single(
            change => _repository.Sessions[change.SessionId].ClientSessionId == Ai.ClientSessionId);
        Assert.That(mine.EditedInBetweenBy, Is.EqualTo(AiName));
    }

    [Test]
    public void A_write_after_a_session_was_closed_for_an_undo_starts_a_new_one()
    {
        Set("original");
        Edit("first");
        var first = _repository.Sessions.Keys.Single();

        Assert.That(_recorder.CloseSession(first), Is.True);
        Edit("second");

        Assert.Multiple(() =>
        {
            Assert.That(_repository.Sessions[first].Closed, Is.True);
            Assert.That(_repository.Sessions, Has.Count.EqualTo(2));
            Assert.That(_repository.GetChanges(first).Single().Fingerprint, Is.EqualTo(Current("first").State.Fingerprint()));
        });
    }

    [Test]
    public void A_session_that_cannot_be_closed_says_so()
    {
        Set("original");
        Edit("first");
        _repository.ThrowOnSave = true;

        Assert.Multiple(() =>
        {
            Assert.That(_recorder.CloseSession(_repository.Sessions.Keys.Single()), Is.False);
            Assert.That(_recorder.CloseSession(Guid.NewGuid()), Is.False);
        });
    }

    [Test]
    public void Marking_an_item_undone_keeps_who_and_when()
    {
        Set("original");
        Edit("first");
        Later(5);

        Assert.That(_recorder.MarkUndone(Change.SessionId, Document, Page, "Admin"), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(Change.UndoneBy, Is.EqualTo("Admin"));
            Assert.That(Change.UndoneAt, Is.EqualTo(_clock.Now.UtcDateTime));
            Assert.That(Title(Change.Snapshot), Is.EqualTo("original"));
        });
    }

    [Test]
    public void Marking_an_item_deleted_in_the_meantime_leaves_no_snapshot()
    {
        Set("original");
        Edit("first");
        _repository.BeforeSaveChange = () => _recorder.Deleted(Document, [(Page, "Page")]);
        _callers.Person = true;

        _recorder.MarkUndone(Change.SessionId, Document, Page, "Admin");

        Assert.Multiple(() =>
        {
            Assert.That(Change.Snapshot, Is.Null);
            Assert.That(Change.UndoneBy, Is.EqualTo("Admin"));
        });
    }

    [Test]
    public void What_tools_do_to_one_item_is_one_entry_in_the_session_of_the_other_changes()
    {
        var form = Guid.NewGuid();
        Set("original");
        Edit("first");

        _recorder.Noted(RewindItemType.Tool, form, "Contact", "Form", RewindWhat.Created, RewindToolDetail.With("forms", "create-form"));
        Later(1);
        _recorder.Noted(RewindItemType.Tool, form, null, "Form", RewindWhat.Edited, RewindToolDetail.With("forms", "add-form-fields"));
        _recorder.Noted(RewindItemType.Tool, form, null, "Form", RewindWhat.Edited, RewindToolDetail.With("forms", "add-form-fields"));

        RewindChange noted = _repository.Changes.Values.Single(change => change.ItemType == RewindItemType.Tool);
        Assert.That(_repository.Sessions, Has.Count.EqualTo(1));
        Assert.That((noted.Name, noted.What), Is.EqualTo(("Contact", RewindWhat.Created | RewindWhat.Edited)));
        Assert.That(noted.LastAt, Is.GreaterThan(noted.FirstAt));
        Assert.That(RewindToolDetail.FromJson(noted.Detail)!.Tools, Is.EqualTo(new[] { "create-form", "add-form-fields" }));
    }

    [Test]
    public void An_item_nobody_can_name_gets_the_label()
    {
        _recorder.Noted(RewindItemType.Tool, Page, null, "Form", RewindWhat.Deleted, RewindToolDetail.With("forms", "delete-form"));

        Assert.That(Change.Name, Is.EqualTo("Form"));
    }

    [Test]
    public void Tools_kept_for_one_item_are_limited()
    {
        for (var i = 0; i < 30; i++)
        {
            _recorder.Noted(RewindItemType.Tool, Page, null, "Form", RewindWhat.Edited, RewindToolDetail.With("forms", $"tool-{i}"));
        }

        Assert.That(RewindToolDetail.FromJson(Change.Detail)!.Tools, Has.Count.EqualTo(20));
    }
}

using System.Security.Claims;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public partial class RewindUndoServiceTests
{
    private const RewindItemType Document = RewindItemType.Document;

    private static readonly Guid SessionId = Guid.NewGuid();
    private static readonly Guid Bin = Constants.System.RecycleBinContentKey;

    private FakeRewindRepository _repository = null!;
    private FakeRewindContentAccess _content = null!;
    private FakeRewindPermissions _permissions = null!;
    private FakeClock _clock = null!;
    private RewindRecorder _recorder = null!;
    private RewindUndoService _service = null!;
    private IUser _admin = null!;

    [SetUp]
    public void SetUp()
    {
        _repository = new FakeRewindRepository();
        _content = new FakeRewindContentAccess { Now = () => Now.AddMinutes(5) };
        _permissions = new FakeRewindPermissions();
        _clock = new FakeClock();
        _recorder = new RewindRecorder(
            _repository,
            _content,
            new FakeRewindScope(),
            new FakeRewindCallerProvider(),
            Options.Create(new RewindOptions()),
            _clock,
            NullLogger<RewindRecorder>.Instance);
        _service = new RewindUndoService(
            _repository,
            _content,
            _permissions,
            _recorder,
            NullLogger<RewindUndoService>.Instance);
        _admin = Stub.Create<IUser>(new Dictionary<string, object?> { ["Name"] = "Admin" });
        Session(SessionId);
    }

    private void Session(Guid id) =>
        _repository.Sessions[id] = new RewindSession(
            id, Guid.NewGuid(), null, "claude-code", Now, Now, Closed: false, Incomplete: false);

    private DateTime Now => _clock.Now.UtcDateTime;

    private static RewindState State(
        string title = "old",
        string? published = null,
        Guid? parent = null,
        bool trashed = false,
        DateTime? updated = null) =>
        new(
            "Page",
            new Dictionary<string, string>(),
            published is not null,
            published is not null ? "Page" : null,
            new Dictionary<string, string>(),
            published is not null && published != title,
            null,
            parent,
            trashed,
            [new RewindValue("title", null, null, "string", title, published)],
            UpdatedAt: updated);

    // Without dates, an item was made, written and published long before any session.
    private Guid Put(
        RewindState state,
        string writer = "MCP API User",
        Guid? key = null,
        DateTime updated = default,
        DateTime publishedAt = default,
        DateTime created = default)
    {
        Guid id = key ?? Guid.NewGuid();
        _content.Items[(Document, id)] = new RewindCurrent(state, "Page", 1, writer, 1)
        {
            UpdatedAt = updated,
            CreatedAt = created,
            PublishedAt = FakeRewindContentAccess.Dates(state, publishedAt),
        };
        return id;
    }

    // The session took the item from "before" (null: it created it) to "after", which is where it is now.
    private RewindChange Changed(
        Guid key,
        RewindState? before,
        RewindState after,
        RewindWhat what = RewindWhat.Edited,
        Guid? session = null,
        RewindItemType type = Document)
    {
        var change = new RewindChange(
            Guid.NewGuid(), session ?? SessionId, type, key, "Page", before is null ? RewindWhat.Created : what, null,
            before?.ToJson(), false, after.Fingerprint(), Now, Now, null, null);
        _repository.Changes[change.Id] = change;
        return change;
    }

    [Test]
    public async Task The_status_carries_the_id_of_the_writer_it_names()
    {
        var change = Edited();
        _content.Items[(Document, change.ItemKey)] = new RewindCurrent(State("Anna's"), "Page", 7, "Anna", 1);

        RewindStatus status = (await _service.GetStatusAsync(SessionId))!.Single();

        Assert.That((status.Block, status.By, status.ByUserId), Is.EqualTo((RewindBlock.EditedSince, "Anna", (int?)7)));
    }

    // A second writer between two attempts: every attempt reads for itself.
    [Test]
    public async Task What_somebody_writes_while_the_undo_runs_is_seen()
    {
        var first = Edited();
        var second = Edited();
        _content.OnWrite = key =>
        {
            Guid other = key == first.ItemKey ? second.ItemKey : first.ItemKey;
            _content.Items[(Document, other)] = _content.Items[(Document, other)] with
            {
                State = State("Anna's"),
                WriterName = "Anna",
            };
            _content.OnWrite = null;
        };

        RewindUndoResult result = (await Undo())!;

        Assert.That(result.Undone, Has.Count.EqualTo(1));
        Assert.That((result.Skipped.Single().Block, result.Skipped.Single().By), Is.EqualTo((RewindBlock.EditedSince, "Anna")));
    }

    [Test]
    public async Task A_session_under_the_same_pages_reads_each_of_them_once_per_view()
    {
        Guid top = Put(State("old", "old"));
        Guid middle = Put(State("old", "old", parent: top));
        for (var i = 0; i < 20; i++)
        {
            Guid key = Put(State("new", "new", parent: middle));
            Changed(key, State("old", "old", parent: middle), State("new", "new", parent: middle));
        }

        var statuses = await _service.GetStatusAsync(SessionId);

        Assert.That(statuses!.Select(s => s.Block), Is.All.EqualTo(RewindBlock.None));
        // One view for the items as they are and one for them as the steps would leave them.
        Assert.That(_content.ReadKeys.Count(read => read.Key == top), Is.InRange(1, 2));
        Assert.That(_content.ReadKeys.Count(read => read.Key == middle), Is.InRange(1, 2));
        Assert.That(_content.ParentChecks, Has.Count.LessThanOrEqualTo(2));
    }

    // Unpublishing looks at everything below, where only the items the session changed are compared.
    [Test]
    public async Task Pages_the_session_didnt_change_are_read_without_their_published_template()
    {
        Guid page = Put(State("new", "new"));
        Changed(page, State("new"), State("new", "new"), RewindWhat.Published);
        Guid changed = Put(State("new", "new", parent: page) with { PublishedTemplateId = 3 });
        Changed(changed, null, State("new", "new", parent: page) with { PublishedTemplateId = 3 });
        Guid untouched = Put(State("x", "x", parent: page) with { PublishedTemplateId = 3 });

        var statuses = await _service.GetStatusAsync(SessionId);

        Assert.That(statuses!.Select(s => s.Block), Is.All.EqualTo(RewindBlock.None));
        Assert.That(_content.ReadKeys.Where(read => read.Key == untouched).Select(read => read.Template), Is.Not.Empty.And.All.False);
        Assert.That(_content.ReadKeys.Where(read => read.Key == changed).Select(read => read.Template), Is.Not.Empty.And.All.True);
    }

    private RewindChange Edited(string from = "old", string to = "new")
    {
        Guid key = Put(State(to));
        return Changed(key, State(from), State(to));
    }

    private RewindChange EditedInBetween(string name)
    {
        var change = Edited() with { EditedInBetweenBy = name };
        _repository.Changes[change.Id] = change;
        return change;
    }

    private void SomebodyEdits(RewindChange change, string name = "Anna") => Put(State("Anna's"), name, change.ItemKey);

    private Task<RewindUndoResult?> Undo(params RewindChange[] changes) => Undo(false, changes);

    private async Task<RewindUndoResult?> Undo(bool force, params RewindChange[] changes) =>
        await _service.UndoAsync(
            new ClaimsPrincipal(),
            _admin,
            SessionId,
            changes.Length == 0 ? null : changes.Select(change => change.Id).ToList(),
            force);

    private Task<RewindUndoResult?> Forced(RewindChange change, string? stateHash) =>
        _service.UndoAsync(new ClaimsPrincipal(), _admin, SessionId, [change.Id], force: true, stateHash);

    private async Task<IReadOnlyDictionary<Guid, RewindStatus>> Status() =>
        (await _service.GetStatusAsync(SessionId))!.ToDictionary(status => status.Change.Id);

    private RewindState Stored(RewindChange change) => _content.Items[(Document, change.ItemKey)].State;

    private RewindChange Entry(RewindChange change) => _repository.Changes[change.Id];

    private static IEnumerable<Guid> Ids(IEnumerable<RewindOutcome> outcomes) => outcomes.Select(outcome => outcome.ChangeId);

    [Test]
    public async Task No_such_session_gives_null() => Assert.Multiple(async () =>
    {
        Assert.That(await _service.GetStatusAsync(Guid.NewGuid()), Is.Null);
        Assert.That(await _service.UndoAsync(new ClaimsPrincipal(), _admin, Guid.NewGuid(), null, false), Is.Null);
    });

    [Test]
    public async Task Undo_session_undoes_the_rest_when_one_item_was_edited_since()
    {
        var first = Edited();
        var second = Edited();
        SomebodyEdits(second);

        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(Ids(result.Undone), Is.EqualTo(new[] { first.Id }));
            Assert.That(Ids(result.Skipped), Is.EqualTo(new[] { second.Id }));
            Assert.That(result.Skipped[0].Block, Is.EqualTo(RewindBlock.EditedSince));
            Assert.That(result.Skipped[0].By, Is.EqualTo("Anna"));
            Assert.That(result.Failed, Is.Empty);
            Assert.That(Stored(second).Values[0].Draft, Is.EqualTo("Anna's"));
        });
    }

    [Test]
    public async Task Force_undoes_one_edited_item()
    {
        var change = Edited();
        SomebodyEdits(change);

        RewindUndoResult result = (await Undo(force: true, change))!;

        Assert.Multiple(() =>
        {
            Assert.That(Ids(result.Undone), Is.EqualTo(new[] { change.Id }));
            Assert.That(Stored(change).Values[0].Draft, Is.EqualTo("old"));
        });
    }

    [Test]
    public async Task The_status_gives_a_hash_of_the_item_only_where_undo_can_be_forced()
    {
        var untouched = Edited();
        var edited = Edited();
        SomebodyEdits(edited);

        var status = await Status();

        Assert.That(status[untouched.Id].StateHash, Is.Null);
        Assert.That(status[edited.Id].StateHash, Is.EqualTo(Stored(edited).Fingerprint()));
    }

    [Test]
    public async Task A_forced_undo_with_the_hash_of_the_item_as_it_is_undoes_it()
    {
        var change = Edited();
        SomebodyEdits(change);

        RewindUndoResult result = (await Forced(change, (await Status())[change.Id].StateHash))!;

        Assert.That(Ids(result.Undone), Is.EqualTo(new[] { change.Id }));
        Assert.That(Stored(change).Values[0].Draft, Is.EqualTo("old"));
    }

    [Test]
    public async Task What_somebody_writes_between_the_status_and_a_forced_undo_stays()
    {
        var change = Edited();
        SomebodyEdits(change);
        var seen = (await Status())[change.Id].StateHash;
        Put(State("Bob's"), "Bob", change.ItemKey);

        RewindUndoResult result = (await Forced(change, seen))!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Undone, Is.Empty);
            Assert.That((result.Skipped.Single().Block, result.Skipped.Single().By), Is.EqualTo((RewindBlock.EditedSince, "Bob")));
            Assert.That(Stored(change).Values[0].Draft, Is.EqualTo("Bob's"));
            Assert.That(Entry(change).UndoneAt, Is.Null);
        });
    }

    // Compared with what is read under the item's lock, not with what was read before it.
    [Test]
    public async Task What_somebody_writes_just_before_the_item_is_locked_stays_too()
    {
        var change = Edited();
        SomebodyEdits(change);
        var seen = (await Status())[change.Id].StateHash;
        _content.OnLock = () => Put(State("Bob's"), "Bob", change.ItemKey);

        RewindUndoResult result = (await Forced(change, seen))!;

        Assert.That(result.Skipped.Single().By, Is.EqualTo("Bob"));
        Assert.That(Stored(change).Values[0].Draft, Is.EqualTo("Bob's"));
    }

    // The block of an edit between the session's own changes comes first, and it must not let a later edit be lost.
    [Test]
    public async Task A_later_edit_is_kept_also_where_somebody_edited_during_the_session()
    {
        var change = Edited() with { EditedInBetweenBy = "Anna" };
        _repository.Changes[change.Id] = change;
        var seen = (await Status())[change.Id].StateHash;
        Put(State("Bob's"), "Bob", change.ItemKey);

        RewindUndoResult result = (await Forced(change, seen))!;

        RewindOutcome skipped = result.Skipped.Single();
        Assert.That((skipped.Block, skipped.By, skipped.LaterBy), Is.EqualTo((RewindBlock.EditedInBetween, "Anna", "Bob")));
        Assert.That(Stored(change).Values[0].Draft, Is.EqualTo("Bob's"));
    }

    // Bob saved before anybody looked, so the hash holds their work: they have to be named, or force loses it unseen.
    [TestCase("Anna", "Bob")]
    [TestCase("Anna", "Anna")]
    [TestCase("Anna", "MCP API User")]
    [TestCase("MCP API User", "Bob")]
    [TestCase("MCP API User", "MCP API User")]
    public async Task Somebody_who_edited_during_the_session_and_whoever_wrote_later_are_both_named(
        string during,
        string later)
    {
        var change = EditedInBetween(during);
        _content.Items[(Document, change.ItemKey)] = new RewindCurrent(State("later"), "Page", 7, later, 1);

        RewindStatus status = (await Status())[change.Id];
        RewindOutcome skipped = (await Undo(change))!.Skipped.Single();

        Assert.Multiple(() =>
        {
            Assert.That(
                (status.Block, status.By, status.LaterBy, status.LaterByUserId),
                Is.EqualTo((RewindBlock.EditedInBetween, during, later, (int?)7)));
            Assert.That(
                (skipped.Block, skipped.By, skipped.LaterBy, skipped.LaterByUserId),
                Is.EqualTo((RewindBlock.EditedInBetween, during, later, (int?)7)));
        });
    }

    [Test]
    public async Task No_later_writer_is_named_for_an_item_as_the_session_left_it()
    {
        var change = EditedInBetween("Anna");

        RewindStatus status = (await Status())[change.Id];
        RewindOutcome skipped = (await Undo(change))!.Skipped.Single();

        Assert.That((status.LaterBy, skipped.LaterBy), Is.EqualTo(((string?)null, (string?)null)));
    }

    [Test]
    public async Task No_later_writer_is_named_where_only_the_later_edit_blocks()
    {
        var change = Edited();
        SomebodyEdits(change);

        Assert.That((await Status())[change.Id].LaterBy, Is.Null);
    }

    // A writer without a name still counts: empty says it changed, null that it didn't.
    [Test]
    public async Task A_later_edit_by_somebody_without_a_name_is_still_told()
    {
        var change = EditedInBetween("Anna");
        _content.Items[(Document, change.ItemKey)] = new RewindCurrent(State("later"), "Page", 7, null, 1);

        Assert.That((await Status())[change.Id].LaterBy, Is.EqualTo(string.Empty));
    }

    // The answer must not tell somebody who may not undo whether a guessed hash was right.
    [Test]
    public async Task Without_permission_the_hash_sent_makes_no_difference([Values] bool onlyAfterPlacing)
    {
        var change = Edited();
        SomebodyEdits(change);
        var right = Stored(change).Fingerprint();
        (onlyAfterPlacing ? _permissions.DeniedAfterPlacing : _permissions.Denied).Add(change.ItemKey);

        RewindOutcome matching = (await Forced(change, right))!.Skipped.Single();
        RewindOutcome guessed = (await Forced(change, "00"))!.Skipped.Single();
        RewindOutcome without = (await Forced(change, null))!.Skipped.Single();

        Assert.That(
            new[] { matching.Block, guessed.Block, without.Block },
            Is.All.EqualTo(RewindBlock.NoPermission));
        Assert.That(Stored(change).Values[0].Draft, Is.EqualTo("Anna's"));
    }

    [Test]
    public async Task Status_says_when_the_published_page_changes_and_stays_live()
    {
        var page = Put(State("new", "new"));
        var change = Changed(page, State("old", "old"), State("new", "new"), RewindWhat.Edited | RewindWhat.Published);

        Assert.That((await Status())[change.Id].Live, Is.EqualTo(RewindLive.ChangesPublished));
    }

    // Back as the session left it: nobody's work is in the way any more.
    [Test]
    public async Task A_forced_undo_goes_ahead_when_the_later_edit_was_taken_back()
    {
        var change = Edited();
        SomebodyEdits(change);
        var seen = (await Status())[change.Id].StateHash;
        Put(State("new"), "Anna", change.ItemKey);

        RewindUndoResult result = (await Forced(change, seen))!;

        Assert.That(Ids(result.Undone), Is.EqualTo(new[] { change.Id }));
    }

    [Test]
    public async Task An_outcome_carries_the_id_of_the_writer_it_names()
    {
        var change = Edited();
        _content.Items[(Document, change.ItemKey)] = new RewindCurrent(State("Anna's"), "Page", 7, "Anna", 1);

        RewindUndoResult result = (await Undo())!;

        Assert.That(result.Skipped.Single().ByUserId, Is.EqualTo(7));
    }

    [Test]
    public async Task Force_is_ignored_for_more_than_one_item()
    {
        var first = Edited();
        var second = Edited();
        SomebodyEdits(first);
        SomebodyEdits(second);

        RewindUndoResult both = (await Undo(force: true, first, second))!;
        RewindUndoResult session = (await Undo(force: true))!;

        Assert.Multiple(() =>
        {
            Assert.That(both.Undone, Is.Empty);
            Assert.That(both.Skipped, Has.Count.EqualTo(2));
            Assert.That(session.Undone, Is.Empty);
            Assert.That(_content.Writes, Is.Empty);
        });
    }

    [Test]
    public async Task Force_does_not_skip_missing_permission_or_a_gone_parent()
    {
        var denied = Edited();
        SomebodyEdits(denied);
        _permissions.Denied.Add(denied.ItemKey);
        var parent = Guid.NewGuid();
        var moved = Put(State(parent: null));
        var orphan = Changed(moved, State(parent: parent), State(parent: null), RewindWhat.Moved) with { EditedInBetweenBy = "Anna" };
        _repository.Changes[orphan.Id] = orphan;

        RewindUndoResult first = (await Undo(force: true, denied))!;
        RewindUndoResult second = (await Undo(force: true, orphan))!;

        Assert.Multiple(() =>
        {
            Assert.That(first.Skipped.Single().Block, Is.EqualTo(RewindBlock.NoPermission));
            Assert.That(second.Skipped.Single().Block, Is.EqualTo(RewindBlock.ParentGone));
            Assert.That(_content.Writes, Is.Empty);
        });
    }

    [Test]
    public async Task A_created_page_with_someone_elses_child_is_skipped()
    {
        var page = Put(State());
        var created = Changed(page, null, State());
        Put(State(parent: page), "Anna");

        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Skipped.Single().Block, Is.EqualTo(RewindBlock.HoldsOthersItems));
            Assert.That(result.Skipped.Single().By, Is.EqualTo("Anna"));
            Assert.That(_content.Writes, Is.Empty);
            Assert.That(Stored(created).Trashed, Is.False);
        });
    }

    [Test]
    public async Task An_item_goes_back_to_the_bin_only_with_what_came_out_of_it([Values] bool added)
    {
        var page = Put(State());
        var bin = Constants.System.RecycleBinContentKey;
        var restored = Changed(page, State(parent: bin, trashed: true), State(), RewindWhat.Moved);
        Put(State(parent: page));
        if (added)
        {
            Put(State(parent: page), "Anna", updated: Now.AddMinutes(1));
        }

        RewindUndoResult result = (await Undo(force: true, restored))!;

        Assert.Multiple(() =>
        {
            Assert.That(
                result.Skipped.Select(s => (s.Block, s.By)),
                Is.EqualTo(added ? new[] { (RewindBlock.HoldsOthersItems, (string?)"Anna") } : []));
            Assert.That(_content.Writes, Has.Count.EqualTo(added ? 0 : 1));
        });
    }

    [Test]
    public async Task A_created_page_whose_child_someone_edited_is_skipped_and_so_is_the_child()
    {
        var page = Put(State());
        var parent = Changed(page, null, State());
        var key = Put(State(parent: page));
        var child = Changed(key, null, State(parent: page));
        Put(State("Anna's", parent: page), "Anna", key);

        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Skipped.Single(s => s.ChangeId == parent.Id).Block, Is.EqualTo(RewindBlock.HoldsOthersItems));
            Assert.That(result.Skipped.Single(s => s.ChangeId == child.Id).Block, Is.EqualTo(RewindBlock.EditedSince));
            Assert.That(_content.Writes, Is.Empty);
        });
    }

    [Test]
    public async Task A_created_page_holding_only_this_sessions_items_is_trashed_and_they_count_as_undone()
    {
        var page = Put(State());
        var parent = Changed(page, null, State());
        var key = Put(State(parent: page));
        var child = Changed(key, null, State(parent: page));

        var status = await Status();
        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(status.Values.Select(s => s.Block), Is.All.EqualTo(RewindBlock.None));
            Assert.That(_content.Writes, Is.EqualTo(new[] { ("trash", page) }));
            Assert.That(Ids(result.Undone), Is.EquivalentTo(new[] { parent.Id, child.Id }));
            Assert.That(Entry(child).UndoneAt, Is.Not.Null);
        });
    }

    [Test]
    public async Task A_page_the_session_moved_into_a_created_page_is_moved_back_first()
    {
        var folder = Put(State());
        var created = Changed(folder, null, State());
        var key = Put(State(parent: folder));
        var moved = Changed(key, State(), State(parent: folder), RewindWhat.Moved);

        var status = await Status();
        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(status.Values.Select(s => s.Block), Is.All.EqualTo(RewindBlock.None));
            Assert.That(_content.Writes, Is.EqualTo(new[] { ("restore", key), ("trash", folder) }));
            Assert.That(Ids(result.Undone), Is.EquivalentTo(new[] { created.Id, moved.Id }));
            Assert.That(Stored(moved).Trashed, Is.False);
        });
    }

    [Test]
    public async Task A_parent_put_back_earlier_in_the_same_undo_counts_as_available()
    {
        var parent = Guid.NewGuid();
        var page = Guid.NewGuid();
        // The page was edited, then trashed together with its parent.
        Put(State(parent: Bin, trashed: true), key: parent);
        Put(State("new", parent: parent, trashed: true), key: page);
        var edited = Changed(page, State(parent: parent), State("new", parent: parent));
        var trashed = Changed(parent, State(), State(parent: Bin, trashed: true), RewindWhat.Trashed);

        var status = await Status();
        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(status[edited.Id].Block, Is.EqualTo(RewindBlock.None));
            Assert.That(status[trashed.Id].Block, Is.EqualTo(RewindBlock.None));
            Assert.That(Ids(result.Undone), Is.EquivalentTo(new[] { edited.Id, trashed.Id }));
            Assert.That(_content.Writes.Select(write => write.Key), Is.EqualTo(new[] { parent, page }));
        });
    }

    [Test]
    public async Task A_page_under_a_parent_that_stays_in_the_bin_is_skipped()
    {
        var parent = Put(State(parent: Bin, trashed: true), "Anna");
        var page = Put(State("new", parent: parent, trashed: true));
        var edited = Changed(page, State(parent: parent), State("new", parent: parent));

        var status = await Status();
        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(status[edited.Id].Block, Is.EqualTo(RewindBlock.ParentGone));
            Assert.That(result.Skipped.Single().Block, Is.EqualTo(RewindBlock.ParentGone));
            Assert.That(_content.Writes, Is.Empty);
        });
    }

    [Test]
    public async Task Status_says_what_goes_live_or_offline()
    {
        var offline = Put(State());
        var unpublished = Changed(offline, State(published: "old"), State(), RewindWhat.Unpublished);
        var created = Changed(Put(State(published: "old")), null, State(published: "old"));
        var draft = Put(State("new", published: "old"));
        var edited = Changed(draft, State(published: "old"), State("new", published: "old"));

        var status = await Status();

        Assert.Multiple(() =>
        {
            Assert.That(status[unpublished.Id].Live, Is.EqualTo(RewindLive.GoesLive));
            Assert.That(status[created.Id].Live, Is.EqualTo(RewindLive.GoesOffline));
            Assert.That(status[edited.Id].Live, Is.EqualTo(RewindLive.None));
            Assert.That(_content.Writes, Is.Empty);
        });
    }

    [Test]
    public async Task A_failure_does_not_stop_the_others_and_leaves_its_item_alone()
    {
        var failing = Edited();
        var other = Edited();
        _content.Errors[failing.ItemKey] = "Field X is mandatory";

        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Failed.Single().Error, Is.EqualTo("Field X is mandatory"));
            Assert.That(result.Failed.Single().ChangeId, Is.EqualTo(failing.Id));
            Assert.That(Ids(result.Undone), Is.EqualTo(new[] { other.Id }));
            Assert.That(Stored(failing).Values[0].Draft, Is.EqualTo("new"), "rolled back");
            Assert.That(Entry(failing).UndoneAt, Is.Null);
        });
    }

    [Test]
    public async Task An_exception_from_one_item_does_not_stop_the_others()
    {
        var failing = Edited();
        var other = Edited();
        _content.OnWrite = key =>
        {
            if (key == failing.ItemKey)
            {
                throw new InvalidOperationException("Parent does not exist or is trashed.");
            }
        };

        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Failed.Single().Error, Is.EqualTo("The item could not be undone (InvalidOperationException)."));
            Assert.That(Ids(result.Undone), Is.EqualTo(new[] { other.Id }));
            Assert.That(_content.OpenScopes, Is.Zero);
        });
    }

    [Test]
    public async Task A_change_Umbraco_rolls_back_is_not_reported_as_undone()
    {
        var change = Edited();
        _content.RefuseComplete = true;

        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Undone, Is.Empty);
            Assert.That(result.Failed.Single().Error, Is.Not.Null);
            Assert.That(Entry(change).UndoneAt, Is.Null);
        });
    }

    [Test]
    public async Task Skipped_properties_are_reported()
    {
        var change = Edited();
        _content.Skips[change.ItemKey] = ["subtitle"];

        RewindUndoResult result = (await Undo())!;

        Assert.That(result.Undone.Single().SkippedProperties, Is.EqualTo(new[] { "subtitle" }));
    }

    [Test]
    public async Task No_permission_is_skipped_and_nothing_is_written()
    {
        var change = Edited();
        _permissions.Denied.Add(change.ItemKey);

        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Skipped.Single().Block, Is.EqualTo(RewindBlock.NoPermission));
            Assert.That(_content.Writes, Is.Empty);
        });
    }

    [Test]
    public async Task Undoing_closes_the_session_before_the_first_item_changes()
    {
        Edited();
        Edited();
        var closed = new List<bool>();
        _content.OnWrite = _ => closed.Add(_repository.Sessions[SessionId].Closed);

        await Undo();

        Assert.That(closed, Is.EqualTo(new[] { true, true }));
    }

    [Test]
    public async Task The_session_stays_open_when_every_item_is_skipped()
    {
        var change = Edited();
        SomebodyEdits(change);

        await Undo();

        Assert.That(_repository.Sessions[SessionId].Closed, Is.False);
    }

    [Test]
    public async Task A_session_that_cannot_be_closed_changes_nothing()
    {
        var change = Edited();
        _repository.ThrowOnSave = true;

        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Failed.Single().ChangeId, Is.EqualTo(change.Id));
            Assert.That(_content.Writes, Is.Empty);
        });
    }

    [Test]
    public async Task Undone_items_are_marked_with_who_and_when()
    {
        var change = Edited();
        _clock.Now = _clock.Now.AddHours(2);

        await Undo();
        RewindUndoResult again = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(Entry(change).UndoneAt, Is.EqualTo(Now));
            Assert.That(Entry(change).UndoneBy, Is.EqualTo("Admin"));
            Assert.That(again.Skipped.Single().Block, Is.EqualTo(RewindBlock.AlreadyUndone));
            Assert.That(again.Skipped.Single().By, Is.EqualTo("Admin"));
            Assert.That(_content.Writes, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Marking_happens_after_the_items_scope_has_ended()
    {
        Edited();
        var open = new List<int>();
        _content.OnWrite = _ => _repository.BeforeSaveChange = () => open.Add(_content.OpenScopes);

        await Undo();

        Assert.That(open, Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public async Task An_item_that_could_not_be_marked_is_still_reported_as_undone_with_an_error()
    {
        var change = Edited();
        _content.OnWrite = _ => _repository.FailChange = _ => true;

        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Undone.Single().ChangeId, Is.EqualTo(change.Id));
            Assert.That(result.Undone.Single().Error, Is.Not.Null);
        });
    }

    [Test]
    public async Task Two_sessions_on_one_item_undone_newest_first_need_no_force()
    {
        var earlier = Guid.NewGuid();
        Session(earlier);
        var key = Put(State("third"));
        var first = Changed(key, State("first"), State("second"), session: earlier);
        var second = Changed(key, State("second"), State("third"));

        RewindUndoResult newest = (await Undo())!;
        RewindUndoResult oldest = (await _service.UndoAsync(new ClaimsPrincipal(), _admin, earlier, null, false))!;

        Assert.Multiple(() =>
        {
            Assert.That(Ids(newest.Undone), Is.EqualTo(new[] { second.Id }));
            Assert.That(Ids(oldest.Undone), Is.EqualTo(new[] { first.Id }));
            Assert.That(Stored(first).Values[0].Draft, Is.EqualTo("first"));
        });
    }

    [Test]
    public async Task What_cannot_be_undone_is_skipped_without_a_write()
    {
        var type = Changed(Guid.NewGuid(), State(), State(), type: RewindItemType.DataType);
        var gone = Changed(Guid.NewGuid(), State(), State("new"));

        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Skipped.Single(s => s.ChangeId == type.Id).Block, Is.EqualTo(RewindBlock.NotSupported));
            Assert.That(result.Skipped.Single(s => s.ChangeId == gone.Id).Block, Is.EqualTo(RewindBlock.Deleted));
            Assert.That(_content.Writes, Is.Empty);
            Assert.That(_repository.Sessions[SessionId].Closed, Is.False);
        });
    }
}

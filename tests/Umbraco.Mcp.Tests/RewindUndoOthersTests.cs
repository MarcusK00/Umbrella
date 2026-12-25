using NUnit.Framework;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

/// <summary>What an undo must leave alone: other people's pages, and what a user may not change.</summary>
public partial class RewindUndoServiceTests
{
    private DateTime Later => Now.AddMinutes(1);

    // A page the session published: it was a draft before.
    private (Guid Key, RewindChange Change) PublishedByTheSession(Guid? parent = null)
    {
        var key = Put(State(published: "old", parent: parent), publishedAt: Now);
        return (key, Changed(key, State(parent: parent), State(published: "old", parent: parent), RewindWhat.Published));
    }

    private static RewindState Languages(Guid? parent, params string[] published) =>
        new(
            null,
            new Dictionary<string, string> { ["en-US"] = "Page", ["da-DK"] = "Side" },
            published.Length > 0,
            null,
            published.ToDictionary(culture => culture, _ => "Page"),
            false,
            null,
            parent,
            false,
            [new RewindValue("title", "en-US", null, "string", "text", published.Contains("en-US") ? "text" : null)]);

    private bool Trashed(Guid key) => _content.Items[(Document, key)].State.Trashed;

    private async Task<(RewindBlock Status, RewindOutcome? Skipped)> Both(RewindChange change)
    {
        var status = (await Status())[change.Id].Block;
        RewindUndoResult result = (await Undo(change))!;
        return (status, result.Skipped.SingleOrDefault());
    }

    [Test]
    public async Task Unpublishing_is_refused_when_someone_published_a_subpage_since()
    {
        var (page, change) = PublishedByTheSession();
        Guid theirs = Put(State(published: "theirs", parent: page), "Anna", publishedAt: Later, created: Later);
        _content.Items[(Document, theirs)] = _content.Items[(Document, theirs)] with { WriterId = 9 };
        var holder = (await Status())[change.Id].ByUserId;

        var (status, skipped) = await Both(change);

        Assert.Multiple(() =>
        {
            Assert.That(holder, Is.EqualTo(9));
            Assert.That(status, Is.EqualTo(RewindBlock.HoldsOthersItems));
            Assert.That(skipped?.Block, Is.EqualTo(RewindBlock.HoldsOthersItems));
            Assert.That(skipped?.By, Is.EqualTo("Anna"));
            Assert.That(_content.Writes, Is.Empty);
        });
    }

    // Published long before the session, so it was live where it was: only the move brought it under this page.
    [Test]
    public async Task Unpublishing_is_refused_when_a_published_page_was_moved_under_it()
    {
        var (page, change) = PublishedByTheSession();
        Put(State(published: "theirs", parent: page), "Anna", updated: Later);

        var (status, skipped) = await Both(change);

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(RewindBlock.HoldsOthersItems));
            Assert.That((skipped?.Block, skipped?.By), Is.EqualTo(((RewindBlock?)RewindBlock.HoldsOthersItems, "Anna")));
            Assert.That(_content.Writes, Is.Empty);
        });
    }

    // The same move, made by the session before it published the page above: the dates say nothing about it.
    [Test]
    public async Task Unpublishing_is_refused_while_a_published_page_the_session_moved_under_it_stays_there()
    {
        var folder = Put(State(published: "folder"), publishedAt: Now);
        var (page, change) = PublishedByTheSession();
        var live = Put(State(published: "theirs", parent: page));
        var moved = Changed(
            live,
            State(published: "theirs", parent: folder),
            State(published: "theirs", parent: page),
            RewindWhat.Moved);

        RewindUndoResult alone = (await Undo(change))!;
        Assert.That(alone.Skipped.Single().Block, Is.EqualTo(RewindBlock.HoldsOthersItems));
        Assert.That(_content.Writes, Is.Empty);

        RewindUndoResult all = (await Undo())!;

        Assert.That(Ids(all.Undone), Is.EquivalentTo(new[] { change.Id, moved.Id }));
    }

    // The created page is looked at first, and holds the restored one until that is back in the bin.
    [Test]
    public async Task What_held_others_items_is_undone_once_they_are_out()
    {
        var created = Put(State());
        var parent = Changed(created, null, State());
        var key = Put(State(parent: created));
        var restored = Changed(key, State(parent: Bin, trashed: true), State(parent: created), RewindWhat.Moved);

        var status = await Status();
        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(status.Values.Select(s => s.Block), Is.All.EqualTo(RewindBlock.None));
            Assert.That(result.Skipped, Is.Empty);
            Assert.That(Ids(result.Undone), Is.EquivalentTo(new[] { parent.Id, restored.Id }));
            Assert.That(Trashed(created), Is.True);
        });
    }

    [TestCase("da-DK", RewindBlock.HoldsOthersItems)]
    [TestCase("en-US", RewindBlock.None)]
    public async Task Unpublishing_a_language_is_refused_for_subpages_published_in_it(string theirs, RewindBlock expected)
    {
        var page = Put(Languages(null, "en-US", "da-DK"), publishedAt: Now);
        var change = Changed(page, Languages(null, "en-US"), Languages(null, "en-US", "da-DK"), RewindWhat.Published);
        Put(Languages(page, theirs), "Anna", publishedAt: Later, created: Later);

        RewindUndoResult result = (await Undo(change))!;

        Assert.That(result.Skipped.SingleOrDefault()?.Block ?? RewindBlock.None, Is.EqualTo(expected));
    }

    [Test]
    public async Task Subpages_published_before_or_by_the_session_dont_stop_an_unpublish()
    {
        var (page, change) = PublishedByTheSession();
        // Marked as published long ago, and only online again because the session published the page.
        Put(State(published: "their old", parent: page), "Anna");
        // Published by the session: a draft before it.
        PublishedByTheSession(page);
        // Published long ago and published again with the page, in the same go.
        var old = Put(State("new", published: "new", parent: page), publishedAt: Now);
        Changed(old, State(published: "old", parent: page), State("new", published: "new", parent: page), RewindWhat.Published);

        RewindUndoResult result = (await Undo(change))!;

        Assert.That(Ids(result.Undone), Is.EqualTo(new[] { change.Id }));
    }

    [Test]
    public async Task A_subpage_is_republished_before_the_page_above_it_is_unpublished()
    {
        var (page, change) = PublishedByTheSession();
        var old = Put(State("typo", published: "typo", parent: page), publishedAt: Now);
        var fix = Changed(
            old,
            State(published: "old", parent: page, updated: default(DateTime)),
            State("typo", published: "typo", parent: page),
            RewindWhat.Published);

        var status = await Status();
        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(status.Values.Select(s => s.Block), Is.All.EqualTo(RewindBlock.None));
            Assert.That(result.Failed, Is.Empty);
            Assert.That(Ids(result.Undone), Is.EquivalentTo(new[] { change.Id, fix.Id }));
            Assert.That(_content.Writes.Select(w => w.Key), Is.EqualTo(new[] { old, page }));
        });
    }

    [Test]
    public async Task A_persons_new_subpage_the_session_published_again_still_counts()
    {
        var (page, change) = PublishedByTheSession();
        var theirs = Put(State("typo fixed", published: "typo fixed", parent: page), publishedAt: Later, created: Later);
        Changed(
            theirs,
            State(published: "theirs", parent: page),
            State("typo fixed", published: "typo fixed", parent: page),
            RewindWhat.Published);

        var (status, skipped) = await Both(change);

        Assert.That((status, skipped?.Block), Is.EqualTo((RewindBlock.HoldsOthersItems, (RewindBlock?)RewindBlock.HoldsOthersItems)));
    }

    // The session took the page out of the bin; "came" lay under it there.
    private (Guid Page, RewindChange Restored, Guid Came) TakenOutOfTheBin()
    {
        var page = Put(State());
        var restored = Changed(page, State(parent: Bin, trashed: true), State(), RewindWhat.Moved);
        var came = Put(State(parent: page));
        return (page, restored, came);
    }

    [Test]
    public async Task A_persons_page_the_session_edited_doesnt_go_to_the_bin_with_the_restored_page()
    {
        var (page, restored, _) = TakenOutOfTheBin();
        var theirs = Put(State("typo fixed", parent: page), updated: Later, created: Later);
        var edit = Changed(
            theirs,
            State("theirs", parent: page, updated: Later),
            State("typo fixed", parent: page));

        var status = await Status();
        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(status[restored.Id].Block, Is.EqualTo(RewindBlock.HoldsOthersItems));
            Assert.That(result.Skipped.Single().ChangeId, Is.EqualTo(restored.Id));
            Assert.That(Ids(result.Undone), Is.EqualTo(new[] { edit.Id }));
            Assert.That(Trashed(theirs), Is.False);
        });
    }

    [Test]
    public async Task A_page_the_session_moved_under_the_restored_page_is_moved_out_first_or_keeps_it_out_of_the_bin()
    {
        var folder = Put(State());
        var (page, restored, _) = TakenOutOfTheBin();
        var live = Put(State(published: "live", parent: page), updated: Later);
        var moved = Changed(
            live,
            State(published: "live", parent: folder),
            State(published: "live", parent: page),
            RewindWhat.Moved);

        RewindUndoResult alone = (await Undo(restored))!;
        Assert.That(alone.Skipped.Single().Block, Is.EqualTo(RewindBlock.HoldsOthersItems));
        Assert.That(Trashed(live), Is.False);

        var status = await Status();
        RewindUndoResult all = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(status.Values.Select(s => s.Block), Is.All.EqualTo(RewindBlock.None));
            Assert.That(Ids(all.Undone), Is.EquivalentTo(new[] { restored.Id, moved.Id }));
            Assert.That(Trashed(live), Is.False);
            Assert.That(Trashed(page), Is.True);
        });
    }

    [Test]
    public async Task An_item_that_goes_back_into_the_bin_is_undone_after_the_edits_below_it()
    {
        var page = Put(State());
        var restored = Changed(page, State(parent: Bin, trashed: true), State(), RewindWhat.Moved);
        var came = Put(State("typo fixed", parent: page), updated: Now);
        var edit = Changed(came, State(parent: page, updated: default(DateTime)), State("typo fixed", parent: page));

        var status = await Status();
        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(status.Values.Select(s => s.Block), Is.All.EqualTo(RewindBlock.None));
            Assert.That(Ids(result.Undone), Is.EquivalentTo(new[] { restored.Id, edit.Id }));
            Assert.That(_content.Writes.Select(w => w.Key), Is.EqualTo(new[] { came, page }));
            Assert.That(Stored(edit).Values[0].Draft, Is.EqualTo("old"));
        });
    }

    [Test]
    public async Task A_commit_that_fails_is_not_reported_as_undone()
    {
        var change = Edited();
        _content.CommitThrows = true;

        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Undone, Is.Empty);
            Assert.That(result.Failed.Single().Error, Is.EqualTo("The item could not be undone (InvalidOperationException)."));
            Assert.That(Entry(change).UndoneAt, Is.Null);
        });
    }

    [Test]
    public async Task A_failure_after_the_commit_is_reported_with_the_undo()
    {
        var change = Edited();
        _content.DisposeThrowsAfterCommit = true;

        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(Ids(result.Undone), Is.EqualTo(new[] { change.Id }));
            Assert.That(
                result.Undone.Single().Error,
                Is.EqualTo("The item was undone, but then something failed (InvalidOperationException)."));
            Assert.That(Entry(change).UndoneAt, Is.Not.Null);
        });
    }

    [Test]
    public async Task A_created_page_under_a_trashed_parent_is_put_in_the_bin_itself()
    {
        var folder = Put(State(parent: Bin, trashed: true));
        var page = Put(State(parent: folder, trashed: true));
        var created = Changed(page, null, State(parent: folder));

        var (status, skipped) = await Both(created);

        Assert.Multiple(() =>
        {
            Assert.That((status, skipped), Is.EqualTo((RewindBlock.None, (RewindOutcome?)null)));
            Assert.That(_content.Writes, Is.EqualTo(new[] { ("trash", page) }));
            Assert.That(Stored(created).ParentKey, Is.EqualTo(Bin));
        });
    }

    [TestCase(true, RewindLive.GoesOffline)]
    [TestCase(false, RewindLive.GoesLive)]
    public async Task Moving_back_says_what_the_places_do_to_the_site(bool backUnderUnpublished, RewindLive expected)
    {
        var live = Put(State(published: "old"));
        var draft = Put(State());
        var (from, to) = backUnderUnpublished ? (live, draft) : (draft, live);
        var page = Put(State(published: "page", parent: from));
        var moved = Changed(page, State(published: "page", parent: to), State(published: "page", parent: from), RewindWhat.Moved);

        Assert.That((await Status())[moved.Id].Live, Is.EqualTo(expected));
    }

    [Test]
    public async Task Moving_back_under_an_unpublished_page_is_refused_when_it_takes_someones_new_subpage_offline()
    {
        var live = Put(State(published: "old"));
        var draft = Put(State());
        var page = Put(State(published: "page", parent: live));
        var moved = Changed(page, State(published: "page", parent: draft), State(published: "page", parent: live), RewindWhat.Moved);
        Put(State(published: "theirs", parent: page), "Anna", publishedAt: Later, created: Later);

        var (status, skipped) = await Both(moved);

        Assert.That((status, skipped?.By), Is.EqualTo((RewindBlock.HoldsOthersItems, "Anna")));
    }

    [Test]
    public async Task Permission_refused_where_the_page_ends_up_takes_the_undo_back()
    {
        var folder = Put(State());
        var page = Put(State("new", parent: null));
        var change = Changed(page, State(parent: folder), State("new"), RewindWhat.Moved);
        _permissions.DeniedAfterPlacing.Add(page);

        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Skipped.Single().Block, Is.EqualTo(RewindBlock.NoPermission));
            Assert.That(result.Undone.Concat(result.Failed), Is.Empty);
            Assert.That(Stored(change).ParentKey, Is.Null);
            Assert.That(Entry(change).UndoneAt, Is.Null);
        });
    }

    [Test]
    public async Task One_unreadable_item_doesnt_stop_the_others()
    {
        var broken = Edited();
        var fine = Edited();
        _content.Unreadable.Add(broken.ItemKey);

        var status = await Status();
        RewindUndoResult result = (await Undo())!;

        Assert.Multiple(() =>
        {
            Assert.That(status[broken.Id].Error, Is.EqualTo("The item could not be read (InvalidOperationException)."));
            Assert.That(status[fine.Id].Block, Is.EqualTo(RewindBlock.None));
            Assert.That(result.Failed.Single().ChangeId, Is.EqualTo(broken.Id));
            Assert.That(result.Failed.Single().Error, Is.EqualTo("The item could not be read (InvalidOperationException)."));
            Assert.That(Ids(result.Undone), Is.EqualTo(new[] { fine.Id }));
        });
    }

    [Test]
    public async Task A_change_that_isnt_in_the_session_fails_with_a_text()
    {
        var change = Edited();
        var unknown = change with { Id = Guid.NewGuid() };

        RewindUndoResult result = (await Undo(change, unknown))!;

        Assert.Multiple(() =>
        {
            Assert.That(Ids(result.Undone), Is.EqualTo(new[] { change.Id }));
            Assert.That(result.Failed.Single().ChangeId, Is.EqualTo(unknown.Id));
            Assert.That(result.Failed.Single().Error, Is.Not.Empty);
        });
    }

    [Test]
    public async Task The_status_says_what_the_undo_then_does_for_a_tree_of_changes()
    {
        var expected = new Dictionary<Guid, RewindBlock>();
        void Expect(RewindChange change, RewindBlock block = RewindBlock.None) => expected[change.Id] = block;

        // Created, with a created page below; published.
        var made = Put(State(published: "made"), publishedAt: Now);
        Expect(Changed(made, null, State(published: "made")));
        var madeBelow = Put(State(parent: made));
        Expect(Changed(madeBelow, null, State(parent: made)));

        // Published by the session, with a person's new subpage; and one with only an old subpage.
        var (section, sectionPublished) = PublishedByTheSession();
        Put(State(published: "theirs", parent: section), "Anna", publishedAt: Later, created: Later);
        Expect(sectionPublished, RewindBlock.HoldsOthersItems);
        var (quiet, quietPublished) = PublishedByTheSession();
        Put(State(published: "old", parent: quiet), "Anna");
        Expect(quietPublished);

        // Moved between folders, one of which the session then trashed with a page in it.
        var from = Put(State(parent: Bin, trashed: true));
        var inside = Put(State(parent: from, trashed: true));
        Expect(Changed(from, State(published: "from"), State(published: "from", parent: Bin, trashed: true), RewindWhat.Trashed));
        var to = Put(State(published: "to"));
        var moved = Put(State(parent: to));
        Expect(Changed(moved, State(parent: from), State(parent: to), RewindWhat.Moved));
        Expect(Changed(inside, State(parent: from), State(parent: from, trashed: true), RewindWhat.Edited));

        // Taken out of the bin, with an edit below it; and one with a person's page added.
        var back = Put(State());
        Expect(Changed(back, State(parent: Bin, trashed: true), State(), RewindWhat.Moved));
        var came = Put(State("typo", parent: back), updated: Now);
        Expect(Changed(came, State(parent: back, updated: default(DateTime)), State("typo", parent: back)));
        var other = Put(State());
        Expect(Changed(other, State(parent: Bin, trashed: true), State(), RewindWhat.Moved), RewindBlock.HoldsOthersItems);
        Put(State(parent: other), "Anna", updated: Later, created: Later);

        // Edited by a person afterwards.
        var edited = Edited();
        SomebodyEdits(edited);
        Expect(edited, RewindBlock.EditedSince);

        var status = await Status();
        RewindUndoResult result = (await Undo())!;

        var done = result.Undone.ToDictionary(o => o.ChangeId, _ => RewindBlock.None);
        foreach (RewindOutcome skipped in result.Skipped)
        {
            done[skipped.ChangeId] = skipped.Block;
        }

        Assert.Multiple(() =>
        {
            Assert.That(result.Failed, Is.Empty);
            Assert.That(status.ToDictionary(s => s.Key, s => s.Value.Block), Is.EquivalentTo(expected));
            Assert.That(done, Is.EquivalentTo(expected));
        });
    }
}

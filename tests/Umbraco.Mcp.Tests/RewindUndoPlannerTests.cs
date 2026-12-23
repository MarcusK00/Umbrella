using NUnit.Framework;
using Umbraco.Cms.Core;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public class RewindUndoPlannerTests
{
    private static readonly DateTime At = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Parent = Guid.NewGuid();

    private static RewindState State(
        string name = "Page",
        string draft = "old",
        string? published = null,
        Guid? parent = null,
        bool trashed = false,
        params string[] cultures) =>
        new(
            name,
            cultures.ToDictionary(culture => culture, _ => name),
            published is not null,
            published is not null ? name : null,
            published is not null ? cultures.ToDictionary(culture => culture, _ => name) : new Dictionary<string, string>(),
            published is not null && published != draft,
            null,
            parent,
            trashed,
            [new RewindValue("title", null, null, "string", draft, published)]);

    private static RewindCurrent Current(RewindState state, int level = 1) => new(state, state.Name!, 1, "MCP API User", level);

    // A change that left the item as "current", from "before".
    private static RewindChange Change(
        RewindState? current,
        RewindState? before,
        RewindWhat what = RewindWhat.Edited,
        RewindItemType type = RewindItemType.Document,
        Guid? key = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), type, key ?? Guid.NewGuid(), "Page", what, null, before?.ToJson(), false,
            current?.Fingerprint(), At, At, null, null);

    private static RewindBlock Check(RewindChange change, RewindState? current, bool holds = false, bool parent = true) =>
        RewindUndoPlanner.Check(change, current is null ? null : Current(current), holds, parent);

    [Test]
    public void An_item_as_the_session_left_it_can_be_undone() =>
        Assert.That(Check(Change(State(draft: "new"), State()), State(draft: "new")), Is.EqualTo(RewindBlock.None));

    [Test]
    public void A_draft_edit_on_a_published_page_can_be_undone()
    {
        var before = State(published: "old");
        var after = State(draft: "new", published: "old");

        Assert.That(Check(Change(after, before), after), Is.EqualTo(RewindBlock.None));
    }

    [Test]
    public void Every_block_comes_from_its_own_situation()
    {
        var after = State(draft: "new");
        var change = Change(after, State());

        Assert.Multiple(() =>
        {
            Assert.That(Check(change with { UndoneAt = At, UndoneBy = "Anna" }, after), Is.EqualTo(RewindBlock.AlreadyUndone));
            Assert.That(Check(change with { ItemType = RewindItemType.DocumentType }, after), Is.EqualTo(RewindBlock.NotSupported));
            Assert.That(Check(change with { Snapshot = null }, after), Is.EqualTo(RewindBlock.NotSupported), "nothing to restore");
            Assert.That(Check(change with { Snapshot = "not json" }, after), Is.EqualTo(RewindBlock.NotSupported), "unreadable");
            Assert.That(
                Check(change with { What = RewindWhat.Edited | RewindWhat.Deleted, Snapshot = null }, after),
                Is.EqualTo(RewindBlock.Deleted));
            Assert.That(Check(change, null), Is.EqualTo(RewindBlock.Deleted), "the item is gone");
            Assert.That(Check(change with { TooLarge = true, Snapshot = null }, after), Is.EqualTo(RewindBlock.TooLarge));
            Assert.That(Check(change, after, holds: true), Is.EqualTo(RewindBlock.HoldsOthersItems));
            Assert.That(Check(change with { EditedInBetweenBy = "Anna" }, after), Is.EqualTo(RewindBlock.EditedInBetween));
            Assert.That(Check(change, State(draft: "Anna's")), Is.EqualTo(RewindBlock.EditedSince));
            Assert.That(Check(change, after, parent: false), Is.EqualTo(RewindBlock.ParentGone));
        });
    }

    [Test]
    public void The_first_block_that_applies_is_given()
    {
        var change = Change(State(draft: "new"), State()) with { EditedInBetweenBy = "Anna" };
        var edited = State(draft: "Anna's");

        Assert.Multiple(() =>
        {
            Assert.That(Check(change, edited, parent: false), Is.EqualTo(RewindBlock.EditedInBetween));
            Assert.That(Check(change, edited, holds: true, parent: false), Is.EqualTo(RewindBlock.HoldsOthersItems));
            Assert.That(Check(change with { TooLarge = true, Snapshot = null }, edited, holds: true), Is.EqualTo(RewindBlock.TooLarge));
            Assert.That(
                Check(change with { EditedInBetweenBy = null }, edited, parent: false),
                Is.EqualTo(RewindBlock.EditedSince));
        });
    }

    [Test]
    public void Only_others_edits_can_be_forced([Values] RewindBlock block) =>
        Assert.That(
            RewindUndoPlanner.CanForce(block),
            Is.EqualTo(block is RewindBlock.EditedSince or RewindBlock.EditedInBetween));

    [Test]
    public void An_edit_of_a_media_item_cannot_be_undone_but_where_it_is_can()
    {
        var after = State(trashed: true, parent: Constants.System.RecycleBinMediaKey);

        Assert.Multiple(() =>
        {
            Assert.That(
                Check(Change(State(), State(), RewindWhat.Edited, RewindItemType.Media), State()),
                Is.EqualTo(RewindBlock.NotSupported));
            Assert.That(
                Check(Change(after, State(), RewindWhat.Edited | RewindWhat.Trashed, RewindItemType.Media), after),
                Is.EqualTo(RewindBlock.None));
        });
    }

    [Test]
    public void A_created_item_that_is_in_the_bin_already_needs_nothing()
    {
        var change = Change(State(), null, RewindWhat.Created) with { EditedInBetweenBy = "Anna" };

        Assert.That(
            Check(change, State(draft: "changed", trashed: true, parent: Constants.System.RecycleBinContentKey)),
            Is.EqualTo(RewindBlock.None));
    }

    [Test]
    public void Moves_and_trashed_items_come_first_parents_before_children_and_created_items_last()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), p = Guid.NewGuid(), c = Guid.NewGuid(), e = Guid.NewGuid();
        var bin = Constants.System.RecycleBinContentKey;
        var changes = new[]
        {
            Change(State(), null, RewindWhat.Created, key: a),
            Change(State(parent: a), State(), RewindWhat.Moved, key: b),
            Change(State(parent: bin, trashed: true), State(parent: p), RewindWhat.Trashed, key: c),
            Change(State(parent: bin, trashed: true), State(), RewindWhat.Trashed, key: p),
            Change(State(draft: "new"), State(), RewindWhat.Edited, key: e),
        };
        var current = new Dictionary<Guid, RewindCurrent>
        {
            [a] = Current(State()),
            [b] = Current(State(parent: a), level: 2),
            [c] = Current(State(parent: bin, trashed: true)),
            [p] = Current(State(parent: bin, trashed: true)),
            [e] = Current(State(draft: "new")),
        };

        List<Guid> order = RewindUndoPlanner.Order(changes, current).Select(change => change.ItemKey).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(order.IndexOf(p), Is.LessThan(order.IndexOf(c)));
            Assert.That(new[] { order.IndexOf(p), order.IndexOf(c), order.IndexOf(b) }, Is.All.LessThan(order.IndexOf(e)));
            Assert.That(order.IndexOf(a), Is.EqualTo(4));
        });
    }

    [Test]
    public void What_goes_back_into_the_bin_comes_last_the_deepest_first_and_then_what_stays_in_it()
    {
        Guid page = Guid.NewGuid(), moved = Guid.NewGuid(), stays = Guid.NewGuid(), made = Guid.NewGuid();
        var bin = Constants.System.RecycleBinContentKey;
        var changes = new[]
        {
            Change(State(parent: page, trashed: true), State(parent: page, trashed: true), RewindWhat.Edited, key: stays),
            Change(State(), State(parent: bin, trashed: true), RewindWhat.Moved, key: page),
            Change(State(parent: page), State(parent: bin, trashed: true), RewindWhat.Moved, key: moved),
            Change(State(parent: page), null, RewindWhat.Created, key: made),
        };
        var current = new Dictionary<Guid, RewindCurrent>
        {
            [page] = Current(State()),
            [moved] = Current(State(parent: page), level: 2),
            [stays] = Current(State(parent: page), level: 2),
            [made] = Current(State(parent: page), level: 2),
        };

        Assert.That(
            RewindUndoPlanner.Order(changes, current).Select(change => change.ItemKey),
            Is.EqualTo(new[] { made, moved, page, stays }));
    }

    [Test]
    public void Created_parents_come_before_their_created_children()
    {
        Guid parent = Guid.NewGuid(), child = Guid.NewGuid();
        var changes = new[]
        {
            Change(State(parent: parent), null, RewindWhat.Created, key: child),
            Change(State(), null, RewindWhat.Created, key: parent),
        };
        var current = new Dictionary<Guid, RewindCurrent>
        {
            [parent] = Current(State()),
            [child] = Current(State(parent: parent), level: 2),
        };

        Assert.That(
            RewindUndoPlanner.Order(changes, current).Select(change => change.ItemKey),
            Is.EqualTo(new[] { parent, child }));
    }

    [Test]
    public void Undo_says_what_it_puts_on_or_takes_off_the_site()
    {
        var bin = Constants.System.RecycleBinContentKey;
        RewindLive Live(RewindState? target, RewindState current) => RewindUndoPlanner.Live(target, Current(current));

        Assert.Multiple(() =>
        {
            Assert.That(Live(State(published: "old"), State()), Is.EqualTo(RewindLive.GoesLive));
            Assert.That(
                Live(State(published: "old"), State(published: "old", trashed: true, parent: bin)),
                Is.EqualTo(RewindLive.GoesLive),
                "restored from the bin");
            Assert.That(Live(null, State(published: "new")), Is.EqualTo(RewindLive.GoesOffline), "a created page");
            Assert.That(Live(State(), State(published: "new")), Is.EqualTo(RewindLive.GoesOffline));
            Assert.That(
                Live(State(published: "old"), State(draft: "new", published: "old")),
                Is.EqualTo(RewindLive.None),
                "a draft edit");
            Assert.That(
                Live(State(published: "old", cultures: ["en-US"]), State(published: "old", cultures: ["en-US", "da-DK"])),
                Is.EqualTo(RewindLive.GoesOffline),
                "one language");
        });
    }

    private static IReadOnlyList<string> Missing(RewindState target, RewindState after, params string[] skipped) =>
        RewindUndoPlanner.NotRestored(target, after, skipped.ToHashSet(), new HashSet<string>());

    [Test]
    public void A_restored_item_is_checked_against_the_snapshot() => Assert.Multiple(() =>
    {
        var target = State(published: "old", parent: Parent);

        Assert.That(Missing(target, target), Is.Empty);
        Assert.That(Missing(target, target with { Name = "Page (1)", PublishedName = "Page (1)" }), Is.Empty, "a taken name");
        Assert.That(Missing(target, target with { Name = "Other" }), Has.Count.EqualTo(1));
        Assert.That(Missing(target, State(draft: "new", published: "old", parent: Parent)), Has.Count.EqualTo(1));
        Assert.That(Missing(target, State(published: "new", draft: "old", parent: Parent)), Has.Count.EqualTo(1));
        Assert.That(Missing(target, State(parent: Parent)), Has.Count.EqualTo(1), "not published");
        Assert.That(Missing(target, State(published: "old")), Has.Count.EqualTo(1), "another place");
        Assert.That(Missing(target, target with { TemplateId = 7 }), Has.Count.EqualTo(1));
        Assert.That(Missing(target, State(draft: "new", published: "new", parent: Parent), "title"), Is.Empty, "skipped");
    });

    [Test]
    public void What_was_published_is_not_checked_for_an_item_that_goes_to_the_bin()
    {
        var bin = Constants.System.RecycleBinContentKey;

        Assert.That(Missing(State(published: "old", trashed: true, parent: bin), State(trashed: true, parent: bin)), Is.Empty);
    }

    [Test]
    public void The_properties_that_stayed_changed_are_named() => Assert.Multiple(() =>
    {
        Assert.That(RewindUndoPlanner.ChangedProperties(State(), State(parent: Parent)), Is.Empty);
        Assert.That(
            RewindUndoPlanner.ChangedProperties(State(), State(name: "Renamed", draft: "new")),
            Is.EqualTo(new[] { "name", "title" }));
    });
}

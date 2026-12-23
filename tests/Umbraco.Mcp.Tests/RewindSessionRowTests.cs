using NUnit.Framework;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public class RewindSessionRowTests
{
    private static readonly DateTime Start = new(2026, 12, 23, 9, 30, 0, DateTimeKind.Utc);

    private static RewindSession Session(string? client = null, int minutes = 0) => new(
        Guid.NewGuid(), Guid.NewGuid(), null, client, Start, Start.AddMinutes(minutes), Closed: false, Incomplete: false);

    private static RewindRowChange Change(
        string name,
        Guid? key = null,
        RewindItemType type = RewindItemType.Document,
        RewindWhat what = RewindWhat.Edited,
        bool undone = false) => new(type, key ?? Guid.NewGuid(), name, what, undone);

    [Test]
    public void An_item_is_counted_and_named_once()
    {
        var home = Guid.NewGuid();

        RewindSessionRow row = RewindSessionRow.Of(
            Session(),
            [Change("Home", home), Change("Home", home), Change("Home", home, RewindItemType.Media), Change("News")]);

        Assert.That((row.Changes, row.Items), Is.EqualTo((4, 3)));
        Assert.That(row.Names, Is.EqualTo(new[] { "Home", "Home", "News" }));
    }

    [Test]
    public void No_changes_give_no_names()
    {
        RewindSession session = Session();

        RewindSessionRow row = RewindSessionRow.Of(session, []);

        Assert.That((row.Session, row.Changes, row.Items, row.Undone), Is.EqualTo((session, 0, 0, 0)));
        Assert.That(row.Kinds, Is.EqualTo(new RewindKinds(0, 0, 0, 0)));
        Assert.That(row.Names, Is.Empty);
    }

    [Test]
    public void A_change_counts_in_each_kind_it_is_of()
    {
        RewindSessionRow row = RewindSessionRow.Of(
            Session(),
            [
                Change("A", what: RewindWhat.Created | RewindWhat.Published),
                Change("B", what: RewindWhat.Edited | RewindWhat.Moved | RewindWhat.Trashed, undone: true),
                Change("C", what: RewindWhat.Deleted, undone: true),
                Change("D", what: RewindWhat.Unpublished),
                Change("E", what: RewindWhat.Published | RewindWhat.Unpublished),
            ]);

        Assert.That((row.Kinds, row.Undone), Is.EqualTo((new RewindKinds(1, 1, 3, 2), 2)));
    }

    [TestCase(RewindKind.Created, RewindWhat.Created)]
    [TestCase(RewindKind.Edited, RewindWhat.Edited)]
    [TestCase(RewindKind.Published, RewindWhat.Published | RewindWhat.Unpublished)]
    [TestCase(RewindKind.Moved, RewindWhat.Moved | RewindWhat.Trashed | RewindWhat.Deleted)]
    public void A_kind_stands_for_what_a_change_did(RewindKind kind, RewindWhat flags) =>
        Assert.That(RewindKinds.Flags(kind), Is.EqualTo(flags));

    [TestCase("Home", "%Home%")]
    [TestCase("50% off", @"%50\% off%")]
    [TestCase("a_b", @"%a\_b%")]
    [TestCase("[draft]", @"%\[draft]%")]
    [TestCase(@"back\slash", @"%back\\slash%")]
    public void Wildcards_in_a_search_are_taken_literally(string search, string pattern) =>
        Assert.That(RewindSearch.Pattern(search), Is.EqualTo(pattern));

    [Test]
    public void The_summary_counts_sessions_changes_kinds_and_hours()
    {
        RewindSession first = Session("Cursor");
        RewindSession second = Session("Claude Code", minutes: 90);
        RewindSession third = Session("Cursor", minutes: 30);
        RewindSession unnamed = Session(minutes: 10);

        RewindSummary summary = RewindSummary.Of(
            [first, second, third, unnamed],
            [
                new(first.Id, RewindWhat.Created, Start),
                new(first.Id, RewindWhat.Edited, Start.AddMinutes(20)),
                new(second.Id, RewindWhat.Edited | RewindWhat.Published, Start.AddMinutes(25)),
                new(first.Id, RewindWhat.Trashed, Start.AddMinutes(40)),
            ]);

        Assert.That((summary.Sessions, summary.Changes, summary.Latest), Is.EqualTo((4, 4, second)));
        Assert.That(summary.Kinds, Is.EqualTo(new RewindKinds(1, 2, 1, 1)));
        Assert.That(summary.UserKeys, Is.EquivalentTo(new[] { first, second, third, unnamed }.Select(s => s.UserKey)));
        // 09:30, 09:50 and 09:55 are in one hour, 10:10 in the next; the first session is the same number in both.
        Assert.That(summary.Hours.Select(hour => (hour.Hour.Hour, hour.Changes)), Is.EqualTo(new[] { (9, 3), (10, 1) }));
        Assert.That(summary.Hours[0].Sessions, Has.Count.EqualTo(2));
        Assert.That(summary.Hours[0].Sessions, Has.Member(summary.Hours[1].Sessions.Single()));
        Assert.That(summary.Hours.Select(hour => hour.Hour.Kind), Is.All.EqualTo(DateTimeKind.Utc));
    }

    [Test]
    public void Nothing_stored_sums_up_to_nothing()
    {
        RewindSummary summary = RewindSummary.Of([], []);

        Assert.That((summary.Sessions, summary.Changes, summary.Latest), Is.EqualTo((0, 0, (RewindSession?)null)));
        Assert.That(summary.Hours, Is.Empty);
        Assert.That(summary.UserKeys, Is.Empty);
    }
}

using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public class RewindViewTests
{
    private const RewindItemType Document = RewindItemType.Document;

    private FakeRewindContentAccess _content = null!;

    [SetUp]
    public void SetUp() => _content = new FakeRewindContentAccess();

    private static RewindState State(Guid? parent = null, string title = "a") =>
        new(
            "Page",
            new Dictionary<string, string>(),
            true,
            "Page",
            new Dictionary<string, string>(),
            false,
            null,
            parent,
            false,
            [new RewindValue("title", null, null, "string", title, title)],
            PublishedTemplateId: 3);

    private Guid Put(Guid? parent = null)
    {
        Guid key = Guid.NewGuid();
        _content.Items[(Document, key)] = new RewindCurrent(State(parent), "Page", 1, "Anna", 1);
        return key;
    }

    private RewindView View(params Guid[] whole) =>
        new(_content, NullLogger.Instance, whole.Select(key => (Document, key)));

    [Test]
    public void An_item_is_read_from_storage_once()
    {
        Guid item = Put(), missing = Guid.NewGuid();
        var view = new RewindView(_content, NullLogger.Instance);

        view.Read(Document, [item, missing]);
        var again = view.Read(Document, [item, missing]);

        Assert.That(again.Keys, Is.EqualTo(new[] { item }));
        Assert.That(view.Get(Document, missing), Is.Null);
        Assert.That(_content.ReadKeys.Select(read => read.Key), Is.EquivalentTo(new[] { item, missing }));
    }

    [Test]
    public void An_item_that_cant_be_read_is_not_tried_again()
    {
        Guid broken = Put();
        _content.Unreadable.Add(broken);
        var view = new RewindView(_content, NullLogger.Instance);

        view.Get(Document, broken);
        var reads = _content.Reads;

        Assert.That(view.Get(Document, broken), Is.Null);
        Assert.That(_content.Reads, Is.EqualTo(reads));
        Assert.That(view.Errors, Has.Count.EqualTo(1));
    }

    [Test]
    public void Descendants_and_parents_are_asked_for_once()
    {
        Guid parent = Put();
        Put(parent);
        var view = new RewindView(_content, NullLogger.Instance);

        Assert.That(view.Descendants(Document, parent), Has.Count.EqualTo(1));
        Assert.That(view.Descendants(Document, parent), Has.Count.EqualTo(1));
        Assert.That(view.ParentAvailable(Document, parent) && view.ParentAvailable(Document, parent), Is.True);
        Assert.That(view.ParentAvailable(Document, null) && view.ParentAvailable(Document, null), Is.True);

        Assert.That(_content.DescendantReads, Is.EqualTo(new[] { parent }));
        Assert.That(_content.ParentChecks, Is.EqualTo(new Guid?[] { parent, null }));
    }

    [Test]
    public void What_a_step_would_leave_wins_over_what_was_read()
    {
        Guid item = Put();
        var view = new RewindView(_content, NullLogger.Instance);
        RewindCurrent read = view.Get(Document, item)!;

        view.Set(Document, item, read with { WriterName = "Later" });

        Assert.That(view.Get(Document, item)!.WriterName, Is.EqualTo("Later"));
    }

    [Test]
    public void A_view_answers_nothing_once_something_is_about_to_be_written()
    {
        Guid item = Put();
        var view = new RewindView(_content, NullLogger.Instance);
        view.Get(Document, item);

        view.Retire();

        Assert.Multiple(() =>
        {
            Assert.That(() => view.Get(Document, item), Throws.InvalidOperationException);
            Assert.That(() => view.Descendants(Document, item), Throws.InvalidOperationException);
            Assert.That(() => view.ParentAvailable(Document, null), Throws.InvalidOperationException);
        });
    }

    [Test]
    public void Only_the_items_that_are_compared_are_read_with_their_published_template()
    {
        Guid entry = Put(), below = Put(entry);
        RewindView view = View(entry);

        var read = view.Read(Document, [entry, below]);

        Assert.That(read[entry].State.PublishedTemplateId, Is.EqualTo(3));
        Assert.That(_content.ReadKeys, Is.EquivalentTo(new[] { (entry, true), (below, false) }));
    }
}

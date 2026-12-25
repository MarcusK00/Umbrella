using NUnit.Framework;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Strings;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

[TestFixture]
public class RewindStoredTests
{
    private static readonly IShortStringHelper Strings = new DefaultShortStringHelper(new DefaultShortStringHelperConfig());

    private static readonly DateTime Saved = new(2026, 12, 23, 13, 0, 0, DateTimeKind.Utc);

    private static Content Loaded()
    {
        var content = new Content("Home", -1, new ContentType(Strings, -1) { Alias = "page" })
        {
            WriterId = 2,
            UpdateDate = Saved,
            SortOrder = 3,
        };
        content.ResetDirtyProperties(false);

        return content;
    }

    // As Umbraco's repositories end a write: the item is stamped, and what was changed is remembered.
    private static void Store(Content content)
    {
        content.UpdateDate = content.UpdateDate.AddSeconds(1);
        content.ResetDirtyProperties();
    }

    [Test]
    public void An_item_that_is_announced_and_left_alone_was_not_stored()
    {
        var content = Loaded();
        var stored = RewindStored.Check(content);

        content.WriterId = 1;

        Assert.That(stored(), Is.False);
    }

    [Test]
    public void A_save_without_changes_that_is_stamped_was_stored()
    {
        var content = Loaded();
        var stored = RewindStored.Check(content);

        Store(content);

        Assert.That(stored(), Is.True);
    }

    [TestCase(1, TestName = "A_content_sort_is_not_recorded")]
    [TestCase(2, TestName = "A_media_sort_which_leaves_the_writer_is_not_recorded")]
    public void A_sort_is_not_recorded(int writerAfter)
    {
        var content = Loaded();
        var stored = RewindStored.Check(content);

        content.SortOrder = 0;
        content.WriterId = writerAfter;
        Store(content);

        Assert.That(stored(), Is.False);
    }

    [Test]
    public void A_change_stays_recorded_when_the_item_is_then_sorted()
    {
        var content = Loaded();
        content.Name = "About";
        var first = RewindStored.Check(content);
        Store(content);

        var second = RewindStored.Check(content);
        content.SortOrder = 0;
        Store(content);

        Assert.That(first() || second(), Is.True);
    }

    [Test]
    public void A_date_the_caller_set_says_nothing_so_the_item_counts_as_stored()
    {
        var content = Loaded();
        content.UpdateDate = Saved.AddDays(-1);
        var stored = RewindStored.Check(content);

        Assert.That(stored(), Is.True);
    }
}

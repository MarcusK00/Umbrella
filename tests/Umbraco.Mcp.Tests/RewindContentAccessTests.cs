using NUnit.Framework;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public class RewindContentAccessTests
{
    private static Attempt<Guid> NoLookup(int id, UmbracoObjectTypes type) =>
        throw new InvalidOperationException($"Nothing to look up for {id}.");

    [Test]
    public void An_item_directly_in_the_bin_has_the_bins_key_as_parent() => Assert.Multiple(() =>
    {
        Assert.That(
            RewindContentAccess.ParentKey(RewindItemType.Document, Constants.System.RecycleBinContent, NoLookup),
            Is.EqualTo(Constants.System.RecycleBinContentKey));
        Assert.That(
            RewindContentAccess.ParentKey(RewindItemType.Element, Constants.System.RecycleBinElement, NoLookup),
            Is.EqualTo(Constants.System.RecycleBinElementKey));
        Assert.That(
            RewindContentAccess.ParentKey(RewindItemType.Media, Constants.System.RecycleBinMedia, NoLookup),
            Is.EqualTo(Constants.System.RecycleBinMediaKey));
    });

    [Test]
    public void The_root_is_no_parent([Values(RewindItemType.Document, RewindItemType.Element, RewindItemType.Media)] RewindItemType type) =>
        Assert.That(RewindContentAccess.ParentKey(type, Constants.System.Root, NoLookup), Is.Null);

    [TestCase(RewindItemType.Document, UmbracoObjectTypes.Document)]
    [TestCase(RewindItemType.Element, UmbracoObjectTypes.ElementContainer)]
    [TestCase(RewindItemType.Media, UmbracoObjectTypes.Media)]
    public void A_parent_is_looked_up_as_what_holds_the_item(RewindItemType type, UmbracoObjectTypes parent)
    {
        var key = Guid.NewGuid();

        Guid? found = RewindContentAccess.ParentKey(
            type,
            1234,
            (id, objectType) => id == 1234 && objectType == parent ? Attempt<Guid>.Succeed(key) : Attempt<Guid>.Fail());

        Assert.That(found, Is.EqualTo(key));
    }

    [Test]
    public void A_parent_that_is_not_found_does_not_read_as_the_root() =>
        Assert.Throws<InvalidOperationException>(
            () => RewindContentAccess.ParentKey(RewindItemType.Document, 1234, (_, _) => Attempt<Guid>.Fail()));
}

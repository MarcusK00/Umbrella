using System.Reflection;
using NUnit.Framework;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Strings;
using Umbraco.Mcp.PointAndAsk;

namespace Umbraco.Mcp.Tests;

[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class AskOwnerFinderTests
{
    private static readonly Guid Block = Guid.Parse("6f1c3b0e-8a2d-4e57-9b14-2c7d5a9e0f31");
    private static readonly IShortStringHelper Strings = new DefaultShortStringHelper(new DefaultShortStringHelperConfig());

    private readonly Content _root = Page(1);
    private readonly Content _parent = Page(2);
    private readonly Content _page = Page(3);

    [Test]
    public void Finds_a_block_on_the_page()
    {
        _page.SetValue("main", BlockList(Block));

        Assert.That(Find(), Is.EqualTo((_page.Key, "main")));
    }

    [Test]
    public void Finds_a_footer_block_on_an_ancestor()
    {
        _root.SetValue("footer", BlockList(Block));

        Assert.That(Find(), Is.EqualTo((_root.Key, "footer")));
    }

    [Test]
    public void Prefers_the_page_over_an_ancestor_and_the_nearest_ancestor_over_the_root()
    {
        _root.SetValue("main", BlockList(Block));
        _parent.SetValue("main", BlockList(Block));
        Assert.That(Find()?.DocumentKey, Is.EqualTo(_parent.Key));

        _page.SetValue("main", BlockList(Block));
        Assert.That(Find()?.DocumentKey, Is.EqualTo(_page.Key));
    }

    [Test]
    public void Finds_a_block_inside_another_block()
    {
        string inner = BlockList(Block).Replace("\"", "\\\"");
        _page.SetValue("main", $$"""{"contentData":[{"key":"{{Guid.NewGuid()}}","values":[{"value":"{{inner}}"}]}]}""");

        Assert.That(Find(), Is.EqualTo((_page.Key, "main")));
    }

    [Test]
    public void Finds_a_block_in_a_property_that_varies_by_language()
    {
        _page.SetValue("translated", BlockList(Guid.NewGuid()), "en-US");
        _page.SetValue("translated", BlockList(Block).ToUpperInvariant(), "da-DK");

        Assert.That(Find(), Is.EqualTo((_page.Key, "translated")));
    }

    [Test]
    public void Returns_null_for_an_unknown_block_or_page()
    {
        _page.SetValue("main", BlockList(Guid.NewGuid()));

        Assert.That(Find(), Is.Null);
        Assert.That(new AskOwnerFinder(Service()).Find(Block, Guid.NewGuid()), Is.Null);
    }

    private (Guid DocumentKey, string PropertyAlias)? Find() => new AskOwnerFinder(Service()).Find(Block, _page.Key);

    // The ancestors come from the root down, the wrong way round for the finder.
    private IContentService Service() => FakeContent.Of(_page, [_root, _parent]);

    private static string BlockList(Guid key) => $$"""{"contentData":[{"key":"{{key}}"}]}""";

    private static Content Page(int level)
    {
        var type = new ContentType(Strings, -1) { Alias = "page", Variations = ContentVariation.Culture };
        type.AddPropertyType(Property("main", ContentVariation.Nothing));
        type.AddPropertyType(Property("footer", ContentVariation.Nothing));
        type.AddPropertyType(Property("translated", ContentVariation.Culture));
        return new Content("Page", -1, type) { Key = Guid.NewGuid(), Level = level };
    }

    private static PropertyType Property(string alias, ContentVariation variations) =>
        new(Strings, "Umbraco.BlockList", ValueStorageType.Ntext, alias) { Variations = variations };
}

/// <summary>An IContentService that knows one page and its ancestors.</summary>
internal class FakeContent : DispatchProxy
{
    private IContent _page = null!;
    private IContent[] _ancestors = [];

    public static IContentService Of(IContent page, IContent[] ancestors)
    {
        IContentService service = Create<IContentService, FakeContent>();
        ((FakeContent)(object)service)._page = page;
        ((FakeContent)(object)service)._ancestors = ancestors;
        return service;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => (targetMethod!.Name, args![0]) switch
    {
        ("GetById", Guid key) => key == _page.Key ? _page : null,
        ("GetAncestors", IContent) => _ancestors,
        _ => throw new NotSupportedException($"FakeContent has no answer for {targetMethod.Name}."),
    };
}

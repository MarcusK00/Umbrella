using NUnit.Framework;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Strings;
using Umbraco.Extensions;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

/// <summary>What the restorer puts on a real content model, and what it leaves out.</summary>
[TestFixture]
public class RewindRestorerTests
{
    private const string En = "en-US";
    private const string Da = "da-DK";

    private static readonly IShortStringHelper Strings = new DefaultShortStringHelper(new DefaultShortStringHelperConfig());

    private static readonly HashSet<string> Installed = new(StringComparer.OrdinalIgnoreCase) { En, Da };

    private static Content Item(ContentVariation variation, params (string Alias, ValueStorageType Storage, ContentVariation Varies)[] properties)
    {
        var type = new ContentType(Strings, -1) { Alias = "page", Variations = variation };
        foreach (var (alias, storage, varies) in properties)
        {
            type.AddPropertyType(new PropertyType(Strings, "editor", storage, alias) { Variations = varies });
        }

        return new Content("Home", -1, type);
    }

    private static Content Text(params string[] aliases) => Item(
        ContentVariation.Nothing,
        aliases.Select(a => (a, ValueStorageType.Nvarchar, ContentVariation.Nothing)).ToArray());

    private static RewindState State(params RewindValue[] values) =>
        new("Home", new Dictionary<string, string>(), false, null, new Dictionary<string, string>(), false, null, null, false, values);

    private static RewindValue Value(string alias, string? draft, string? published = null, string? culture = null, string kind = "string") =>
        new(alias, culture, null, kind, draft, published);

    private static RewindRestorer.Skip Skip(IContentBase item, RewindState target, params int[] templates) =>
        RewindRestorer.Unwritable(item, target, Installed, templates.Contains);

    [Test]
    public void What_the_type_or_the_site_no_longer_has_is_skipped()
    {
        var item = Item(
            ContentVariation.Culture,
            ("kept", ValueStorageType.Nvarchar, ContentVariation.Nothing),
            ("nowNumber", ValueStorageType.Integer, ContentVariation.Nothing),
            ("nowShared", ValueStorageType.Nvarchar, ContentVariation.Nothing));
        var target = State(
            Value("kept", "a"),
            Value("removed", "b"),
            Value("nowNumber", "c"),
            Value("nowShared", "d", culture: En),
            Value("kept", "e", culture: "fr-FR")) with
        {
            CultureNames = new Dictionary<string, string> { [En] = "Home", ["sv-SE"] = "Hem" },
            TemplateId = 7,
            PublishedTemplateId = 8,
        };

        var skip = Skip(item, target, 7);

        Assert.Multiple(() =>
        {
            Assert.That(skip.Aliases, Is.EquivalentTo(new[] { "removed", "nowNumber", "nowShared" }));
            Assert.That(skip.Cultures, Is.EquivalentTo(new[] { "fr-FR", "sv-SE" }));
            Assert.That((skip.Template, skip.PublishedTemplate), Is.EqualTo((false, true)));
            Assert.That(skip.Names, Is.EqualTo(new[] { "nowNumber", "nowShared", "removed", "language fr-FR", "language sv-SE", "template" }));
        });
    }

    [Test]
    public void The_draft_is_written_and_what_was_filled_in_since_is_emptied()
    {
        var item = Item(
            ContentVariation.Nothing,
            ("text", ValueStorageType.Nvarchar, ContentVariation.Nothing),
            ("number", ValueStorageType.Integer, ContentVariation.Nothing),
            ("since", ValueStorageType.Nvarchar, ContentVariation.Nothing));
        item.SetValue("text", "new");
        item.SetValue("since", "added later");
        item.TemplateId = 2;
        var target = State(Value("text", "old"), Value("number", "42", kind: "int")) with { Name = "Old name", TemplateId = 1 };

        RewindRestorer.Write(item, target, Skip(item, target, 1), published: false);

        Assert.Multiple(() =>
        {
            Assert.That(item.Name, Is.EqualTo("Old name"));
            Assert.That(item.GetValue("text"), Is.EqualTo("old"));
            Assert.That(item.GetValue("number"), Is.EqualTo(42));
            Assert.That(item.GetValue("since"), Is.Null);
            Assert.That(item.TemplateId, Is.EqualTo(1));
        });
    }

    [Test]
    public void The_published_side_brings_its_own_values_and_template()
    {
        var item = Text("text");
        item.SetValue("text", "draft now");
        var target = State(Value("text", "old draft", "old live")) with
        {
            Published = true,
            PublishedName = "Live name",
            TemplateId = 1,
            PublishedTemplateId = 3,
        };

        RewindRestorer.Write(item, target, Skip(item, target, 1, 3), published: true);

        Assert.Multiple(() =>
        {
            Assert.That(item.GetValue("text"), Is.EqualTo("old live"));
            Assert.That(item.Name, Is.EqualTo("Live name"));
            Assert.That(item.TemplateId, Is.EqualTo(3));
        });
    }

    [Test]
    public void Skipped_properties_and_templates_are_left_as_they_are()
    {
        var item = Item(ContentVariation.Nothing, ("number", ValueStorageType.Integer, ContentVariation.Nothing));
        item.SetValue("number", 5);
        item.TemplateId = 2;
        var target = State(Value("number", "text")) with { TemplateId = 9 };
        var skip = Skip(item, target);

        RewindRestorer.Write(item, skip.Templates(target, item.TemplateId, null), skip, published: false);

        Assert.Multiple(() =>
        {
            Assert.That(item.GetValue("number"), Is.EqualTo(5));
            Assert.That(item.TemplateId, Is.EqualTo(2));
        });
    }

    [Test]
    public void A_language_added_since_leaves_the_draft_and_publishing_writes_only_the_published_languages()
    {
        var item = Item(ContentVariation.Culture, ("title", ValueStorageType.Nvarchar, ContentVariation.Culture));
        item.SetCultureName("Home", En);
        item.SetCultureName("Hjem", Da);
        item.SetValue("title", "new", En);
        item.SetValue("title", "ny", Da);
        var target = State(Value("title", "old", "live", En)) with
        {
            CultureNames = new Dictionary<string, string> { [En] = "Old home" },
            Published = true,
            PublishedCultureNames = new Dictionary<string, string> { [En] = "Live home" },
        };

        RewindRestorer.Write(item, target, Skip(item, target), published: true);
        var live = (item.GetCultureName(En), item.GetValue("title", En), item.GetValue("title", Da));
        RewindRestorer.Write(item, target, Skip(item, target), published: false);

        Assert.Multiple(() =>
        {
            Assert.That(live, Is.EqualTo(("Live home", (object?)"live", (object?)"ny")));
            Assert.That(item.GetCultureName(En), Is.EqualTo("Old home"));
            Assert.That(item.GetValue("title", En), Is.EqualTo("old"));
            Assert.That(item.GetCultureName(Da), Is.Null);
            Assert.That(item.GetValue("title", Da), Is.Null);
        });
    }
}

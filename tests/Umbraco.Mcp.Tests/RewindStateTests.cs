using NUnit.Framework;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Strings;
using Umbraco.Extensions;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

[TestFixture]
public class RewindStateTests
{
    private const string En = "en-US";
    private const string Da = "da-DK";

    private static readonly Guid Parent = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherParent = new("22222222-2222-2222-2222-222222222222");
    private static readonly IShortStringHelper Strings = new DefaultShortStringHelper(new DefaultShortStringHelperConfig());

    private static Content Item(ContentVariation variation, params (string Alias, ValueStorageType Storage)[] properties)
    {
        var type = new ContentType(Strings, -1) { Alias = "page", Variations = variation };
        foreach (var (alias, storage) in properties)
        {
            type.AddPropertyType(new PropertyType(Strings, "editor", storage, alias) { Variations = variation });
        }

        return new Content("Home", -1, type);
    }

    private static Content TextItem(params string[] aliases) =>
        Item(ContentVariation.Nothing, aliases.Select(a => (a, ValueStorageType.Nvarchar)).ToArray());

    /// <summary>Does to the model what publishing does, without the services Umbraco's publish needs.</summary>
    private static void Publish(Content content, params string[] cultures)
    {
        foreach (var property in content.Properties)
        {
            property.PublishValues();
        }

        foreach (var culture in cultures)
        {
            content.SetPublishInfo(culture, content.GetCultureName(culture), DateTime.UtcNow);
        }

        content.Published = true;
    }

    private static RewindState State(IContentBase item) => RewindState.From(item, Parent);

    [Test]
    public void Json_round_trip_keeps_every_value_kind()
    {
        var content = Item(
            ContentVariation.Nothing,
            ("text", ValueStorageType.Ntext),
            ("number", ValueStorageType.Integer),
            ("price", ValueStorageType.Decimal),
            ("when", ValueStorageType.Date),
            ("cleared", ValueStorageType.Integer),
            ("empty", ValueStorageType.Nvarchar));
        content.SetValue("text", "æøå");
        content.SetValue("number", 42);
        content.SetValue("price", 1.5m);
        content.SetValue("when", new DateTime(2026, 12, 23, 13, 14, 15, 123, DateTimeKind.Utc));
        content.SetValue("cleared", 7);
        Publish(content);
        content.SetValue("cleared", null);

        var state = State(content);
        var back = RewindState.FromJson(state.ToJson());

        Assert.That(back, Is.Not.Null);
        Assert.That(back!.ToJson(), Is.EqualTo(state.ToJson()));
        Assert.That(back.Values, Is.EqualTo(new[]
        {
            new RewindValue("cleared", null, null, "int", null, "7"),
            new RewindValue("number", null, null, "int", "42", "42"),
            new RewindValue("price", null, null, "decimal", "1.5", "1.5"),
            new RewindValue("text", null, null, "string", "æøå", "æøå"),
            new RewindValue("when", null, null, "date", "2026-12-23T13:14:15.1230000Z", "2026-12-23T13:14:15.1230000Z"),
        }));
    }

    [Test]
    public void The_template_of_the_published_page_counts_while_it_is_published()
    {
        var content = TextItem("text");
        content.TemplateId = 1;
        Publish(content);
        var before = RewindState.From(content, Parent, 1);

        var after = RewindState.From(content, Parent, 2);
        content.Published = false;

        Assert.Multiple(() =>
        {
            Assert.That(after.PublishedTemplateId, Is.EqualTo(2));
            Assert.That(after.Fingerprint(), Is.Not.EqualTo(before.Fingerprint()));
            Assert.That(after.PublishedPartEquals(before), Is.False);
            Assert.That(after.DraftPartEquals(before), Is.True);
            Assert.That(RewindState.Compare(before, after), Is.EqualTo(RewindWhat.Published));
            Assert.That(RewindState.From(content, Parent, 2).PublishedTemplateId, Is.Null);
        });
    }

    [Test]
    public void Fingerprint_ignores_property_order()
    {
        var first = TextItem("a", "b");
        var second = TextItem("b", "a");
        foreach (var content in new[] { first, second })
        {
            content.SetValue("a", "1");
            content.SetValue("b", "2");
        }

        Assert.That(State(second).Fingerprint(), Is.EqualTo(State(first).Fingerprint()));
        Assert.That(State(second).ToJson(), Is.EqualTo(State(first).ToJson()));
    }

    [Test]
    public void Fingerprint_ignores_the_order_of_cultures()
    {
        var first = Item(ContentVariation.Culture);
        first.SetCultureName("Home", En);
        first.SetCultureName("Hjem", Da);
        var second = Item(ContentVariation.Culture);
        second.SetCultureName("Hjem", Da);
        second.SetCultureName("Home", En);

        Assert.That(State(second).ToJson(), Is.EqualTo(State(first).ToJson()));
    }

    [Test]
    public void Fingerprint_changes_when_a_value_changes()
    {
        var content = TextItem("a");
        content.SetValue("a", "1");
        var before = State(content).Fingerprint();

        content.SetValue("a", "2");

        Assert.That(before, Does.Match("^[0-9a-fA-F]{64}$"));
        Assert.That(State(content).Fingerprint(), Is.Not.EqualTo(before));
    }

    [Test]
    public void Fingerprint_ignores_the_trailing_zeros_the_database_gives_a_decimal()
    {
        var content = Item(ContentVariation.Nothing, ("price", ValueStorageType.Decimal));
        content.SetValue("price", 1.5m);
        var saved = State(content).Fingerprint();

        content.SetValue("price", 1.500000m);

        Assert.That(State(content).Fingerprint(), Is.EqualTo(saved));
    }

    [Test]
    public void Fingerprint_in_the_bin_ignores_what_was_published([Values] bool inTheBin)
    {
        // An undo can put an item back in the bin, but Umbraco can't publish it there again.
        Guid? parent = inTheBin ? Constants.System.RecycleBinContentKey : Guid.NewGuid();
        var published = new RewindState(
            "Page", new Dictionary<string, string>(), true, "Page", new Dictionary<string, string>(), false, null,
            parent, inTheBin, [new RewindValue("title", null, null, "string", "text", "text")]);
        var unpublished = published with
        {
            Published = false,
            PublishedName = null,
            Edited = true,
            Values = [new RewindValue("title", null, null, "string", "text", null)],
        };

        Assert.That(published.Fingerprint() == unpublished.Fingerprint(), Is.EqualTo(inTheBin));
    }

    [Test]
    public void Fingerprint_ignores_sort_order()
    {
        var content = TextItem("a");
        var before = State(content).Fingerprint();

        content.SortOrder = 5;

        Assert.That(State(content).Fingerprint(), Is.EqualTo(before));
    }

    [Test]
    public void Fingerprint_ignores_being_in_the_bin_through_a_parent()
    {
        var state = State(TextItem("a"));

        Assert.That((state with { Trashed = true }).Fingerprint(), Is.EqualTo(state.Fingerprint()));
    }

    [Test]
    public void Fingerprint_changes_with_the_parent()
    {
        var content = TextItem("a");

        Assert.That(
            RewindState.From(content, OtherParent).Fingerprint(),
            Is.Not.EqualTo(RewindState.From(content, Parent).Fingerprint()));
    }

    [Test]
    public void Published_values_of_an_unpublished_item_are_left_out()
    {
        var content = TextItem("a");
        content.SetValue("a", "1");
        Publish(content);

        content.Published = false;
        var state = State(content);

        Assert.That(state.Published, Is.False);
        Assert.That(state.PublishedName, Is.Null);
        Assert.That(state.Values, Is.EqualTo(new[] { new RewindValue("a", null, null, "string", "1", null) }));
    }

    [Test]
    public void Published_values_of_an_unpublished_culture_are_left_out()
    {
        var content = Item(ContentVariation.Culture, ("a", ValueStorageType.Nvarchar));
        content.SetCultureName("Home", En);
        content.SetCultureName("Hjem", Da);
        content.SetValue("a", "one", En);
        content.SetValue("a", "en", Da);
        Publish(content, En);

        var state = State(content);

        Assert.That(state.CultureNames, Is.EqualTo(new Dictionary<string, string> { [Da] = "Hjem", [En] = "Home" }));
        Assert.That(state.PublishedCultureNames, Is.EqualTo(new Dictionary<string, string> { [En] = "Home" }));
        Assert.That(state.Values, Is.EqualTo(new[]
        {
            new RewindValue("a", Da, null, "string", "en", null),
            new RewindValue("a", En, null, "string", "one", "one"),
        }));
    }

    [Test]
    public void Media_has_no_published_part()
    {
        var type = new MediaType(Strings, -1) { Alias = "file" };
        type.AddPropertyType(new PropertyType(Strings, "editor", ValueStorageType.Nvarchar, "a"));
        var media = new Media("Logo", -1, type);
        media.SetValue("a", "1");

        var state = State(media);

        Assert.That(state.Published, Is.False);
        Assert.That(state.Edited, Is.False);
        Assert.That(state.TemplateId, Is.Null);
        Assert.That(state.Values, Is.EqualTo(new[] { new RewindValue("a", null, null, "string", "1", null) }));
    }

    private static readonly RewindState Draft = new(
        "Home", new Dictionary<string, string>(), false, null, new Dictionary<string, string>(), true, 1, Parent, false,
        [new RewindValue("a", null, null, "string", "1", null)]);

    private static readonly RewindState Live = Draft with
    {
        Published = true,
        PublishedName = "Home",
        Edited = false,
        Values = [new RewindValue("a", null, null, "string", "1", "1")],
    };

    private static readonly RewindState BothCultures = Live with
    {
        CultureNames = new Dictionary<string, string> { [En] = "Home", [Da] = "Hjem" },
        PublishedCultureNames = new Dictionary<string, string> { [En] = "Home", [Da] = "Hjem" },
    };

    private static readonly RewindState OneCulture = BothCultures with
    {
        PublishedCultureNames = new Dictionary<string, string> { [En] = "Home" },
    };

    private static RewindValue InCultureValue(string culture, string? published) =>
        new("a", culture, null, "string", "2", published);

    private static readonly RewindState BothCultureValues = BothCultures with
    {
        Values = [InCultureValue(Da, "1"), InCultureValue(En, "1")],
    };

    private static readonly RewindState DanishTakenOffline = BothCultureValues with
    {
        PublishedCultureNames = new Dictionary<string, string> { [En] = "Home" },
        Values = [InCultureValue(Da, null), InCultureValue(En, "1")],
    };

    private static IEnumerable<TestCaseData> Comparisons()
    {
        static TestCaseData Case(string name, RewindState before, RewindState after, RewindWhat expected) =>
            new TestCaseData(before, after, expected).SetArgDisplayNames(name);

        var draftValue = new RewindValue("a", null, null, "string", "2", "1");
        yield return Case("nothing", Live, Live with { }, RewindWhat.None);
        yield return Case("only the edited flag", Live, Live with { Edited = true }, RewindWhat.None);
        yield return Case("draft value", Live, Live with { Values = [draftValue] }, RewindWhat.Edited);
        yield return Case("name", Draft, Draft with { Name = "Start" }, RewindWhat.Edited);
        yield return Case("template", Draft, Draft with { TemplateId = 2 }, RewindWhat.Edited);
        yield return Case("published value", Live with { Values = [draftValue] }, Live with { Values = [draftValue with { Published = "2" }] }, RewindWhat.Published);
        yield return Case("culture published", OneCulture, BothCultures, RewindWhat.Published);
        yield return Case("culture unpublished", BothCultures, OneCulture, RewindWhat.Unpublished);
        yield return Case("culture unpublished with its values", BothCultureValues, DanishTakenOffline, RewindWhat.Unpublished);
        yield return Case(
            "culture unpublished and the item's own name follows",
            BothCultures,
            OneCulture with { PublishedName = "Start" },
            RewindWhat.Unpublished);
        yield return Case(
            "culture unpublished and another's name changed",
            BothCultures,
            OneCulture with { PublishedCultureNames = new Dictionary<string, string> { [En] = "Start" } },
            RewindWhat.Published | RewindWhat.Unpublished);
        yield return Case(
            "culture unpublished and another's value changed",
            BothCultureValues,
            DanishTakenOffline with { Values = [InCultureValue(Da, null), InCultureValue(En, "2")] },
            RewindWhat.Published | RewindWhat.Unpublished);
        yield return Case("published name", Live, Live with { PublishedName = "Start" }, RewindWhat.Published);
        yield return Case("published value removed", Live, Live with { Values = [draftValue with { Draft = "1", Published = null }] }, RewindWhat.Published);
        yield return Case("published", Draft, Live, RewindWhat.Published);
        yield return Case("unpublished", Live, Draft, RewindWhat.Unpublished);
        yield return Case("other parent", Live, Live with { ParentKey = OtherParent }, RewindWhat.Moved);
        yield return Case("into the bin", Draft, Draft with { ParentKey = OtherParent, Trashed = true }, RewindWhat.Trashed);
        yield return Case("out of the bin", Draft with { ParentKey = OtherParent, Trashed = true }, Draft, RewindWhat.Moved);
        yield return Case(
            "draft and published value",
            Live,
            Live with { Values = [draftValue with { Published = "2" }] },
            RewindWhat.Edited | RewindWhat.Published);
    }

    [TestCaseSource(nameof(Comparisons))]
    public void Compare_reports_what_happened(RewindState before, RewindState after, RewindWhat expected)
    {
        Assert.That(RewindState.Compare(before, after), Is.EqualTo(expected));
    }

    [Test]
    public void Compare_ignores_the_case_of_cultures_and_aliases()
    {
        var after = BothCultures with
        {
            CultureNames = new Dictionary<string, string> { ["en-us"] = "Home", ["da-dk"] = "Hjem" },
            PublishedCultureNames = new Dictionary<string, string> { ["en-us"] = "Home", ["da-dk"] = "Hjem" },
            Values = [new RewindValue("A", null, null, "string", "1", "1")],
        };

        Assert.That(RewindState.Compare(BothCultures, after), Is.EqualTo(RewindWhat.None));
    }

    private static RewindState WithValue(string kind, string text, string? culture = null) =>
        Live with { Values = [new RewindValue("a", culture, null, kind, text, text)] };

    private static RewindState InCulture(string culture)
    {
        var names = new Dictionary<string, string> { [culture] = "Home" };
        return WithValue("string", "1", culture) with { CultureNames = names, PublishedCultureNames = names };
    }

    /// <summary>A state as Umbraco's cache has it right after a save, and as it is read back from the database.</summary>
    private static IEnumerable<TestCaseData> Reloads()
    {
        static TestCaseData Case(string name, RewindState saved, RewindState reloaded) =>
            new TestCaseData(saved, reloaded).SetArgDisplayNames(name);

        // Umbraco stores a date without its fraction of a second.
        yield return Case("date", WithValue("date", "2026-12-23T13:14:15.4990000Z"), WithValue("date", "2026-12-23T13:14:15.0000000"));
        yield return Case("date late in the second", WithValue("date", "2026-12-23T13:14:15.9990000Z"), WithValue("date", "2026-12-23T13:14:15.0000000"));
        // An empty text is stored, and reads back as no value.
        yield return Case(
            "empty draft text",
            Draft with { Values = [new RewindValue("a", null, null, "string", "", null)] },
            Draft with { Values = [] });
        yield return Case(
            "empty published text",
            Live with { Values = [new RewindValue("a", null, null, "string", "1", "")] },
            Live with { Values = [new RewindValue("a", null, null, "string", "1", null)] });
        yield return Case("decimal", WithValue("decimal", "1.1234567"), WithValue("decimal", "1.123457"));
        yield return Case("culture code", InCulture("en-us"), InCulture("en-US"));
    }

    [TestCaseSource(nameof(Reloads))]
    public void Fingerprint_survives_a_database_reload(RewindState saved, RewindState reloaded)
    {
        Assert.That(reloaded.Fingerprint(), Is.EqualTo(saved.Fingerprint()));
    }

    [TestCaseSource(nameof(Reloads))]
    public void Compare_ignores_what_the_database_rounds(RewindState saved, RewindState reloaded)
    {
        Assert.That(RewindState.Compare(saved, reloaded), Is.EqualTo(RewindWhat.None));
        Assert.That(saved.DraftPartEquals(reloaded), Is.True);
        Assert.That(saved.PublishedPartEquals(reloaded), Is.True);
    }

    [TestCase("date", "2026-12-23T13:14:15.0000000Z", "2026-12-23T13:15:15.0000000")]
    [TestCase("decimal", "1.123", "1.124")]
    [TestCase("string", "   ", "")]
    public void A_real_change_still_counts(string kind, string before, string after)
    {
        var first = WithValue(kind, before);
        var second = WithValue(kind, after);

        Assert.That(second.Fingerprint(), Is.Not.EqualTo(first.Fingerprint()));
        Assert.That(RewindState.Compare(first, second), Is.EqualTo(RewindWhat.Edited | RewindWhat.Published));
    }

    [TestCase("")]
    [TestCase("not json")]
    [TestCase("null")]
    [TestCase("{}")]
    [TestCase("[]")]
    public void Unreadable_json_gives_null(string json)
    {
        Assert.That(RewindState.FromJson(json), Is.Null);
    }
}

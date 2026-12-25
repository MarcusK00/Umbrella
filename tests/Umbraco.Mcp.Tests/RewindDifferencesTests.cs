using NUnit.Framework;
using Umbraco.Cms.Core;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public class RewindDifferencesTests
{
    private static RewindState State(
        string? name = "Page",
        Dictionary<string, string>? names = null,
        bool published = false,
        string? publishedName = null,
        Dictionary<string, string>? publishedNames = null,
        int? template = null,
        int? publishedTemplate = null,
        Guid? parent = null,
        params RewindValue[] values) =>
        new(
            name,
            names ?? [],
            published,
            publishedName,
            publishedNames ?? [],
            false,
            template,
            parent,
            false,
            values,
            publishedTemplate);

    private static RewindValue Value(
        string alias,
        string? draft,
        string? published = null,
        string? culture = null,
        string? segment = null,
        string kind = "string") =>
        new(alias, culture, segment, kind, draft, published);

    private static IReadOnlyList<RewindDifference> Between(RewindState before, RewindState now) =>
        RewindDifferences.Between(before, now, id => $"template {id}", key => $"parent {key}");

    // What isn't a property, and what is.
    private static RewindDifference Draft(string field, string? before, string? now, string? culture = null) =>
        new("draft", field, false, culture, null, before, now, false);

    private static RewindDifference Published(string field, string? before, string? now, string? culture = null) =>
        new("published", field, false, culture, null, before, now, false);

    private static RewindDifference DraftValue(string alias, string? before, string? now, string? culture = null) =>
        new("draft", alias, true, culture, null, before, now, false);

    private static RewindDifference PublishedValue(string alias, string? before, string? now, string? culture = null) =>
        new("published", alias, true, culture, null, before, now, false);

    [Test]
    public void The_same_state_has_no_differences()
    {
        RewindState state = State(published: true, publishedName: "Page", values: Value("title", "a", "a"));

        Assert.That(Between(state, state), Is.Empty);
    }

    [Test]
    public void What_the_database_changes_on_the_way_is_no_difference()
    {
        RewindState before = State(values:
        [
            Value("when", "2026-12-23T10:00:00.1234567", kind: "date"),
            Value("price", "1.50", kind: "decimal"),
            Value("empty", string.Empty),
            Value("Title", "a", culture: "en-us"),
        ]);
        RewindState now = State(values:
        [
            Value("when", "2026-12-23T10:00:00.0000000", kind: "date"),
            Value("price", "1.5", kind: "decimal"),
            Value("title", "a", culture: "en-US"),
        ]);

        Assert.That(Between(before, now), Is.Empty);
    }

    [Test]
    public void Each_changed_value_is_given_per_language_and_segment()
    {
        RewindState before = State(values:
        [
            Value("title", "Hej", culture: "da-DK"),
            Value("title", "Hi", culture: "en-US"),
            Value("title", "Hi, you", culture: "en-US", segment: "vip"),
            Value("shared", "same"),
            Value("gone", "was here"),
        ]);
        RewindState now = State(values:
        [
            Value("title", "Hej", culture: "da-DK"),
            Value("title", "Hello", culture: "en-US"),
            Value("title", "Hello, you", culture: "en-US", segment: "vip"),
            Value("shared", "same"),
            Value("added", "new here"),
        ]);

        Assert.That(Between(before, now), Is.EqualTo(new[]
        {
            DraftValue("added", null, "new here"),
            DraftValue("gone", "was here", null),
            DraftValue("title", "Hi", "Hello", "en-US"),
            new RewindDifference("draft", "title", true, "en-US", "vip", "Hi, you", "Hello, you", false),
        }));
    }

    [Test]
    public void Names_of_a_page_without_languages()
    {
        Assert.That(Between(State("Old"), State("New")), Is.EqualTo(new[] { Draft("name", "Old", "New") }));
    }

    [Test]
    public void Names_of_a_page_with_languages_are_given_per_language()
    {
        RewindState before = State("Page", new() { ["en-US"] = "Page", ["da-DK"] = "Side" });
        RewindState now = State("Changed", new() { ["en-US"] = "Changed", ["da-DK"] = "Side", ["de-DE"] = "Seite" });

        Assert.That(Between(before, now), Is.EqualTo(new[]
        {
            Draft("name", null, "Seite", "de-DE"),
            Draft("name", "Page", "Changed", "en-US"),
        }));
    }

    [Test]
    public void The_template_and_parent_are_given_as_names()
    {
        var old = Guid.NewGuid();
        RewindState before = State(template: 1, parent: old);
        RewindState now = State(template: 2);

        Assert.That(Between(before, now), Is.EqualTo(new[]
        {
            Draft("template", "template 1", "template 2"),
            Draft("parent", $"parent {old}", null),
        }));
    }

    [Test]
    public void The_published_side_is_left_out_while_nothing_was_or_is_published()
    {
        // A stored state never has published values without being published; the flag alone decides.
        RewindState before = State(template: 1, values: Value("title", "a", "left over"));
        RewindState now = State(template: 1, values: Value("title", "b"));

        Assert.That(Between(before, now), Is.EqualTo(new[] { DraftValue("title", "a", "b") }));
    }

    [Test]
    public void Publishing_shows_what_went_live()
    {
        RewindState before = State(template: 1, values: Value("title", "a"));
        RewindState now = State(
            published: true, publishedName: "Page", template: 1, publishedTemplate: 1, values: Value("title", "a", "a"));

        Assert.That(Between(before, now), Is.EqualTo(new[]
        {
            Published("published", "false", "true"),
            Published("name", null, "Page"),
            Published("template", null, "template 1"),
            PublishedValue("title", null, "a"),
        }));
    }

    [Test]
    public void Taking_a_language_offline_is_given_for_that_language()
    {
        Dictionary<string, string> both = new() { ["en-US"] = "Page", ["da-DK"] = "Side" };
        Dictionary<string, string> english = new() { ["en-US"] = "Page" };
        RewindState before = State(
            names: both, published: true, publishedName: "Page", publishedNames: both,
            values: [Value("title", "Hej", "Hej", "da-DK"), Value("title", "Hi", "Hi", "en-US")]);
        RewindState now = State(
            names: both, published: true, publishedName: "Page", publishedNames: english,
            values: [Value("title", "Hej", null, "da-DK"), Value("title", "Hi", "Hi", "en-US")]);

        Assert.That(Between(before, now), Is.EqualTo(new[]
        {
            Published("published", "true", "false", "da-DK"),
            Published("name", "Side", null, "da-DK"),
            PublishedValue("title", "Hej", null, "da-DK"),
        }));
    }

    [Test]
    public void A_long_value_is_cut_and_marked()
    {
        var long1 = new string('a', 20_000);
        var long2 = new string('b', 20_001);

        RewindDifference cut = Between(State(values: Value("text", long1)), State(values: Value("text", long2))).Single();

        Assert.That((cut.Before, cut.Now!.Length, cut.Truncated), Is.EqualTo((long1, 20_000, true)));
    }

    [Test]
    public void A_cut_does_not_split_a_surrogate_pair()
    {
        var value = new string('a', 19_999) + "\U0001F600";

        RewindDifference cut = Between(State(values: Value("text", value)), State()).Single();

        Assert.That((cut.Before!.Length, cut.Truncated), Is.EqualTo((19_999, true)));
    }

    [Test]
    public void A_value_cut_in_the_same_place_is_still_a_difference()
    {
        var start = new string('a', 20_000);

        Assert.That(Between(State(values: Value("text", start + "x")), State(values: Value("text", start + "y"))), Has.Count.EqualTo(1));
    }

    [TestCase("name")]
    [TestCase("template")]
    [TestCase("parent")]
    [TestCase("published")]
    public void A_property_with_the_alias_of_a_fixed_field_is_told_apart(string alias)
    {
        var differences = Between(
            State("Old", values: Value(alias, "old value")),
            State("New", values: Value(alias, "new value")));

        Assert.That(differences, Is.EqualTo(new[] { Draft("name", "Old", "New"), DraftValue(alias, "old value", "new value") }));
    }

    [Test]
    public void The_recycle_bin_and_the_root_need_no_name()
    {
        RewindState before = State();
        RewindState now = State(parent: Constants.System.RecycleBinContentKey);

        Assert.That(Between(before, now), Is.EqualTo(new[] { Draft("parent", null, "Recycle bin") }));
    }
}

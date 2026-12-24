using NUnit.Framework;
using Umbraco.Mcp.PointAndAsk;

namespace Umbraco.Mcp.Tests;

[TestFixture]
public class PointAndAskRulesTests
{
    private static readonly Guid Anna = Guid.Parse("6f1c3b0e-8a2d-4e57-9b14-2c7d5a9e0f31");
    private static readonly Guid Bo = Guid.Parse("a3e9d1f7-0b64-4c28-8e5a-71f2c6b4d093");

    private FakeKeyValueService _values = null!;
    private KeyValuePointAndAskRulesStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _values = new FakeKeyValueService();
        _store = new KeyValuePointAndAskRulesStore(_values);
    }

    [Test]
    public void Starts_with_the_seven_starters()
    {
        PointAndAskRules rules = _store.Get();

        Assert.That(rules.Shortcuts.Select(s => s.Name), Is.EqualTo(new[]
        {
            "Three variations", "Let me tune it", "Match the rest of the site", "Fix it on phone", "Shorter text",
            "Put a form here", "Put a section here",
        }));
        Assert.That(rules.Shortcuts.Select(s => s.Id), Is.Unique);
        Assert.That(PointAndAskRulesValidation.Check(rules), Is.Empty);
    }

    [Test]
    public void What_is_saved_comes_back()
    {
        AskShortcut shortcut = Shortcut("Bolder") with { SectionTypes = ["hero"] };

        _store.Save(new PointAndAskRules("Use our colours.", new Dictionary<string, string> { ["hero"] = "Keep the picture." }, [shortcut]));

        PointAndAskRules rules = _store.Get();
        Assert.That(rules.HouseRules, Is.EqualTo("Use our colours."));
        Assert.That(rules.SectionNotes["hero"], Is.EqualTo("Keep the picture."));
        Assert.That(rules.Shortcuts.Single().SectionTypes, Is.EqualTo(new[] { "hero" }));
        Assert.That(rules.Shortcuts.Single().Id, Is.EqualTo(shortcut.Id));
    }

    [Test]
    public void Removed_starters_stay_removed()
    {
        _store.Save(_store.Get() with { Shortcuts = [] });

        Assert.That(_store.Get().Shortcuts, Is.Empty);
    }

    [Test]
    public void One_persons_shortcuts_are_not_anothers()
    {
        _store.SaveOwn(Anna, [Shortcut("Anna's")]);

        Assert.That(_store.GetOwn(Anna).Single().Name, Is.EqualTo("Anna's"));
        Assert.That(_store.GetOwn(Bo), Is.Empty);
        Assert.That(_store.Get().Shortcuts, Has.Count.EqualTo(7));
    }

    [Test]
    public void Refuses_what_is_over_the_limits()
    {
        PointAndAskRules fine = Rules(
            new string('a', 4000), new string('a', 500), Enumerable.Range(0, 50).Select(i => Shortcut($"S{i}")).ToArray());
        Assert.That(PointAndAskRulesValidation.Check(fine), Is.Empty);

        PointAndAskRules over = Rules(
            new string('a', 4001), new string('a', 501), Enumerable.Range(0, 51).Select(i => Shortcut($"S{i}")).ToArray());
        Assert.That(PointAndAskRulesValidation.Check(over), Has.Count.EqualTo(3));

        Assert.That(PointAndAskRulesValidation.CheckShortcuts([Shortcut("Long") with { Text = new string('a', 2001) }]), Has.Count.EqualTo(1));
    }

    [Test]
    public void Refuses_an_unknown_fit_and_an_empty_name()
    {
        Assert.That(
            PointAndAskRulesValidation.CheckShortcuts([Shortcut("Bolder") with { Fits = "everything" }]).Single(),
            Does.Contain("Bolder"));
        Assert.That(PointAndAskRulesValidation.CheckShortcuts([Shortcut(" ")]), Has.Count.EqualTo(1));
        Assert.That(PointAndAskRulesValidation.CheckShortcuts([Shortcut("No text") with { Text = " " }]), Has.Count.EqualTo(1));
    }

    [Test]
    public void Refuses_two_shortcuts_with_one_id()
    {
        AskShortcut one = Shortcut("One");

        Assert.That(PointAndAskRulesValidation.CheckShortcuts([one, one with { Name = "Two" }]), Has.Count.EqualTo(1));
    }

    [TestCase("")]
    [TestCase("not json")]
    [TestCase("null")]
    public void A_broken_row_gives_the_starters_and_no_rules(string row)
    {
        _values.Values[KeyValuePointAndAskRulesStore.RulesKey] = row;
        _values.Values[KeyValuePointAndAskRulesStore.OwnKeyPrefix + Anna.ToString("D")] = row;

        Assert.That(_store.Get().HouseRules, Is.Empty);
        Assert.That(_store.Get().Shortcuts, Has.Count.EqualTo(7));
        Assert.That(_store.GetOwn(Anna), Is.Empty);
    }

    private static PointAndAskRules Rules(string houseRules, string note, AskShortcut[] shortcuts) =>
        new(houseRules, new Dictionary<string, string> { ["hero"] = note }, shortcuts);

    private static AskShortcut Shortcut(string name) => new(Guid.NewGuid(), name, "text", "Make this bolder.", "any", []);
}

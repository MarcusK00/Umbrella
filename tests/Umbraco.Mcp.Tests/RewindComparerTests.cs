using System.Security.Claims;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public class RewindComparerTests
{
    private const RewindItemType Document = RewindItemType.Document;

    private static RewindState State(Guid? parent = null, int? template = null) =>
        new(
            "Page",
            new Dictionary<string, string>(),
            false,
            null,
            new Dictionary<string, string>(),
            false,
            template,
            parent,
            false,
            []);

    private static async Task<IReadOnlyList<RewindDifference>> Compare(
        RewindState before,
        RewindState now,
        FakeRewindPermissions permissions,
        FakeRewindNames names)
    {
        var content = new FakeRewindContentAccess();
        var change = new RewindChange(
            Guid.NewGuid(), Guid.NewGuid(), Document, Guid.NewGuid(), "Page", RewindWhat.Moved, null, before.ToJson(), false,
            null, DateTime.UtcNow, DateTime.UtcNow, null, null);
        content.Items[(Document, change.ItemKey)] = new RewindCurrent(now, "Page", 1, "Claude", 1);

        var comparer = new RewindComparer(content, permissions, names, NullLogger<RewindComparer>.Instance);
        return (await comparer.CompareAsync(new ClaimsPrincipal(), change)).Differences;
    }

    [Test]
    public async Task Parents_and_templates_are_given_by_name()
    {
        var (old, current) = (Guid.NewGuid(), Guid.NewGuid());
        var names = new FakeRewindNames
        {
            Parents = { [old] = "Old section", [current] = "New section" },
            Templates = { [1] = "Article", [2] = "Landing page" },
        };

        var differences = await Compare(State(old, 1), State(current, 2), new FakeRewindPermissions(), names);

        Assert.That(
            differences.Select(x => (x.Field, x.Before, x.Now)),
            Is.EqualTo(new[] { ("template", "Article", "Landing page"), ("parent", "Old section", "New section") }));
    }

    [Test]
    public async Task A_parent_the_user_may_not_read_is_given_by_its_key()
    {
        var (secret, current) = (Guid.NewGuid(), Guid.NewGuid());
        var names = new FakeRewindNames { Parents = { [secret] = "Layoffs 2027", [current] = "New section" } };
        var permissions = new FakeRewindPermissions { UnreadableParents = { secret } };

        var parent = (await Compare(State(secret), State(current), permissions, names)).Single();

        Assert.That((parent.Before, parent.Now), Is.EqualTo((secret.ToString(), "New section")));
    }

    [Test]
    public async Task A_parent_or_template_that_is_gone_is_given_by_its_key_or_id()
    {
        var old = Guid.NewGuid();

        var differences = await Compare(State(old, 7), State(), new FakeRewindPermissions(), new FakeRewindNames());

        Assert.That(
            differences.Select(x => (x.Field, x.Before, x.Now)),
            Is.EqualTo(new[] { ("template", "7", (string?)null), ("parent", old.ToString(), (string?)null) }));
    }
}

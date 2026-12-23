using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using NUnit.Framework;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Security.Authorization;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public class RewindPermissionsTests
{
    private const RewindItemType Document = RewindItemType.Document;

    private static readonly Guid Item = Guid.NewGuid();
    private static readonly Guid Folder = Guid.NewGuid();

    private static RewindState State(
        string draft = "old",
        string? published = null,
        Guid? parent = null,
        bool trashed = false,
        params string[] publishedCultures) =>
        new(
            "Page",
            publishedCultures.ToDictionary(culture => culture, _ => "Page"),
            published is not null,
            published is not null ? "Page" : null,
            publishedCultures.ToDictionary(culture => culture, _ => "Page"),
            published is not null && published != draft,
            null,
            parent,
            trashed,
            [new RewindValue("title", null, null, "string", draft, published)]);

    private static RewindCurrent Current(RewindState state) => new(state, "Page", 1, "MCP API User", 1);

    private static IEnumerable<RewindAction> Actions(RewindState now, RewindState? target, RewindItemType type = Document) =>
        RewindPermissions.Needs(type, Item, Current(now), target).Select(need => need.Action);

    [Test]
    public void Each_step_of_an_undo_needs_its_own_permission() => Assert.Multiple(() =>
    {
        var bin = Constants.System.RecycleBinContentKey;

        Assert.That(Actions(State("new"), State()), Is.EqualTo(new[] { RewindAction.Update }));
        Assert.That(
            Actions(State("new", "new"), State("old", "old")),
            Is.EqualTo(new[] { RewindAction.Publish, RewindAction.Update }));
        Assert.That(Actions(State(published: "old"), State()), Is.EqualTo(new[] { RewindAction.Unpublish }));
        Assert.That(Actions(State(parent: Folder), State()), Is.EqualTo(new[] { RewindAction.Move, RewindAction.New }));
        Assert.That(
            Actions(State(published: "old", parent: bin, trashed: true), State(published: "old")),
            Is.EqualTo(new[] { RewindAction.Restore, RewindAction.Publish }),
            "a restored page is published again");
        Assert.That(Actions(State(), State(parent: bin, trashed: true)), Is.EqualTo(new[] { RewindAction.Delete }));
        Assert.That(Actions(State(), null), Is.EqualTo(new[] { RewindAction.Delete }));
        Assert.That(Actions(State(), State()), Is.Empty);
        Assert.That(
            Actions(State("new", parent: Folder), State(), RewindItemType.Media),
            Is.EqualTo(new[] { RewindAction.Move, RewindAction.New }),
            "a media item's values aren't restored");
    });

    [Test]
    public void The_languages_that_change_are_named()
    {
        var needs = RewindPermissions.Needs(
            Document,
            Item,
            Current(State(published: "old", publishedCultures: ["en-US", "da-DK"])),
            State(published: "old", publishedCultures: ["en-US"]));

        Assert.That(needs.Single(need => need.Action == RewindAction.Unpublish).Cultures, Is.EqualTo(new[] { "da-DK" }));
        Assert.That(needs.Single(need => need.Action == RewindAction.Update).Cultures, Is.EqualTo(new[] { "da-DK" }));
    }

    [TestCase(RewindItemType.Document, "Umb.Document.Update", AuthorizationPolicies.TreeAccessDocuments, AuthorizationPolicies.ContentPermissionByResource)]
    [TestCase(RewindItemType.Element, "Umb.Element.Update", AuthorizationPolicies.TreeAccessElements, AuthorizationPolicies.ElementPermissionByResource)]
    public async Task Asks_Umbracos_own_policies(RewindItemType type, string letter, string tree, string policy)
    {
        var authorization = new FakeAuthorization();

        var allowed = await new RewindPermissions(authorization)
            .AllowedAsync(new ClaimsPrincipal(), Change(type), Current(State("new")), State());

        var resource = authorization.Asked[1].Resource;
        var letters = resource is ContentPermissionResource content
            ? content.PermissionsToCheck
            : ((ElementPermissionResource)resource!).PermissionsToCheck;
        Assert.Multiple(() =>
        {
            Assert.That(allowed, Is.True);
            Assert.That(authorization.Asked.Select(a => a.Policy), Is.EqualTo(new[] { tree, policy }));
            Assert.That(letters, Is.EqualTo(new[] { letter }));
        });
    }

    [Test]
    public async Task One_refusal_is_enough([Values(0, 1)] int refused)
    {
        var authorization = new FakeAuthorization { Refuse = refused };

        var allowed = await new RewindPermissions(authorization)
            .AllowedAsync(new ClaimsPrincipal(), Change(Document), Current(State("new")), State());

        Assert.That(allowed, Is.False);
    }

    private static RewindChange Change(RewindItemType type) =>
        new(Guid.NewGuid(), Guid.NewGuid(), type, Item, "Page", RewindWhat.Edited, null, null, false, null, default, default, null, null);

    private sealed class FakeAuthorization : IAuthorizationService
    {
        public int? Refuse { get; init; }

        public List<(object? Resource, string Policy)> Asked { get; } = [];

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
        {
            Asked.Add((resource, policyName));
            return Task.FromResult(
                Asked.Count - 1 == Refuse ? AuthorizationResult.Failed() : AuthorizationResult.Success());
        }

        public Task<AuthorizationResult> AuthorizeAsync(
            ClaimsPrincipal user,
            object? resource,
            IEnumerable<IAuthorizationRequirement> requirements) => throw new NotSupportedException();
    }
}

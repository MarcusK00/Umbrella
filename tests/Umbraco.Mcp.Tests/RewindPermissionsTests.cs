using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using NUnit.Framework;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security.Authorization;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public class RewindPermissionsTests
{
    private const RewindItemType Document = RewindItemType.Document;
    private const int DefaultLanguage = 1;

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
        Assert.That(
            Actions(State(parent: Folder, trashed: true), State(parent: bin, trashed: true)),
            Is.EqualTo(new[] { RewindAction.Delete }),
            "from under something in the bin into the bin itself");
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

        var allowed = await BothStages(authorization, type);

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

        var allowed = await BothStages(authorization, Document);

        Assert.That(allowed, Is.False);
    }

    [TestCase("other language", false, "shared", false)]
    [TestCase("other language", true, "shared", true)]
    [TestCase("default language", false, "shared", true)]
    [TestCase("all languages", false, "shared", true)]
    [TestCase("other language", false, "en-US", true)]
    public async Task Values_all_languages_share_need_the_default_language_or_the_setting(
        string access, bool setting, string changed, bool expected)
    {
        static RewindState Variant(string shared, string english) =>
            State(publishedCultures: []) with
            {
                CultureNames = new Dictionary<string, string> { ["en-US"] = "Page" },
                Values =
                [
                    new RewindValue("shared", null, null, "string", shared, null),
                    new RewindValue("title", "en-US", null, "string", english, null),
                ],
            };
        var now = Variant(changed == "shared" ? "new" : "old", changed == "en-US" ? "new" : "old");

        var allowed = await Permissions(new FakeAuthorization(), setting).AllowedAsync(
            new ClaimsPrincipal(), Admin(access), Change(Document), Current(now), Variant("old", "old"), RewindStage.BeforePlacing);

        Assert.That(allowed, Is.EqualTo(expected));
    }

    [Test]
    public async Task A_move_is_checked_first_and_the_content_where_the_page_ends_up()
    {
        var authorization = new FakeAuthorization();
        var permissions = Permissions(authorization);
        var (now, before) = (Current(State("new", parent: Folder)), State());

        await permissions.AllowedAsync(new ClaimsPrincipal(), Admin(), Change(Document), now, before, RewindStage.BeforePlacing);
        var first = authorization.Asked.Skip(1).Select(a => Letters(a.Resource)).ToList();
        authorization.Asked.Clear();
        await permissions.AllowedAsync(new ClaimsPrincipal(), Admin(), Change(Document), now, before, RewindStage.AfterPlacing);
        var then = authorization.Asked.Select(a => Letters(a.Resource)).ToList();

        Assert.That(first, Is.EqualTo(new[] { "Umb.Document.Move", "Umb.Document.Create" }));
        Assert.That(then, Is.EqualTo(new[] { "Umb.Document.Update" }));
    }

    [TestCase(RewindItemType.Document, AuthorizationPolicies.TreeAccessDocuments, AuthorizationPolicies.ContentPermissionByResource)]
    [TestCase(RewindItemType.Element, AuthorizationPolicies.TreeAccessElements, AuthorizationPolicies.ElementPermissionByResource)]
    [TestCase(RewindItemType.Media, AuthorizationPolicies.SectionAccessMedia, AuthorizationPolicies.MediaPermissionByResource)]
    public async Task Reading_asks_what_Umbracos_read_endpoint_asks(RewindItemType type, string tree, string policy)
    {
        var authorization = new FakeAuthorization();

        var allowed = await Permissions(authorization).MayReadAsync(new ClaimsPrincipal(), type, Item);

        Assert.That(allowed, Is.True);
        Assert.That(authorization.Asked.Select(a => a.Policy), Is.EqualTo(new[] { tree, policy }));
        Assert.That(ReadLetters(authorization.Asked[1].Resource), Is.EqualTo(type switch
        {
            RewindItemType.Document => "Umb.Document.Read",
            RewindItemType.Element => "Umb.Element.Read",
            _ => null,
        }));
    }

    [Test]
    public async Task An_elements_parent_is_read_as_a_folder()
    {
        var authorization = new FakeAuthorization();

        await Permissions(authorization).MayReadParentAsync(new ClaimsPrincipal(), RewindItemType.Element, Folder);

        Assert.That(
            authorization.Asked.Select(a => a.Policy),
            Is.EqualTo(new[] { AuthorizationPolicies.TreeAccessElements, AuthorizationPolicies.ElementFolderPermissionByResource }));
        Assert.That(((ElementContainerPermissionResource)authorization.Asked[1].Resource!).ContainerKeys, Is.EqualTo(new[] { Folder }));
    }

    [Test]
    public async Task One_refusal_keeps_an_item_from_being_read([Values(0, 1)] int refused) =>
        Assert.That(
            await Permissions(new FakeAuthorization { Refuse = refused })
                .MayReadAsync(new ClaimsPrincipal(), Document, Item),
            Is.False);

    private static string? ReadLetters(object? resource) => resource switch
    {
        ContentPermissionResource content => string.Join(",", content.PermissionsToCheck),
        ElementPermissionResource element => string.Join(",", element.PermissionsToCheck),
        _ => null,
    };

    // Undoing an edit, asked about before and after the item is placed, as undo does.
    private static async Task<bool> BothStages(FakeAuthorization authorization, RewindItemType type)
    {
        var permissions = Permissions(authorization);
        var (principal, now) = (new ClaimsPrincipal(), Current(State("new")));

        return await permissions.AllowedAsync(principal, Admin(), Change(type), now, State(), RewindStage.BeforePlacing)
            && await permissions.AllowedAsync(principal, Admin(), Change(type), now, State(), RewindStage.AfterPlacing);
    }

    private static string Letters(object? resource) =>
        string.Join(",", ((ContentPermissionResource)resource!).PermissionsToCheck);

    private static RewindPermissions Permissions(FakeAuthorization authorization, bool editSharedFromAny = false) => new(
        authorization,
        Stub.Create<ILanguageService>(new Dictionary<string, object?>
        {
            ["GetDefaultLanguageAsync"] = Task.FromResult<ILanguage?>(new Language("en-US", "English") { Id = DefaultLanguage }),
        }),
        new FixedOptions<ContentSettings>(new ContentSettings { AllowEditInvariantFromNonDefault = editSharedFromAny }));

    private static IUser Admin(string access = "all languages") => Stub.Create<IUser>(new Dictionary<string, object?>
    {
        ["Groups"] = new[]
        {
            Stub.Create<IReadOnlyUserGroup>(new Dictionary<string, object?>
            {
                ["HasAccessToAllLanguages"] = access == "all languages",
                ["AllowedLanguages"] = new[] { access == "default language" ? DefaultLanguage : DefaultLanguage + 1 },
            }),
        },
    });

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

using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Actions;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security.Authorization;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Web.Common.Authorization;

namespace Umbraco.Mcp.Rewind;

/// <summary>When permissions are asked for: before anything is written, or once the item is where it ends up.</summary>
public enum RewindStage { BeforePlacing, AfterPlacing }

/// <summary>Whether the signed-in user may read an item, and do what undoing an entry takes.</summary>
public interface IRewindPermissions
{
    /// <summary>
    /// Asks Umbraco's own policies about every action it takes to put the item back to <paramref name="target"/>, or,
    /// when that is null, to move it to the recycle bin.
    /// </summary>
    Task<bool> AllowedAsync(
        ClaimsPrincipal principal,
        IUser admin,
        RewindChange change,
        RewindCurrent current,
        RewindState? target,
        RewindStage stage);

    /// <summary>Whether the user may read the item, as Umbraco's endpoint for reading one asks.</summary>
    Task<bool> MayReadAsync(ClaimsPrincipal principal, RewindItemType type, Guid key);

    /// <summary>
    /// The same for what an item of this type lies under: a document, a media item or, for elements, a folder.
    /// </summary>
    Task<bool> MayReadParentAsync(ClaimsPrincipal principal, RewindItemType type, Guid key);
}

/// <summary>What an undo does to an item, as Umbraco's permissions tell the actions apart.</summary>
internal enum RewindAction { Update, Publish, Unpublish, Move, New, Restore, Delete }

/// <summary>
/// One permission an undo needs. <paramref name="Key"/> is the item, or for <see cref="RewindAction.New"/> the parent it
/// goes under, null for the root.
/// </summary>
internal sealed record RewindNeed(RewindAction Action, Guid? Key, IReadOnlyList<string> Cultures);

/// <summary>
/// Checks as Umbraco's document, element and media endpoints do: access to the tree, then the action on the item. Unlike
/// the update endpoint, which leaves out the languages the user can't edit, a change to one of those is refused: the item
/// would not be put back. Where the item goes is checked before anything is written; what is done to its content once it
/// is there, as Umbraco's permissions follow the place.
/// </summary>
public sealed class RewindPermissions(
    IAuthorizationService authorization,
    ILanguageService languages,
    IOptionsMonitor<ContentSettings> contentSettings) : IRewindPermissions
{
    public async Task<bool> AllowedAsync(
        ClaimsPrincipal principal,
        IUser admin,
        RewindChange change,
        RewindCurrent current,
        RewindState? target,
        RewindStage stage)
    {
        RewindItemType type = change.ItemType;
        var tree = Tree(type);
        var placing = stage == RewindStage.BeforePlacing;
        if (placing
            && (!(await authorization.AuthorizeAsync(principal, null, tree)).Succeeded
                || (type != RewindItemType.Media && target is not null && !await MayChangeSharedAsync(admin, current.State, target))))
        {
            return false;
        }

        foreach (RewindNeed need in Needs(type, change.ItemKey, current, target).Where(need => Places(need.Action) == placing))
        {
            (IPermissionResource resource, string policy) = type switch
            {
                RewindItemType.Document => (Document(need), AuthorizationPolicies.ContentPermissionByResource),
                RewindItemType.Element => (Element(need), AuthorizationPolicies.ElementPermissionByResource),
                _ => (Media(need), AuthorizationPolicies.MediaPermissionByResource),
            };
            if (!(await authorization.AuthorizeAsync(principal, resource, policy)).Succeeded)
            {
                return false;
            }
        }

        return true;
    }

    public Task<bool> MayReadAsync(ClaimsPrincipal principal, RewindItemType type, Guid key) => type switch
    {
        RewindItemType.Document => MayAsync(
            principal,
            type,
            ContentPermissionResource.WithKeys(ActionBrowse.ActionLetter, key),
            AuthorizationPolicies.ContentPermissionByResource),
        RewindItemType.Element => MayAsync(
            principal,
            type,
            ElementPermissionResource.WithKeys(ActionElementBrowse.ActionLetter, key),
            AuthorizationPolicies.ElementPermissionByResource),
        _ => MayAsync(
            principal,
            type,
            MediaPermissionResource.WithKeys(key),
            AuthorizationPolicies.MediaPermissionByResource),
    };

    public Task<bool> MayReadParentAsync(ClaimsPrincipal principal, RewindItemType type, Guid key) =>
        type == RewindItemType.Element
            ? MayAsync(
                principal,
                type,
                ElementContainerPermissionResource.WithKeys(ActionElementContainerBrowse.ActionLetter, key),
                AuthorizationPolicies.ElementFolderPermissionByResource)
            : MayReadAsync(principal, type, key);

    // The tree first, as the controllers ask before they look at the item.
    private async Task<bool> MayAsync(
        ClaimsPrincipal principal,
        RewindItemType type,
        IPermissionResource resource,
        string policy) =>
        (await authorization.AuthorizeAsync(principal, null, Tree(type))).Succeeded
        && (await authorization.AuthorizeAsync(principal, resource, policy)).Succeeded;

    private static string Tree(RewindItemType type) => type switch
    {
        RewindItemType.Document => AuthorizationPolicies.TreeAccessDocuments,
        RewindItemType.Element => AuthorizationPolicies.TreeAccessElements,
        RewindItemType.Media => AuthorizationPolicies.SectionAccessMedia,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Rewind reads and undoes documents, elements and media."),
    };

    private static bool Places(RewindAction action) =>
        action is RewindAction.Move or RewindAction.New or RewindAction.Restore or RewindAction.Delete;

    // Umbraco keeps the values all languages share for a user who may not edit the default language, unless
    // AllowEditInvariantFromNonDefault is on, so an undo that would change them is refused rather than half done.
    private async Task<bool> MayChangeSharedAsync(IUser admin, RewindState now, RewindState target)
    {
        if (now.CultureNames.Count == 0
            || contentSettings.CurrentValue.AllowEditInvariantFromNonDefault
            || admin.Groups.Any(group => group.HasAccessToAllLanguages)
            || (await languages.GetDefaultLanguageAsync() is { } standard
                && admin.Groups.Any(group => group.AllowedLanguages.Contains(standard.Id))))
        {
            return true;
        }

        static RewindState Shared(RewindState state) => state with
        {
            Name = null,
            CultureNames = new Dictionary<string, string>(),
            Published = true,
            PublishedName = null,
            PublishedCultureNames = new Dictionary<string, string>(),
            TemplateId = null,
            PublishedTemplateId = null,
            Values = state.Values.Where(value => value.Culture is null).ToArray(),
        };

        // What is live only changes when something is published over it.
        var publishes = target is { Published: true, Trashed: false } && now.Published;

        return Shared(now).DraftPartEquals(Shared(target))
            && (!publishes || Shared(now).PublishedPartEquals(Shared(target)));
    }

    /// <summary>What it takes to put the item back to <paramref name="target"/>, null for the recycle bin.</summary>
    internal static IReadOnlyList<RewindNeed> Needs(
        RewindItemType type,
        Guid key,
        RewindCurrent current,
        RewindState? target)
    {
        RewindState now = current.State;
        var needs = new List<RewindNeed>();

        void Need(RewindAction action, Guid? item, IEnumerable<string>? cultures = null) =>
            needs.Add(new RewindNeed(action, item, cultures?.ToList() ?? []));

        if (target is null || (target.Trashed && (!now.Trashed || now.ParentKey != target.ParentKey)))
        {
            Need(RewindAction.Delete, key);
        }
        else if (!target.Trashed && now.Trashed)
        {
            Need(RewindAction.Restore, null);
        }
        else if (!target.Trashed && now.ParentKey != target.ParentKey)
        {
            Need(RewindAction.Move, key);
            Need(RewindAction.New, target.ParentKey);
        }

        // A media item's values aren't restored.
        if (target is null || type == RewindItemType.Media)
        {
            return needs;
        }

        var restored = now.Trashed && !target.Trashed;
        // Restoring from the bin takes a page offline, so what was live has to be published again.
        var publishedDiffers = !now.PublishedPartEquals(target) || (restored && target.Published);
        if (!target.Trashed && target.Published && publishedDiffers)
        {
            Need(RewindAction.Publish, key, target.PublishedCultureNames.Keys);
        }

        if (!restored && now.Published)
        {
            string[] gone = now.PublishedCultureNames.Keys
                .Except(target.PublishedCultureNames.Keys, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (!target.Published || gone.Length > 0)
            {
                Need(RewindAction.Unpublish, key, gone);
            }
        }

        if (!now.DraftPartEquals(target) || now.Edited != target.Edited)
        {
            Need(RewindAction.Update, key, EditedCultures(now, target));
        }

        return needs;
    }

    // The languages whose draft name or values differ.
    private static IEnumerable<string> EditedCultures(RewindState now, RewindState target)
    {
        static IEnumerable<(string Culture, string Alias, string? Segment, string? Text)> Drafts(RewindState state) =>
            state.CultureNames
                .Select(name => (name.Key.ToUpperInvariant(), string.Empty, (string?)null, (string?)name.Value))
                .Concat(state.Values
                    .Where(value => value.Culture is not null && !string.IsNullOrEmpty(value.Draft))
                    .Select(value => (value.Culture!.ToUpperInvariant(), value.Alias, value.Segment, value.Draft)));

        var changed = Drafts(now).ToHashSet();
        changed.SymmetricExceptWith(Drafts(target));
        HashSet<string> cultures = changed.Select(draft => draft.Culture).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // As the language is written, not the upper case used to compare.
        return target.CultureNames.Keys
            .Concat(now.CultureNames.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(cultures.Contains);
    }

    private static IPermissionResource Document(RewindNeed need) => need.Action switch
    {
        RewindAction.Update => ContentPermissionResource.WithKeys(ActionUpdate.ActionLetter, need.Key!.Value, need.Cultures),
        RewindAction.Publish => ContentPermissionResource.WithKeys(ActionPublish.ActionLetter, need.Key!.Value, need.Cultures),
        RewindAction.Unpublish => ContentPermissionResource.WithKeys(ActionUnpublish.ActionLetter, need.Key!.Value, need.Cultures),
        RewindAction.Move => ContentPermissionResource.WithKeys(ActionMove.ActionLetter, need.Key!.Value),
        RewindAction.New => ContentPermissionResource.WithKeys(ActionNew.ActionLetter, need.Key),
        RewindAction.Restore => ContentPermissionResource.RecycleBin(ActionMove.ActionLetter),
        _ => ContentPermissionResource.WithKeys(ActionDelete.ActionLetter, need.Key!.Value),
    };

    private static IPermissionResource Element(RewindNeed need) => need.Action switch
    {
        RewindAction.Update => ElementPermissionResource.WithKeys(ActionElementUpdate.ActionLetter, need.Key!.Value, need.Cultures),
        RewindAction.Publish => ElementPermissionResource.WithKeys(ActionElementPublish.ActionLetter, need.Key!.Value, need.Cultures),
        RewindAction.Unpublish => ElementPermissionResource.WithKeys(ActionElementUnpublish.ActionLetter, need.Key!.Value, need.Cultures),
        RewindAction.Move => ElementPermissionResource.WithKeys(ActionElementMove.ActionLetter, need.Key!.Value),
        RewindAction.New => ElementPermissionResource.WithKeys(ActionElementNew.ActionLetter, need.Key),
        RewindAction.Restore => ElementPermissionResource.RecycleBin(ActionElementMove.ActionLetter),
        _ => ElementPermissionResource.WithKeys(ActionElementDelete.ActionLetter, need.Key!.Value),
    };

    // Media has no actions to grant, only the folders a user may work in. Its endpoints check the target with the item.
    private static IPermissionResource Media(RewindNeed need) => need.Action switch
    {
        RewindAction.Restore => MediaPermissionResource.RecycleBin(),
        RewindAction.New => MediaPermissionResource.WithKeys(need.Key),
        _ => MediaPermissionResource.WithKeys(need.Key!.Value),
    };
}

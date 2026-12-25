using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Scoping;
using Umbraco.Cms.Core.Services;
using Umbraco.Extensions;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// Reads through Umbraco's own services. Every read completes its own scope: inside a save, a scope that isn't completed
/// would roll the save back. Writing is <see cref="RewindRestorer"/>'s.
/// </summary>
public sealed class RewindContentAccess(
    IContentService documents,
    IElementService elements,
    IMediaService media,
    IIdKeyMap ids,
    IUserService users,
    IEntityService entities,
    ICoreScopeProvider scopes,
    RewindRestorer restorer) : IRewindContentAccess
{
    public IReadOnlyDictionary<Guid, RewindCurrent> Read(
        RewindItemType type,
        IReadOnlyCollection<Guid> keys,
        bool publishedTemplate = true)
    {
        IEnumerable<IContentBase> items = type switch
        {
            RewindItemType.Document => documents.GetByIds(keys),
            RewindItemType.Element => elements.GetByIds(keys),
            RewindItemType.Media => media.GetByIds(keys),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Rewind reads documents, elements and media."),
        };

        var writers = new Dictionary<int, string?>();
        var result = new Dictionary<Guid, RewindCurrent>();
        foreach (IContentBase item in items)
        {
            if (!writers.TryGetValue(item.WriterId, out string? writer))
            {
                writers[item.WriterId] = writer = users.GetProfileById(item.WriterId)?.Name;
            }

            result[item.Key] = new RewindCurrent(
                RewindState.From(
                    item,
                    ParentKey(type, item.ParentId, ids.GetKeyForId),
                    publishedTemplate ? PublishedTemplate(item, documents.GetVersion) : null),
                item.Name ?? string.Empty,
                item.WriterId,
                writer,
                item.Level)
            {
                CreatedAt = item.CreateDate,
                UpdatedAt = item.UpdateDate,
                PublishedAt = PublishedAt(item),
            };
        }

        return result;
    }

    /// <summary>
    /// The template of the published page, null for what has none. Umbraco 19 only fills
    /// <see cref="IContent.PublishTemplateId"/> in on items loaded several at a time from the database, so it is read
    /// from the published version.
    /// </summary>
    internal static int? PublishedTemplate(IContentBase item, Func<int, IContent?> version) =>
        item is IContent { Published: true } page ? version(page.PublishedVersionId)?.TemplateId : null;

    private static Dictionary<string, DateTime> PublishedAt(IContentBase item)
    {
        var dates = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        if (item is not IPublishableContentBase { Published: true } published)
        {
            return dates;
        }

        if (!published.ContentType.VariesByCulture())
        {
            dates[string.Empty] = published.PublishDate ?? published.UpdateDate;
            return dates;
        }

        foreach (ContentCultureInfos info in published.PublishCultureInfos ?? [])
        {
            dates[info.Culture] = info.Date;
        }

        return dates;
    }

    public IRewindItemScope Lock(RewindItemType type)
    {
        var tree = type switch
        {
            RewindItemType.Document => Constants.Locks.ContentTree,
            RewindItemType.Element => Constants.Locks.ElementTree,
            RewindItemType.Media => Constants.Locks.MediaTree,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Rewind writes documents, elements and media."),
        };

        // With a cache of its own, so that everything read after the lock comes from the database.
        ICoreScope scope = scopes.CreateCoreScope(repositoryCacheMode: RepositoryCacheMode.Scoped);
        try
        {
            scope.WriteLock(tree);
            return new ItemScope(scope);
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    public IReadOnlyList<Guid> DescendantKeys(RewindItemType type, Guid key)
    {
        // Elements lie in folders and hold nothing themselves.
        if (type == RewindItemType.Element)
        {
            return [];
        }

        UmbracoObjectTypes kind = type == RewindItemType.Media ? UmbracoObjectTypes.Media : UmbracoObjectTypes.Document;
        if (entities.Get(key, kind) is not { } item)
        {
            return [];
        }

        const int size = 500;
        var keys = new List<Guid>();
        long total;
        var page = 0;
        do
        {
            keys.AddRange(entities.GetPagedDescendants(item.Id, kind, page++, size, out total).Select(found => found.Key));
        }
        while (page * size < total);

        return keys;
    }

    public bool ParentAvailable(RewindItemType type, Guid? parentKey)
    {
        if (parentKey is not { } key)
        {
            return true;
        }

        UmbracoObjectTypes holder = type switch
        {
            RewindItemType.Element => UmbracoObjectTypes.ElementContainer,
            RewindItemType.Media => UmbracoObjectTypes.Media,
            _ => UmbracoObjectTypes.Document,
        };

        return !RewindUndoPlanner.IsBin(key) && entities.Get(key, holder) is ITreeEntity { Trashed: false };
    }

    public Task<RewindRestored> RestoreAsync(
        RewindItemType type,
        Guid key,
        RewindState target,
        IUser admin,
        Func<Task<bool>> mayWrite) => restorer.RestoreAsync(type, key, target, admin, mayWrite);

    public Task<string?> TrashAsync(RewindItemType type, Guid key, IUser admin) => restorer.TrashAsync(type, key, admin);

    /// <summary>
    /// The key of the parent with this id: null for the root, and the bin's own key for an item directly in a bin, as the
    /// bins have no node to look up. A parent that isn't found throws, as it must not read as the root: an undo would
    /// move the item there.
    /// </summary>
    internal static Guid? ParentKey(RewindItemType type, int parentId, Func<int, UmbracoObjectTypes, Attempt<Guid>> keyForId)
    {
        switch (parentId)
        {
            case Constants.System.Root:
                return null;
            case Constants.System.RecycleBinContent:
                return Constants.System.RecycleBinContentKey;
            case Constants.System.RecycleBinMedia:
                return Constants.System.RecycleBinMediaKey;
            case Constants.System.RecycleBinElement:
                return Constants.System.RecycleBinElementKey;
        }

        // An element lies in a folder, not under another element.
        UmbracoObjectTypes parent = type switch
        {
            RewindItemType.Element => UmbracoObjectTypes.ElementContainer,
            RewindItemType.Media => UmbracoObjectTypes.Media,
            _ => UmbracoObjectTypes.Document,
        };

        Attempt<Guid> key = keyForId(parentId, parent);
        return key.Success
            ? key.Result
            : throw new InvalidOperationException($"No key for the parent {parentId} of an item.");
    }

    private sealed class ItemScope(ICoreScope scope) : IRewindItemScope
    {
        public bool Complete() => scope.Complete();

        public void Dispose() => scope.Dispose();
    }
}

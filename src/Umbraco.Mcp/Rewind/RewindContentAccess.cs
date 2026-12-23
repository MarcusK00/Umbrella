using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// Reads through Umbraco's own services. Everything called here completes its own scope: inside a save, a scope that
/// isn't completed would roll the save back.
/// </summary>
public sealed class RewindContentAccess(
    IContentService documents,
    IElementService elements,
    IMediaService media,
    IIdKeyMap ids,
    IUserService users) : IRewindContentAccess
{
    public IReadOnlyDictionary<Guid, RewindCurrent> Read(RewindItemType type, IReadOnlyCollection<Guid> keys)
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
                RewindState.From(item, ParentKey(type, item.ParentId, ids.GetKeyForId)),
                item.Name ?? string.Empty,
                item.WriterId,
                writer,
                item.Level);
        }

        return result;
    }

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
}

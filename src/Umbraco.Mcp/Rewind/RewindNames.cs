using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;

namespace Umbraco.Mcp.Rewind;

/// <summary>The names of what an item refers to. Null when there is nothing with that id or key.</summary>
public interface IRewindNames
{
    Task<string?> TemplateAsync(int id);

    /// <summary>The name of what an item of this type lies under: a document, a media item or, for elements, a folder.</summary>
    string? Parent(RewindItemType type, Guid key);
}

public sealed class RewindNames(ITemplateService templates, IEntityService entities) : IRewindNames
{
    public async Task<string?> TemplateAsync(int id) => (await templates.GetAsync(id))?.Name;

    public string? Parent(RewindItemType type, Guid key) => entities.Get(
        key,
        type switch
        {
            RewindItemType.Element => UmbracoObjectTypes.ElementContainer,
            RewindItemType.Media => UmbracoObjectTypes.Media,
            _ => UmbracoObjectTypes.Document,
        })?.Name;
}

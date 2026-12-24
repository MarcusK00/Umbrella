using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;

namespace Umbraco.Mcp.PointAndAsk;

/// <summary>Finds what has to be edited to change a section.</summary>
public interface IAskOwnerFinder
{
    /// <summary>
    /// The document and property that hold the block, looking at the page and then at its ancestors: a footer often lives
    /// on the front page. Null when it is somewhere else.
    /// </summary>
    (Guid DocumentKey, string PropertyAlias)? Find(Guid blockKey, Guid pageKey);
}

/// <summary>
/// Looks for the block's key as text in the saved values. The value of every block editor holds it, also for a block
/// inside another block, so nothing here depends on how an editor stores its blocks.
/// </summary>
public sealed class AskOwnerFinder(IContentService content) : IAskOwnerFinder
{
    public (Guid DocumentKey, string PropertyAlias)? Find(Guid blockKey, Guid pageKey)
    {
        if (content.GetById(pageKey) is not { } page)
        {
            return null;
        }

        string key = blockKey.ToString("D");
        if (PropertyWith(page, key) is { } own)
        {
            return (page.Key, own);
        }

        foreach (IContent ancestor in content.GetAncestors(page).OrderByDescending(a => a.Level))
        {
            if (PropertyWith(ancestor, key) is { } alias)
            {
                return (ancestor.Key, alias);
            }
        }

        return null;
    }

    private static string? PropertyWith(IContent document, string key) => document.Properties
        .FirstOrDefault(property => property.Values.Any(value =>
            value.EditedValue is string text && text.Contains(key, StringComparison.OrdinalIgnoreCase)))
        ?.Alias;
}

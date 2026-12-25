using Umbraco.Cms.Core.Models;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// Whether a save wrote anything Rewind records, as the item itself tells it. Umbraco announces items it then leaves
/// alone: siblings a sort doesn't move, documents with nothing to save, saves that are cancelled.
/// </summary>
internal static class RewindStored
{
    /// <summary>Call before the write. The result is asked once the write has committed.</summary>
    public static Func<bool> Check(IContentBase item)
    {
        // Umbraco stamps what it stores, unless the caller set the date itself: then the date says nothing.
        var dated = item.IsPropertyDirty(nameof(IContentBase.UpdateDate));
        DateTime updated = item.UpdateDate;
        // A sort announces an item as it was loaded and changes it afterwards. An item that already carries changes is
        // being saved for them, also when something sorts it before the transaction ends.
        var clean = !item.IsDirty();

        return () => (dated || item.UpdateDate != updated) && !(clean && OnlySorted(item));
    }

    // A sort stores an item for its place among its siblings alone, which Rewind doesn't record. A media sort doesn't even
    // sign the item, which would then look newly written by whoever wrote it last.
    private static bool OnlySorted(IContentBase item)
    {
        string[] stored = item.GetWereDirtyProperties().ToArray();

        return stored.Contains(nameof(IContentBase.SortOrder))
            && stored.All(name => name is nameof(IContentBase.SortOrder)
                or nameof(IContentBase.UpdateDate)
                or nameof(IContentBase.WriterId));
    }
}

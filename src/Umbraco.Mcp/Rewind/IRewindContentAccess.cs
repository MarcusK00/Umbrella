namespace Umbraco.Mcp.Rewind;

/// <summary>An item as it is stored now, with what an entry needs to know about it besides its state.</summary>
public sealed record RewindCurrent(RewindState State, string Name, int WriterId, string? WriterName, int Level);

/// <summary>Rewind's way to the items themselves: documents, elements and media.</summary>
public interface IRewindContentAccess
{
    /// <summary>
    /// The stored items with these keys, by key; a key without an item is left out. It only reads, so it can be called
    /// while a save is still running, when it gives the items as they were before the save.
    /// </summary>
    IReadOnlyDictionary<Guid, RewindCurrent> Read(RewindItemType type, IReadOnlyCollection<Guid> keys);
}

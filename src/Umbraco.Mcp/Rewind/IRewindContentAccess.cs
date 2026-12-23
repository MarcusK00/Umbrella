using Umbraco.Cms.Core.Models.Membership;

namespace Umbraco.Mcp.Rewind;

/// <summary>An item as it is stored now, with what an entry needs to know about it besides its state.</summary>
public sealed record RewindCurrent(
    RewindState State,
    string Name,
    int WriterId,
    string? WriterName,
    int Level,
    DateTime UpdatedAt = default);

/// <summary>
/// The transaction one item is checked and restored in. Disposing it without <see cref="Complete"/> takes back everything
/// written inside it.
/// </summary>
public interface IRewindItemScope : IDisposable
{
    /// <summary>Keeps what was written. False when Umbraco will roll it back anyway, as one of its steps gave up.</summary>
    bool Complete();
}

/// <summary>Rewind's way to the items themselves: documents, elements and media.</summary>
public interface IRewindContentAccess
{
    /// <summary>
    /// The stored items with these keys, by key; a key without an item is left out. It only reads, so it can be called
    /// while a save is still running, when it gives the items as they were before the save.
    /// </summary>
    IReadOnlyDictionary<Guid, RewindCurrent> Read(RewindItemType type, IReadOnlyCollection<Guid> keys);

    /// <summary>
    /// Opens a transaction that holds the write lock of the type's tree, so nobody else saves between what is read and
    /// what is written inside it.
    /// </summary>
    IRewindItemScope Lock(RewindItemType type);

    /// <summary>The keys of everything below the item.</summary>
    IReadOnlyList<Guid> DescendantKeys(RewindItemType type, Guid key);

    /// <summary>
    /// Whether an item can be put under this parent: null is the root; false when the parent is missing or in the recycle
    /// bin.
    /// </summary>
    bool ParentAvailable(RewindItemType type, Guid? parentKey);

    /// <summary>
    /// Puts the item back to <paramref name="target"/>. Call it inside <see cref="Lock"/>, and complete that scope only
    /// without an error. The skipped properties could not be put back.
    /// </summary>
    Task<(string? Error, IReadOnlyList<string> SkippedProperties)> RestoreAsync(
        RewindItemType type,
        Guid key,
        RewindState target,
        IUser admin);

    /// <summary>Moves the item to the recycle bin, inside <see cref="Lock"/>. Null when done, else why not.</summary>
    Task<string?> TrashAsync(RewindItemType type, Guid key, IUser admin);
}

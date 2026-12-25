using Umbraco.Cms.Core.Models.Membership;

namespace Umbraco.Mcp.Rewind;

/// <summary>An item as it is stored now, with what an entry needs to know about it besides its state.</summary>
public sealed record RewindCurrent(RewindState State, string Name, int WriterId, string? WriterName, int Level)
{
    public DateTime CreatedAt { get; init; }

    public DateTime UpdatedAt { get; init; }

    /// <summary>When each published language was last published; the empty code for an item that doesn't vary.</summary>
    public IReadOnlyDictionary<string, DateTime> PublishedAt { get; init; } =
        new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// How putting an item back went. <paramref name="Left"/> is the item as it was read back before the commit.
/// <paramref name="Refused"/>: the user may not write it where it now is. Neither a refusal nor an error may be committed.
/// </summary>
public sealed record RewindRestored(
    string? Error,
    IReadOnlyList<string> SkippedProperties,
    RewindState? Left = null,
    bool Refused = false);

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
    /// while a save is still running, when it gives the items as they were before the save. Without
    /// <paramref name="publishedTemplate"/> the published template isn't looked up and is left empty: such a state must
    /// not be compared as a whole.
    /// </summary>
    IReadOnlyDictionary<Guid, RewindCurrent> Read(
        RewindItemType type,
        IReadOnlyCollection<Guid> keys,
        bool publishedTemplate = true);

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
    /// without an error or refusal. <paramref name="mayWrite"/> is asked once the item is where it ends up, before its
    /// content is written.
    /// </summary>
    Task<RewindRestored> RestoreAsync(
        RewindItemType type,
        Guid key,
        RewindState target,
        IUser admin,
        Func<Task<bool>> mayWrite);

    /// <summary>
    /// Moves the item into the recycle bin itself, also from under something that is in it, inside <see cref="Lock"/>.
    /// Null when done, else why not.
    /// </summary>
    Task<string?> TrashAsync(RewindItemType type, Guid key, IUser admin);
}

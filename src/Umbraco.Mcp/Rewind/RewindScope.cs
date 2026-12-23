using Umbraco.Cms.Core.Scoping;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// An item about to be written. <paramref name="Caller"/> is null for background work, where who did it is only known
/// afterwards. <paramref name="Before"/> is null for a new item, and also when <paramref name="Unreadable"/>: then the
/// item had a state that couldn't be read, which must not be mistaken for a new item. <paramref name="Sequence"/> numbers
/// the writes. A save, publish, move or trash is numbered while its tree's write lock is held, so one item's numbers
/// follow the order the writes commit in. A copy is only known once it has committed and is numbered without the lock; it
/// is a new item, so there is no earlier write to order it against.
/// </summary>
public sealed record RewindTouch(
    RewindCaller? Caller,
    RewindCurrent? Before,
    bool Unreadable = false,
    long Sequence = 0);

/// <summary>What one transaction is about to write, kept until it has committed.</summary>
public sealed class RewindBuffer(Action<RewindBuffer>? runNow = null)
{
    private readonly Dictionary<(RewindItemType Type, Guid Key), RewindTouch> _items = new();

    public IReadOnlyDictionary<(RewindItemType Type, Guid Key), RewindTouch> Items => _items;

    public bool Has(RewindItemType type, Guid key) => _items.ContainsKey((type, key));

    /// <summary>Keeps the item. A later write in the same transaction doesn't replace the state from before the first.</summary>
    public void Add(RewindItemType type, Guid key, RewindTouch touch) => _items.TryAdd((type, key), touch);

    /// <summary>Called once items are added: handles them at once when there is no transaction to wait for.</summary>
    public void Filled() => runNow?.Invoke(this);
}

/// <summary>Ties what Rewind collects to the running transaction.</summary>
public interface IRewindScope
{
    /// <summary>
    /// The buffer of the outermost scope. <paramref name="onCommitted"/> of the first call runs once that scope has
    /// committed, and never when it is rolled back.
    /// </summary>
    RewindBuffer Buffer(Action<RewindBuffer> onCommitted);
}

/// <summary>Uses the scope context's enlisted objects, which run after Umbraco's transaction has ended.</summary>
public sealed class RewindScope(ICoreScopeProvider scopes) : IRewindScope
{
    private const string Key = "Umbraco.Mcp.Rewind";

    public RewindBuffer Buffer(Action<RewindBuffer> onCommitted)
    {
        // The "-ed" notifications run after the transaction, without a context.
        if (scopes.Context is not { } context)
        {
            return new RewindBuffer(onCommitted);
        }

        return context.Enlist<RewindBuffer>(
            Key,
            () => new RewindBuffer(),
            (completed, buffer) =>
            {
                if (completed && buffer is not null)
                {
                    onCommitted(buffer);
                }
            })!;
    }
}

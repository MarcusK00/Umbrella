using System.Security.Claims;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Models.Membership;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// What an undo did with one entry. A skipped entry has a <paramref name="Block"/> and a failed one an
/// <paramref name="Error"/>; an undone one has an error only when it couldn't be noted as undone.
/// <paramref name="By"/> names who is behind a block.
/// </summary>
public sealed record RewindOutcome(
    Guid ChangeId,
    string Name,
    RewindBlock Block,
    string? By,
    string? Error,
    IReadOnlyList<string> SkippedProperties);

/// <summary>Whether an entry can be undone now, and what that would do to the live site.</summary>
public sealed record RewindStatus(RewindChange Change, RewindBlock Block, string? By, RewindLive Live);

/// <summary>What an undo did, entry by entry.</summary>
public sealed record RewindUndoResult(
    IReadOnlyList<RewindOutcome> Undone,
    IReadOnlyList<RewindOutcome> Skipped,
    IReadOnlyList<RewindOutcome> Failed);

/// <summary>Undoes what a session changed. Call it outside any scope, as it takes locks of its own.</summary>
public interface IRewindUndoService
{
    /// <summary>
    /// The session's entries, oldest first, with what stands in the way of each; null when there is no such session.
    /// Permissions are only checked on undo.
    /// </summary>
    Task<IReadOnlyList<RewindStatus>?> GetStatusAsync(Guid sessionId);

    /// <summary>
    /// Undoes the entries in <paramref name="changeIds"/>, or the whole session when null. <paramref name="force"/> undoes
    /// past other people's edits, and only counts for exactly one entry. Null when there is no such session.
    /// </summary>
    Task<RewindUndoResult?> UndoAsync(
        ClaimsPrincipal principal,
        IUser admin,
        Guid sessionId,
        IReadOnlyCollection<Guid>? changeIds,
        bool force);
}

/// <summary>
/// Undoes one item at a time, each in its own transaction: the tree is locked, the item is read and checked, restored,
/// and the transaction is completed only when every step succeeded. The recorder, which has a lock of its own, is only
/// called between those transactions.
/// </summary>
public sealed class RewindUndoService(
    IRewindRepository repository,
    IRewindContentAccess content,
    IRewindPermissions permissions,
    RewindRecorder recorder,
    ILogger<RewindUndoService> logger) : IRewindUndoService
{
    public Task<IReadOnlyList<RewindStatus>?> GetStatusAsync(Guid sessionId)
    {
        if (!repository.IsReady || repository.GetSession(sessionId) is null)
        {
            return Task.FromResult<IReadOnlyList<RewindStatus>?>(null);
        }

        IReadOnlyList<RewindChange> changes = repository.GetChanges(sessionId);
        IReadOnlyDictionary<Guid, RewindCurrent> current = ReadAll(changes);

        // As if the items that can be put back had been, each before the ones that need it.
        var restored = new HashSet<Guid>();
        var leaving = new HashSet<Guid>();
        var statuses = new Dictionary<Guid, RewindStatus>();
        var pending = RewindUndoPlanner.Order(changes, current).ToList();
        bool progressed;
        do
        {
            progressed = false;
            foreach (RewindChange change in pending.ToArray())
            {
                RewindCurrent? item = current.GetValueOrDefault(change.ItemKey);
                (RewindBlock block, string? by) = Check(change, item, changes, force: false, restored, leaving);
                RewindState? target = item is null ? null : RewindUndoPlanner.Target(change);
                // Only what can be undone, forced or not, changes anything on the site.
                var possible = block == RewindBlock.None || RewindUndoPlanner.CanForce(block);
                statuses[change.Id] = new RewindStatus(
                    change,
                    block,
                    by,
                    possible && item is not null && (target is not null || change.What.HasFlag(RewindWhat.Created))
                        ? RewindUndoPlanner.Live(target, item)
                        : RewindLive.None);
                if (block == RewindBlock.ParentGone)
                {
                    continue;
                }

                pending.Remove(change);
                if (block != RewindBlock.None || target is null || item is null)
                {
                    continue;
                }

                progressed = true;
                if (item.State.Trashed && !target.Trashed)
                {
                    restored.Add(change.ItemKey);
                    restored.UnionWith(content.DescendantKeys(change.ItemType, change.ItemKey));
                }

                if (item.State.ParentKey != target.ParentKey)
                {
                    leaving.Add(change.ItemKey);
                    leaving.UnionWith(content.DescendantKeys(change.ItemType, change.ItemKey));
                }
            }
        }
        while (progressed && pending.Count > 0);

        return Task.FromResult<IReadOnlyList<RewindStatus>?>(changes.Select(change => statuses[change.Id]).ToList());
    }

    public async Task<RewindUndoResult?> UndoAsync(
        ClaimsPrincipal principal,
        IUser admin,
        Guid sessionId,
        IReadOnlyCollection<Guid>? changeIds,
        bool force)
    {
        if (!repository.IsReady || repository.GetSession(sessionId) is null)
        {
            return null;
        }

        var run = new Run(principal, admin, sessionId, force && changeIds?.Count == 1)
        {
            Session = repository.GetChanges(sessionId),
        };
        List<RewindChange> selected = run.Session
            .Where(change => changeIds is null || changeIds.Contains(change.Id))
            .ToList();

        var outcomes = new Dictionary<Guid, RewindOutcome>();
        var pending = RewindUndoPlanner.Order(selected, ReadAll(selected)).ToList();
        bool progressed;
        do
        {
            // What had no parent, or was refused, may work once another item is back.
            progressed = false;
            foreach (RewindChange change in pending.ToArray())
            {
                RewindOutcome outcome = await UndoAsync(run, change);
                outcomes[change.Id] = outcome;
                var undone = run.Undone.Contains(change.Id);
                if (!undone && (outcome.Block == RewindBlock.ParentGone || outcome.Error is not null))
                {
                    continue;
                }

                pending.Remove(change);
                progressed |= undone;
            }
        }
        while (progressed && pending.Count > 0);

        List<RewindOutcome> all = selected.Select(change => outcomes[change.Id]).ToList();
        return new RewindUndoResult(
            all.Where(outcome => run.Undone.Contains(outcome.ChangeId)).ToList(),
            all.Where(outcome => outcome.Block != RewindBlock.None).ToList(),
            all.Where(outcome => outcome.Block == RewindBlock.None && !run.Undone.Contains(outcome.ChangeId)).ToList());
    }

    private async Task<RewindOutcome> UndoAsync(Run run, RewindChange change)
    {
        // Read again once the session is closed: a change still being recorded then is in the newer copy.
        change = run.Session.FirstOrDefault(entry => entry.Id == change.Id) ?? change;
        RewindOutcome? outcome = await AttemptAsync(run, change);
        if (outcome is null)
        {
            // Something is about to change: close the session, outside the item's transaction, and check again.
            if (!recorder.CloseSession(run.SessionId))
            {
                return Failed(change, "The session could not be closed, so nothing was changed.");
            }

            run.Closed = true;
            run.Session = repository.GetChanges(run.SessionId);
            change = run.Session.FirstOrDefault(entry => entry.Id == change.Id) ?? change;
            outcome = (await AttemptAsync(run, change))!;
        }

        if (run.Undone.Contains(change.Id)
            && !recorder.MarkUndone(run.SessionId, change.ItemType, change.ItemKey, run.Admin.Name ?? string.Empty))
        {
            return outcome with { Error = "The item was undone, but that could not be noted." };
        }

        return outcome;
    }

    // One item in one transaction. Null when the item can be undone but the session is still open.
    private async Task<RewindOutcome?> AttemptAsync(Run run, RewindChange change)
    {
        // Settled without looking at the item.
        RewindBlock settled = RewindUndoPlanner.Check(change, null, false, true);
        if (settled is RewindBlock.AlreadyUndone or RewindBlock.NotSupported)
        {
            return Skipped(change, settled, settled == RewindBlock.AlreadyUndone ? change.UndoneBy : null);
        }

        try
        {
            using IRewindItemScope scope = content.Lock(change.ItemType);

            RewindCurrent? current = content.Read(change.ItemType, [change.ItemKey]).GetValueOrDefault(change.ItemKey);
            (RewindBlock block, string? by) = Check(change, current, run.Session, run.Force, null, null);
            if (block != RewindBlock.None || current is null)
            {
                scope.Complete();
                return Skipped(change, block, by);
            }

            // A created item that is in the bin already needs no write.
            var created = change.What.HasFlag(RewindWhat.Created);
            var write = !(created && current.State.Trashed);
            RewindState? target = RewindUndoPlanner.Target(change);
            if (write && !await permissions.AllowedAsync(run.Principal, change, current, target))
            {
                scope.Complete();
                return Skipped(change, RewindBlock.NoPermission, null);
            }

            if (!run.Closed)
            {
                scope.Complete();
                return null;
            }

            string? error = null;
            IReadOnlyList<string> skipped = [];
            if (write && created)
            {
                error = await content.TrashAsync(change.ItemType, change.ItemKey, run.Admin);
            }
            else if (write)
            {
                (error, skipped) = await content.RestoreAsync(change.ItemType, change.ItemKey, target!, run.Admin);
            }

            if (error is not null)
            {
                return Failed(change, error);
            }

            if (!scope.Complete())
            {
                return Failed(change, "Umbraco rolled the change back. The log says why.");
            }

            run.Undone.Add(change.Id);
            return new RewindOutcome(change.Id, change.Name, RewindBlock.None, null, null, skipped);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Rewind could not undo the change to {Type} {Key}.", change.ItemType, change.ItemKey);
            return Failed(change, ex.Message);
        }
    }

    // The planner's answer for one item. In a simulation, restored and leaving stand for what earlier steps would do.
    private (RewindBlock Block, string? By) Check(
        RewindChange change,
        RewindCurrent? current,
        IReadOnlyList<RewindChange> session,
        bool force,
        IReadOnlySet<Guid>? restored,
        IReadOnlySet<Guid>? leaving)
    {
        (bool holds, string? holder) = HoldsOthersItems(change, current, session, leaving);
        var parentAvailable = current is null || ParentAvailable(change, current, restored);
        RewindBlock block = RewindUndoPlanner.Check(change, current, holds, parentAvailable);

        if (force && RewindUndoPlanner.CanForce(block))
        {
            // The same checks, as if nobody else had been there.
            block = RewindUndoPlanner.Check(
                change with { EditedInBetweenBy = null, Fingerprint = current!.State.Fingerprint() },
                current,
                holds,
                parentAvailable);
        }

        var by = block switch
        {
            RewindBlock.AlreadyUndone => change.UndoneBy,
            RewindBlock.EditedSince => current?.WriterName,
            RewindBlock.EditedInBetween => change.EditedInBetweenBy,
            RewindBlock.HoldsOthersItems => holder,
            _ => null,
        };

        return (block, by);
    }

    private bool ParentAvailable(RewindChange change, RewindCurrent current, IReadOnlySet<Guid>? restored)
    {
        if (RewindUndoPlanner.Target(change) is not { } target)
        {
            return true;
        }

        // Only the bin itself can be moved to; an item can stay where it already is inside it.
        if (target.Trashed)
        {
            return RewindUndoPlanner.IsBin(target.ParentKey) || target.ParentKey == current.State.ParentKey;
        }

        return content.ParentAvailable(change.ItemType, target.ParentKey)
            || (target.ParentKey is { } parent && restored?.Contains(parent) == true);
    }

    // Whether moving an item to the bin would take along something others have made or edited. That is so for an item
    // the session created, and for one it took out of the bin: there, what came out with it goes back with it.
    private (bool Holds, string? By) HoldsOthersItems(
        RewindChange change,
        RewindCurrent? current,
        IReadOnlyList<RewindChange> session,
        IReadOnlySet<Guid>? leaving)
    {
        var created = change.What.HasFlag(RewindWhat.Created);
        if (current is null or { State.Trashed: true }
            || !RewindUndoPlanner.Supported(change.ItemType)
            || !(created || RewindUndoPlanner.Target(change) is { Trashed: true }))
        {
            return (false, null);
        }

        Guid[] below = content.DescendantKeys(change.ItemType, change.ItemKey)
            .Where(key => leaving?.Contains(key) != true)
            .ToArray();
        if (below.Length == 0)
        {
            return (false, null);
        }

        Dictionary<Guid, RewindChange> ours = session
            .Where(entry => entry.ItemType == change.ItemType
                && (!created || entry.What.HasFlag(RewindWhat.Created))
                && entry.UndoneAt is null)
            .ToDictionary(entry => entry.ItemKey);
        IReadOnlyDictionary<Guid, RewindCurrent> items = content.Read(change.ItemType, below);
        foreach (Guid key in below)
        {
            RewindCurrent? item = items.GetValueOrDefault(key);
            if (!ours.TryGetValue(key, out RewindChange? entry))
            {
                // Under a created item nothing else belongs; what came out of the bin was last written before that.
                if (created || item?.UpdatedAt > change.FirstAt)
                {
                    return (true, item?.WriterName);
                }
            }
            else if (entry.EditedInBetweenBy is { } between)
            {
                return (true, between);
            }
            else if (item is not null && entry.Fingerprint != item.State.Fingerprint())
            {
                return (true, item.WriterName);
            }
        }

        return (false, null);
    }

    private IReadOnlyDictionary<Guid, RewindCurrent> ReadAll(IReadOnlyCollection<RewindChange> changes) =>
        changes
            .Where(change => RewindUndoPlanner.Supported(change.ItemType))
            .GroupBy(change => change.ItemType)
            .SelectMany(type => content.Read(type.Key, type.Select(change => change.ItemKey).Distinct().ToArray()))
            .ToDictionary(item => item.Key, item => item.Value);

    private static RewindOutcome Skipped(RewindChange change, RewindBlock block, string? by) =>
        new(change.Id, change.Name, block, by, null, []);

    private static RewindOutcome Failed(RewindChange change, string error) =>
        new(change.Id, change.Name, RewindBlock.None, null, error, []);

    /// <summary>One call of <see cref="UndoAsync(ClaimsPrincipal, IUser, Guid, IReadOnlyCollection{Guid}?, bool)"/>.</summary>
    private sealed record Run(ClaimsPrincipal Principal, IUser Admin, Guid SessionId, bool Force)
    {
        public required IReadOnlyList<RewindChange> Session { get; set; }

        public bool Closed { get; set; }

        /// <summary>The ids of the entries undone so far.</summary>
        public HashSet<Guid> Undone { get; } = [];
    }
}

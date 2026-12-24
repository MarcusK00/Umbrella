using System.Security.Claims;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models.Membership;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// What an undo did with one entry. A skipped entry has a <paramref name="Block"/> and a failed one an
/// <paramref name="Error"/>; an undone one has an error only when something failed after the item was put back.
/// <paramref name="By"/> names who is behind a block, and <paramref name="ByUserId"/> is who that is, where it was read
/// from an item and not kept as a name alone. <paramref name="LaterBy"/> is given where the block is about an edit during
/// the session and the item was written again afterwards: who wrote it last, empty when that has no name.
/// </summary>
public sealed record RewindOutcome(
    Guid ChangeId,
    string Name,
    RewindBlock Block,
    string? By,
    string? Error,
    IReadOnlyList<string> SkippedProperties,
    int? ByUserId = null,
    string? LaterBy = null,
    int? LaterByUserId = null);

/// <summary>
/// Whether an entry can be undone now, and what that would do to the live site. An <paramref name="Error"/> means the
/// item couldn't be looked at. <paramref name="ByUserId"/> is who <paramref name="By"/> names, where that was read from
/// an item and not kept as a name alone. <paramref name="StateHash"/> stands for the item as it is now, and is only given
/// where the block can be forced; it holds none of the item's content. <paramref name="LaterBy"/> is as for
/// <see cref="RewindOutcome"/>.
/// </summary>
public sealed record RewindStatus(
    RewindChange Change,
    RewindBlock Block,
    string? By,
    RewindLive Live,
    string? Error = null,
    int? ByUserId = null,
    string? StateHash = null,
    string? LaterBy = null,
    int? LaterByUserId = null);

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
    /// past other people's edits, and only counts for exactly one entry. With the status' <paramref name="stateHash"/>,
    /// a forced undo skips an item that was written since that status. Null when there is no such session.
    /// </summary>
    Task<RewindUndoResult?> UndoAsync(
        ClaimsPrincipal principal,
        IUser admin,
        Guid sessionId,
        IReadOnlyCollection<Guid>? changeIds,
        bool force,
        string? stateHash = null);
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
        // The items as they are, and as the steps looked at so far would leave them. Nothing is written here.
        var stored = new RewindView(content, logger, Items(changes));
        var ahead = new RewindView(content, logger, Items(changes));
        var done = new HashSet<Guid>();
        var others = new RewindOthers(ahead, changes, done, new Dictionary<(RewindItemType, Guid), DateTime>());
        IReadOnlyDictionary<Guid, RewindCurrent> current = ReadAll(ahead, changes);

        var statuses = new Dictionary<Guid, RewindStatus>();
        var pending = RewindUndoPlanner.Order(changes, current).ToList();
        bool progressed;
        do
        {
            progressed = false;
            foreach (RewindChange change in pending.ToArray())
            {
                if (change.UndoneAt is null && ahead.Errors.TryGetValue((change.ItemType, change.ItemKey), out var error))
                {
                    statuses[change.Id] = new RewindStatus(change, RewindBlock.None, null, RewindLive.None, error);
                    pending.Remove(change);
                    continue;
                }

                var known = current.ContainsKey(change.ItemKey);
                RewindCurrent? item = known ? ahead.Get(change.ItemType, change.ItemKey) : null;
                (RewindBlock block, string? by, int? byUserId) = Check(change, item, ahead, others, force: false);
                (string? laterBy, int? laterByUserId) = Later(change, block, item);
                statuses[change.Id] = new RewindStatus(
                    change,
                    block,
                    by,
                    Live(change, block, current, stored),
                    ByUserId: byUserId,
                    // Of the item as it is stored, which is what a forced undo of this entry alone finds.
                    StateHash: RewindUndoPlanner.CanForce(block)
                        ? current.GetValueOrDefault(change.ItemKey)?.State.Fingerprint()
                        : null,
                    LaterBy: laterBy,
                    LaterByUserId: laterByUserId);
                if (MayClear(block))
                {
                    continue;
                }

                pending.Remove(change);
                if (block == RewindBlock.None && item is not null)
                {
                    Foresee(change, item, ahead, others);
                    done.Add(change.Id);
                    progressed = true;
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
        bool force,
        string? stateHash = null)
    {
        if (!repository.IsReady || repository.GetSession(sessionId) is null)
        {
            return null;
        }

        var run = new Run(principal, admin, sessionId, force && changeIds?.Count == 1)
        {
            Session = repository.GetChanges(sessionId),
            StateHash = stateHash,
        };
        List<RewindChange> selected = run.Session
            .Where(change => changeIds is null || changeIds.Contains(change.Id))
            .ToList();
        List<RewindOutcome> unknown = (changeIds ?? [])
            .Distinct()
            .Where(id => selected.All(change => change.Id != id))
            .Select(id => new RewindOutcome(
                id, string.Empty, RewindBlock.None, null, "This change isn't part of the session.", []))
            .ToList();

        var outcomes = new Dictionary<Guid, RewindOutcome>();
        var view = new RewindView(content, logger);
        var pending = RewindUndoPlanner.Order(selected, ReadAll(view, selected)).ToList();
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
                if (!undone && (MayClear(outcome.Block) || outcome.Error is not null))
                {
                    continue;
                }

                pending.Remove(change);
                progressed |= undone;
            }
        }
        while (progressed && pending.Count > 0);

        List<RewindOutcome> all = selected.Select(change => outcomes[change.Id]).Concat(unknown).ToList();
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

        // Set once the transaction has nothing left to do but commit.
        var completed = false;
        var wrote = false;
        RewindState? left = null;
        IReadOnlyList<string> skipped = [];
        try
        {
            using (IRewindItemScope scope = content.Lock(change.ItemType))
            {
                // Only for what is read before this attempt writes.
                var view = new RewindView(content, logger, Items(run.Session));
                RewindCurrent? current = view.Get(change.ItemType, change.ItemKey);
                if (view.Errors.TryGetValue((change.ItemType, change.ItemKey), out var unreadable))
                {
                    return Failed(change, unreadable);
                }

                var others = new RewindOthers(view, run.Session, run.Undone, run.UpdatedBefore);
                (RewindBlock block, string? by, int? byUserId) = Check(change, current, view, others, run.Force);
                if (block != RewindBlock.None || current is null)
                {
                    scope.Complete();
                    return Skipped(change, block, by, byUserId, current);
                }

                // A created item that is in the bin already needs no write.
                var created = change.What.HasFlag(RewindWhat.Created);
                var write = !(created && others.InBin(change, current));
                RewindState? target = RewindUndoPlanner.Target(change);
                if (write && !await permissions.AllowedAsync(
                    run.Principal, run.Admin, change, current, target, RewindStage.BeforePlacing))
                {
                    scope.Complete();
                    return Skipped(change, RewindBlock.NoPermission, null);
                }

                // Written since the caller looked: the force was for what they saw, so only what needs none goes ahead.
                // After the permissions, so that somebody who may not undo learns nothing from the hash they sent.
                RewindOutcome? stale = null;
                if (run.Force && run.StateHash is { } seen && current.State.Fingerprint() != seen)
                {
                    (block, by, byUserId) = Check(change, current, view, others, force: false);
                    if (block != RewindBlock.None)
                    {
                        stale = Skipped(change, block, by, byUserId, current);
                    }
                }

                // A restore asks for more permissions once the item is placed. Those come first too, so there what is
                // stale is only said after them, and the scope takes the placing back.
                var restores = write && !created;
                if (stale is not null && !restores)
                {
                    scope.Complete();
                    return stale;
                }

                if (!run.Closed)
                {
                    scope.Complete();
                    return null;
                }

                if (write && (target is null
                    || target.ParentKey != current.State.ParentKey
                    || target.Trashed != current.State.Trashed))
                {
                    Remember(run, view, change, current);
                }

                // From here on things are written, so what the view has read no longer holds.
                view.Retire();
                string? error = null;
                if (write && created)
                {
                    error = await content.TrashAsync(change.ItemType, change.ItemKey, run.Admin);
                }
                else if (write)
                {
                    var allowed = true;
                    RewindRestored restored = await content.RestoreAsync(
                        change.ItemType,
                        change.ItemKey,
                        target!,
                        run.Admin,
                        async () =>
                        {
                            allowed = await permissions.AllowedAsync(
                                run.Principal, run.Admin, change, current, target, RewindStage.AfterPlacing);
                            return allowed && stale is null;
                        });
                    // Leaving the scope incomplete takes back the move.
                    if (!allowed)
                    {
                        return Skipped(change, RewindBlock.NoPermission, null);
                    }

                    if (stale is not null && restored.Error is null)
                    {
                        return stale;
                    }

                    (error, skipped, left) = (restored.Error, restored.SkippedProperties, restored.Left);
                }

                if (error is not null)
                {
                    return Failed(change, error);
                }

                if (!scope.Complete())
                {
                    return Failed(change, "Umbraco rolled the change back. The log says why.");
                }

                completed = true;
                wrote = write;
            }

            // Only now is it committed.
            run.Undone.Add(change.Id);
            return new RewindOutcome(change.Id, change.Name, RewindBlock.None, null, null, skipped);
        }
        catch (Exception ex)
        {
            logger.LogError(
                "Rewind could not undo the change to {Type} {Key}. {Failure}",
                change.ItemType, change.ItemKey, RewindLog.Describe(ex));
            if (completed && (!wrote || Landed(change, left)))
            {
                run.Undone.Add(change.Id);
                return new RewindOutcome(
                    change.Id,
                    change.Name,
                    RewindBlock.None,
                    null,
                    $"The item was undone, but then something failed ({ex.GetType().Name}).",
                    skipped);
            }

            return Failed(change, $"The item could not be undone ({ex.GetType().Name}).");
        }
    }

    // Whether the item is as the completed scope left it, null for moved to the bin, for when ending the scope failed.
    private bool Landed(RewindChange change, RewindState? left)
    {
        if (new RewindView(content, logger).Get(change.ItemType, change.ItemKey) is not { } now)
        {
            return false;
        }

        var none = new HashSet<string>();
        return left is null
            ? RewindUndoPlanner.IsBin(now.State.ParentKey)
            : RewindUndoPlanner.NotRestored(left, now.State, none, none).Count == 0;
    }

    // A move writes everything below the item too, so when they were last written is kept from before it.
    private static void Remember(Run run, RewindView view, RewindChange change, RewindCurrent current)
    {
        run.UpdatedBefore.TryAdd((change.ItemType, change.ItemKey), current.UpdatedAt);
        IReadOnlyList<Guid> below = view.Descendants(change.ItemType, change.ItemKey);
        foreach ((Guid key, RewindCurrent item) in view.Read(change.ItemType, below))
        {
            run.UpdatedBefore.TryAdd((change.ItemType, key), item.UpdatedAt);
        }
    }

    // The items whose whole state is compared; a view reads the others without their published template.
    private static IEnumerable<(RewindItemType, Guid)> Items(IEnumerable<RewindChange> changes) =>
        changes.Select(change => (change.ItemType, change.ItemKey));

    // Blocks that undoing another entry can lift: the old parent comes back, or what was in the way moves out.
    private static bool MayClear(RewindBlock block) =>
        block is RewindBlock.ParentGone or RewindBlock.HoldsOthersItems;

    // The planner's answer for one item.
    private static (RewindBlock Block, string? By, int? ByUserId) Check(
        RewindChange change,
        RewindCurrent? current,
        RewindView view,
        RewindOthers others,
        bool force)
    {
        (bool holds, string? holder, int? holderId) = others.Held(change, current);
        var parentAvailable = current is null || ParentAvailable(change, current, view);
        var inBin = current is not null && change.What.HasFlag(RewindWhat.Created) && others.InBin(change, current);
        RewindBlock block = RewindUndoPlanner.Check(change, current, holds, parentAvailable, inBin);

        if (force && RewindUndoPlanner.CanForce(block))
        {
            // The same checks, as if nobody else had been there.
            block = RewindUndoPlanner.Check(
                change with { EditedInBetweenBy = null, Fingerprint = current!.State.Fingerprint() },
                current,
                holds,
                parentAvailable,
                inBin);
        }

        (string? by, int? byUserId) = block switch
        {
            RewindBlock.AlreadyUndone => (change.UndoneBy, null),
            RewindBlock.EditedSince => (current?.WriterName, current?.WriterId),
            RewindBlock.EditedInBetween => (change.EditedInBetweenBy, null),
            RewindBlock.HoldsOthersItems => (holder, holderId),
            _ => ((string?)null, (int?)null),
        };

        return (block, by, byUserId);
    }

    // Who wrote the item after the session, where the block is about who wrote it during the session: undoing past that
    // block overwrites both. Empty for a writer without a name, null when nobody wrote it since.
    private static (string? By, int? ByUserId) Later(RewindChange change, RewindBlock block, RewindCurrent? current) =>
        block == RewindBlock.EditedInBetween && current is not null && change.Fingerprint != current.State.Fingerprint()
            ? (current.WriterName ?? string.Empty, current.WriterId)
            : (null, null);

    private static bool ParentAvailable(RewindChange change, RewindCurrent current, RewindView view)
    {
        if (RewindUndoPlanner.Target(change) is not { } target)
        {
            return true;
        }

        // Only the bin itself can be moved to; an item can stay where it already is inside it.
        if (target.Trashed)
        {
            return RewindUndoPlanner.IsBin(target.ParentKey)
                || (target.ParentKey == current.State.ParentKey && current.State.Trashed);
        }

        return view.ParentAvailable(change.ItemType, target.ParentKey);
    }

    // What undoing only this entry would do to the site as it is.
    private static RewindLive Live(
        RewindChange change,
        RewindBlock block,
        IReadOnlyDictionary<Guid, RewindCurrent> current,
        RewindView stored)
    {
        // Only what can be undone, forced or not, changes anything on the site.
        if ((block != RewindBlock.None && !RewindUndoPlanner.CanForce(block))
            || !current.TryGetValue(change.ItemKey, out RewindCurrent? now))
        {
            return RewindLive.None;
        }

        RewindState? target = RewindUndoPlanner.Target(change);
        return target is null && !change.What.HasFlag(RewindWhat.Created)
            ? RewindLive.None
            : RewindUndoPlanner.Live(
                target,
                now,
                stored.Reach(change.ItemType, now.State.ParentKey),
                target is null ? null : stored.Reach(change.ItemType, target.ParentKey));
    }

    // Leaves the view as undoing the entry would, for the entries looked at after it.
    private static void Foresee(RewindChange change, RewindCurrent item, RewindView view, RewindOthers others)
    {
        RewindState state;
        if (change.What.HasFlag(RewindWhat.Created))
        {
            if (others.InBin(change, item))
            {
                return;
            }

            state = item.State with { Trashed = true, ParentKey = Bin(change.ItemType) };
        }
        else if (RewindUndoPlanner.Target(change) is { } target)
        {
            // A media item's values aren't restored.
            state = change.ItemType == RewindItemType.Media
                ? item.State with { ParentKey = target.ParentKey, Trashed = target.Trashed }
                : target;
        }
        else
        {
            return;
        }

        var publishes = state is { Published: true, Trashed: false }
            && (item.State.Trashed || !state.PublishedPartEquals(item.State));
        IReadOnlyList<Guid> below = view.Descendants(change.ItemType, change.ItemKey);
        view.Set(change.ItemType, change.ItemKey, item with
        {
            State = state,
            // Published now, so after anything the session did.
            PublishedAt = publishes
                ? RewindUndoPlanner.PublishedLanguages(state)
                    .ToDictionary(culture => culture, _ => DateTime.MaxValue, StringComparer.OrdinalIgnoreCase)
                : item.PublishedAt,
        });
        if (item.State.Trashed == state.Trashed)
        {
            return;
        }

        foreach ((Guid key, RewindCurrent child) in view.Read(change.ItemType, below))
        {
            view.Set(change.ItemType, key, child with { State = child.State with { Trashed = state.Trashed } });
        }
    }

    private static Guid Bin(RewindItemType type) => type switch
    {
        RewindItemType.Media => Constants.System.RecycleBinMediaKey,
        RewindItemType.Element => Constants.System.RecycleBinElementKey,
        _ => Constants.System.RecycleBinContentKey,
    };

    private static Dictionary<Guid, RewindCurrent> ReadAll(RewindView view, IReadOnlyCollection<RewindChange> changes) =>
        changes
            .Where(change => RewindUndoPlanner.Supported(change.ItemType))
            .GroupBy(change => change.ItemType)
            .SelectMany(type => view.Read(type.Key, type.Select(change => change.ItemKey).Distinct().ToArray()))
            .ToDictionary(item => item.Key, item => item.Value);

    private static RewindOutcome Skipped(
        RewindChange change,
        RewindBlock block,
        string? by,
        int? byUserId = null,
        RewindCurrent? current = null)
    {
        (string? laterBy, int? laterByUserId) = Later(change, block, current);
        return new RewindOutcome(change.Id, change.Name, block, by, null, [], byUserId, laterBy, laterByUserId);
    }

    private static RewindOutcome Failed(RewindChange change, string error) =>
        new(change.Id, change.Name, RewindBlock.None, null, error, []);

    /// <summary>One call of <see cref="UndoAsync(ClaimsPrincipal, IUser, Guid, IReadOnlyCollection{Guid}?, bool)"/>.</summary>
    private sealed record Run(ClaimsPrincipal Principal, IUser Admin, Guid SessionId, bool Force)
    {
        public required IReadOnlyList<RewindChange> Session { get; set; }

        public bool Closed { get; set; }

        /// <summary>For a forced undo: the item as the caller saw it, from <see cref="RewindStatus.StateHash"/>.</summary>
        public string? StateHash { get; init; }

        /// <summary>The ids of the entries undone so far.</summary>
        public HashSet<Guid> Undone { get; } = [];

        /// <summary>When items moved by this call were last written before it.</summary>
        public Dictionary<(RewindItemType Type, Guid Key), DateTime> UpdatedBefore { get; } = new();
    }
}

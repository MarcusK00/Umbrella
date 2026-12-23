using System.Security.Claims;
using Microsoft.Extensions.Logging;

namespace Umbraco.Mcp.Rewind;

public enum RewindCompareStatus { Found, NotFound, Forbidden }

/// <summary>A comparison, or why there is none. Name and differences are only given when it was found.</summary>
public sealed record RewindComparison(RewindCompareStatus Status, string Name, IReadOnlyList<RewindDifference> Differences)
{
    public static readonly RewindComparison NotFound = new(RewindCompareStatus.NotFound, string.Empty, []);

    public static readonly RewindComparison Forbidden = new(RewindCompareStatus.Forbidden, string.Empty, []);
}

/// <summary>
/// Sets an entry's snapshot against the item as it is now, for a user who may read that item. A parent is only named to a
/// user who may read it too.
/// </summary>
public sealed class RewindComparer(
    IRewindContentAccess content,
    IRewindPermissions permissions,
    IRewindNames names,
    ILogger<RewindComparer> logger)
{
    public async Task<RewindComparison> CompareAsync(ClaimsPrincipal principal, RewindChange change)
    {
        RewindItemType type = change.ItemType;
        if (!RewindUndoPlanner.Supported(type))
        {
            return RewindComparison.NotFound;
        }

        RewindCurrent? current;
        try
        {
            current = content.Read(type, [change.ItemKey]).GetValueOrDefault(change.ItemKey);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Rewind could not read {Type} {Key} to compare it. {Failure}",
                type, change.ItemKey, RewindLog.Describe(ex));
            return RewindComparison.NotFound;
        }

        if (current is null)
        {
            return RewindComparison.NotFound;
        }

        // Before the snapshot is even read.
        if (!await permissions.MayReadAsync(principal, type, change.ItemKey))
        {
            return RewindComparison.Forbidden;
        }

        if (change.Snapshot is not { } json || RewindState.FromJson(json) is not { } before)
        {
            return RewindComparison.NotFound;
        }

        RewindState now = current.State;
        var templates = new Dictionary<int, string>();
        foreach (var id in new[] { before.TemplateId, now.TemplateId, before.PublishedTemplateId, now.PublishedTemplateId }
            .OfType<int>()
            .Distinct())
        {
            templates[id] = await names.TemplateAsync(id) ?? id.ToString();
        }

        var parents = new Dictionary<Guid, string?>();
        if (before.ParentKey != now.ParentKey)
        {
            foreach (Guid key in new[] { before.ParentKey, now.ParentKey }.OfType<Guid>())
            {
                if (!RewindUndoPlanner.IsBin(key) && await permissions.MayReadParentAsync(principal, type, key))
                {
                    parents[key] = names.Parent(type, key);
                }
            }
        }

        return new RewindComparison(
            RewindCompareStatus.Found,
            current.Name,
            RewindDifferences.Between(before, now, id => templates[id], key => parents.GetValueOrDefault(key)));
    }
}

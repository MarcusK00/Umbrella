using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.ApiUser;
using Umbraco.Mcp.Detection;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Api;

/// <summary>
/// The AI sessions Rewind recorded, and undoing them. For people only: an API user gets 403, as these show who edited
/// what and undo writes as the caller.
/// </summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("mcp")]
[ApiExplorerSettings(GroupName = "MCP")]
[Authorize(Policy = AuthorizationPolicies.BackOfficeAccess)]
public sealed class McpSessionsController(
    IRewindRepository repository,
    IRewindUndoService undo,
    RewindComparer comparer,
    IMcpApiUserDirectory apiUsers,
    IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
    IRewindPermissions permissions,
    IOptions<RewindOptions> options,
    IEnumerable<IMcpProductDetector> products) : ManagementApiControllerBase
{
    private const int MaxTake = 100;
    private const int MaxSearch = 100;
    private const string DeletedUser = "Deleted user";

    private IUser? Person =>
        backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser is { Kind: UserKind.Default } user ? user : null;

    // As the cleanup job reads the setting.
    private int RetentionDays => Math.Max(1, options.Value.RetentionDays);

    // Names only: Enum.TryParse would also take a number.
    private static bool TryParse<TEnum>(string? text, out TEnum? value)
        where TEnum : struct, Enum
    {
        value = null;
        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        foreach (TEnum candidate in Enum.GetValues<TEnum>())
        {
            if (string.Equals(candidate.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                value = candidate;
                return true;
            }
        }

        return false;
    }

    private BadRequestObjectResult Refused(string detail) =>
        BadRequest(new ProblemDetails { Title = "The sessions could not be listed.", Detail = detail });

    /// <summary>
    /// One page of sessions, newest last change first; <paramref name="take"/> is kept within 1 to 100. The other
    /// parameters filter, as <see cref="RewindSessionFilter"/> says: <paramref name="kind"/> is created, edited, published
    /// or moved, and <paramref name="status"/> all, notUndone, partlyUndone or undone. 400 for another one of either, or a
    /// search of more than 100 characters.
    /// </summary>
    [HttpGet("sessions")]
    [MapToApiVersion("1.0")]
    [Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
    [ProducesResponseType(typeof(McpSessionList), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetSessions(
        int skip = 0,
        int take = 20,
        Guid? userKey = null,
        string? search = null,
        string? kind = null,
        string? status = null,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null)
    {
        if (Person is null)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        search = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (search?.Length > MaxSearch)
        {
            return Refused($"A search is at most {MaxSearch} characters.");
        }

        if (!TryParse(kind, out RewindKind? ofKind))
        {
            return Refused("Unknown kind.");
        }

        if (!TryParse(string.Equals(status, "all", StringComparison.OrdinalIgnoreCase) ? null : status, out RewindUndoState? state)
            || state == RewindUndoState.Any)
        {
            return Refused("Unknown status.");
        }

        var filter = new RewindSessionFilter(
            userKey,
            search,
            ofKind,
            state ?? RewindUndoState.Any,
            from?.UtcDateTime,
            to?.UtcDateTime);

        var ready = repository.IsReady;
        (IReadOnlyList<RewindSessionRow> sessions, int total) = ready
            ? repository.GetSessions(Math.Max(0, skip), Math.Clamp(take, 1, MaxTake), filter)
            : ([], 0);

        var names = new Dictionary<Guid, string?>();
        var items = new List<McpSessionSummary>();
        foreach (RewindSessionRow row in sessions)
        {
            RewindSession session = row.Session;
            if (!names.TryGetValue(session.UserKey, out var name))
            {
                names[session.UserKey] = name = (await apiUsers.GetAsync(session.UserKey))?.Name;
            }

            items.Add(new McpSessionSummary(
                session.Id,
                session.UserKey,
                name ?? DeletedUser,
                session.ClientName,
                session.FirstChange,
                session.LastChange,
                row.Changes,
                session.Incomplete,
                row.Items,
                row.Names,
                row.Kinds,
                row.Undone));
        }

        return Ok(new McpSessionList(
            ready,
            options.Value.Enabled,
            RetentionDays,
            total,
            items));
    }

    /// <summary>
    /// What is stored, summed up, for the top of the list, and the API users to filter it by: the site's, then those of
    /// sessions whose user is gone.
    /// </summary>
    [HttpGet("sessions/summary")]
    [MapToApiVersion("1.0")]
    [Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
    [ProducesResponseType(typeof(McpSessionActivity), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSummary()
    {
        if (Person is null)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        var ready = repository.IsReady;
        (IReadOnlyList<RewindSession> sessions, IReadOnlyList<RewindActivityChange> changes) =
            ready ? repository.GetActivity() : ([], []);
        var summary = RewindSummary.Of(sessions, changes);
        McpLatestSession? latest = summary.Latest is { } session
            ? new McpLatestSession(
                (await apiUsers.GetAsync(session.UserKey))?.Name ?? DeletedUser, session.ClientName, session.LastChange)
            : null;
        List<McpSessionUser> users = (await apiUsers.GetAllAsync())
            .Select(user => new McpSessionUser(user.Key, user.Name))
            .ToList();
        users.AddRange(summary.UserKeys
            .Except(users.Select(user => user.Key))
            .Select(key => new McpSessionUser(key, DeletedUser))
            .ToList());

        return Ok(new McpSessionActivity(
            ready,
            options.Value.Enabled,
            RetentionDays,
            summary.Sessions,
            summary.Changes,
            latest,
            summary.Kinds,
            users,
            summary.Hours));
    }

    /// <summary>A session and what stands in the way of undoing each of its changes. 404 when there is no such session.</summary>
    [HttpGet("sessions/{id:guid}")]
    [MapToApiVersion("1.0")]
    [Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
    [ProducesResponseType(typeof(McpSessionDetails), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSession(Guid id)
    {
        if (Person is null)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (!repository.IsReady
            || repository.GetSession(id) is not { } session
            || await undo.GetStatusAsync(id) is not { } statuses)
        {
            return NotFound();
        }

        McpApiUserInfo? user = await apiUsers.GetAsync(session.UserKey);
        var changes = new List<McpSessionChange>(statuses.Count);
        foreach (RewindStatus status in statuses)
        {
            // The hash is made of the item's content, so only somebody who may read that gets it. Only a change that
            // can be forced has one.
            var hidden = status.StateHash is not null
                && !await permissions.MayReadAsync(User, status.Change.ItemType, status.Change.ItemKey);
            changes.Add(McpSessionChange.From(
                hidden ? status with { StateHash = null } : status,
                user,
                id => products.FirstOrDefault(product => product.Id == id)?.DisplayName));
        }

        return Ok(new McpSessionDetails(
            session.Id,
            session.UserKey,
            user?.Name ?? DeletedUser,
            session.ClientName,
            session.FirstChange,
            session.LastChange,
            session.Incomplete,
            changes));
    }

    /// <summary>
    /// What the item was before the session next to what it is now. 403 when the caller may not read the item, 404 when
    /// there is nothing to compare.
    /// </summary>
    [HttpGet("sessions/{id:guid}/changes/{changeId:guid}")]
    [MapToApiVersion("1.0")]
    [Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
    [ProducesResponseType(typeof(McpComparison), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Compare(Guid id, Guid changeId)
    {
        if (Person is null)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (!repository.IsReady || repository.GetChange(id, changeId) is not { } found)
        {
            return NotFound();
        }

        RewindComparison comparison = await comparer.CompareAsync(User, found);
        return comparison.Status switch
        {
            RewindCompareStatus.Found => Ok(new McpComparison(comparison.Name, comparison.Differences)),
            RewindCompareStatus.Forbidden => StatusCode(StatusCodes.Status403Forbidden),
            _ => NotFound(),
        };
    }

    /// <summary>
    /// Undoes changes as the caller, with the caller's own permissions. 400 when force comes without exactly one change
    /// id, 404 when there is no such session.
    /// </summary>
    [HttpPost("sessions/{id:guid}/undo")]
    [MapToApiVersion("1.0")]
    [Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
    [ProducesResponseType(typeof(McpUndoResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Undo(Guid id, McpUndoRequest request)
    {
        if (Person is not { } admin)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (request.Force && request.ChangeIds?.Count != 1)
        {
            return BadRequest();
        }

        // Looked up first, so that nothing can fail between an undo and its answer.
        McpApiUserInfo? user = repository.IsReady && repository.GetSession(id) is { } session
            ? await apiUsers.GetAsync(session.UserKey)
            : null;

        return await undo.UndoAsync(User, admin, id, request.ChangeIds, request.Force, request.StateHash) is { } result
            ? Ok(McpUndoResult.From(result, user))
            : NotFound();
    }
}

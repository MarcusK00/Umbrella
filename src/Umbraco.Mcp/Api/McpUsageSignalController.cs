using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.Connections;
using Umbraco.Mcp.UsageSignal;

namespace Umbraco.Mcp.Api;

/// <param name="Share">The answer; null until somebody has answered.</param>
/// <param name="BlockedBy">Why it stays off whatever the answer: <c>setting</c>, <c>noAddress</c> or <c>umbracoTelemetry</c>.</param>
/// <param name="CanAsk">Whether the dashboard asks: nobody has answered, an AI tool has connected and nothing blocks it.</param>
/// <param name="Example">What a signal looks like.</param>
public sealed record McpUsageSignal(bool? Share, string? BlockedBy, bool CanAsk, WeeklySignal Example);

public sealed record McpUsageSignalRequest(bool? Share);

/// <summary>
/// Whether the site sends the weekly usage signal. For people only: an API user gets 403, as an AI tool must not say yes
/// for the site.
/// </summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("mcp")]
[ApiExplorerSettings(GroupName = "MCP")]
[Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
public sealed class McpUsageSignalController(
    IUsageSignalStore store,
    IUsageSignalGate gate,
    IMcpConnectionStore connections,
    IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
    TimeProvider clock) : ManagementApiControllerBase
{
    private IUser? Person =>
        backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser is { Kind: UserKind.Default } user ? user : null;

    [HttpGet("usage-signal")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(McpUsageSignal), StatusCodes.Status200OK)]
    public IActionResult GetUsageSignal()
    {
        if (Person is null)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        bool? share = store.GetAnswer()?.Share;
        string? blockedBy = gate.BlockedBy;
        return Ok(new McpUsageSignal(
            share,
            blockedBy,
            share is null && blockedBy is null && connections.GetAll().Count > 0,
            new WeeklySignal(WeeklySignal.Major, "2-4")));
    }

    /// <summary>Saves the answer for the whole site. A no always works; 409 for a yes that would have no effect.</summary>
    [HttpPut("usage-signal")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public IActionResult SaveUsageSignal(McpUsageSignalRequest request)
    {
        if (Person is not { } person)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (request.Share is not { } share)
        {
            return BadRequest(new ProblemDetails { Title = "The answer is missing.", Detail = "Send share as true or false." });
        }

        if (share && gate.BlockedBy is not null)
        {
            return Conflict(new ProblemDetails
            {
                Title = "The weekly usage signal can't be turned on.",
                Detail = "A setting of this site keeps it off.",
            });
        }

        store.SaveAnswer(new UsageAnswer(share, clock.GetUtcNow(), person.Key));
        return NoContent();
    }
}

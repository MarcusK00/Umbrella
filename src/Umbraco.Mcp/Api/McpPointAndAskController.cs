using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.PointAndAsk;

namespace Umbraco.Mcp.Api;

/// <summary>Looking after Point &amp; ask: who uses it, with which API user, and what their AI tools must follow.</summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("mcp")]
[ApiExplorerSettings(GroupName = "MCP")]
[Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
public sealed class McpPointAndAskController(
    IPointAndAskGate gate,
    IPointAndAskPeople people,
    IAskQueue queue,
    IPointAndAskRulesStore rules,
    ILogger<McpPointAndAskController> logger) : ManagementApiControllerBase
{
    [HttpGet("point-and-ask")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(McpPointAndAskResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPointAndAsk()
    {
        if (!gate.IsAllowed)
        {
            return Ok(new McpPointAndAskResponse(false, [], null, gate.IsLiveSite));
        }

        return Ok(new McpPointAndAskResponse(true, await people.GetAllAsync(), rules.Get()));
    }

    /// <summary>
    /// Switches a person off, or on again. It makes no links: only the person can, with a code from the chat on the site.
    /// </summary>
    [HttpPut("point-and-ask/people/{userKey:guid}")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SavePerson(Guid userKey, PointAndAskPersonRequest request)
    {
        if (!gate.IsAllowed)
        {
            return NotAllowed();
        }

        if (await people.SetEnabledAsync(userKey, request.Enabled) is not { } link)
        {
            return NotFound();
        }

        if (!request.Enabled)
        {
            queue.Clear(userKey);
        }

        logger.LogInformation(
            "Point & ask was switched {State} for user {UserKey} with API user {ApiUserKey}.",
            request.Enabled ? "on" : "off", userKey, link.ApiUserKey);
        return NoContent();
    }

    [HttpDelete("point-and-ask/people/{userKey:guid}")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RemovePerson(Guid userKey)
    {
        if (!gate.IsAllowed)
        {
            return NotAllowed();
        }

        if (await people.RemoveAsync(userKey) is not { } link)
        {
            return NotFound();
        }

        queue.Clear(userKey);
        logger.LogInformation("The link of user {UserKey} to API user {ApiUserKey} was removed.", userKey, link.ApiUserKey);
        return NoContent();
    }

    [HttpPut("point-and-ask/rules")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public IActionResult SaveRules(PointAndAskRules request)
    {
        if (!gate.IsAllowed)
        {
            return NotAllowed();
        }

        if (PointAndAskRulesValidation.Check(request) is { Count: > 0 } problems)
        {
            return BadRequest(Problem(string.Join(" ", problems)));
        }

        rules.Save(request);
        return NoContent();
    }

    private ConflictObjectResult NotAllowed() => Conflict(Problem(
        "Point & ask is off on this site. It needs the setting Umbraco:Mcp:PointAndAsk:Enabled, and never works on a live site."));

    private static ProblemDetails Problem(string detail) => new() { Title = "Point & ask", Detail = detail };
}

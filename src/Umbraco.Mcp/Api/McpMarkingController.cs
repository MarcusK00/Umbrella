using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.Marking;

namespace Umbraco.Mcp.Api;

/// <summary>Looking after marking: who does it, with which API user, and what their AI tools must follow.</summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("mcp")]
[ApiExplorerSettings(GroupName = "MCP")]
[Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
public sealed class McpMarkingController(
    IMarkingGate gate,
    IMarkingPeople people,
    IMarkingPeopleStore links,
    IMarkQueue queue,
    IMarkingRulesStore rules) : ManagementApiControllerBase
{
    [HttpGet("marking")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(McpMarkingResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMarking()
    {
        if (!gate.IsAllowed)
        {
            return Ok(new McpMarkingResponse(false, [], null, gate.IsLiveSite));
        }

        return Ok(new McpMarkingResponse(true, await people.GetAllAsync(), rules.Get()));
    }

    /// <summary>
    /// Switches a person off, or on again. It makes no links: only the person can, with a code from the chat on the site.
    /// </summary>
    [HttpPut("marking/people/{userKey:guid}")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public IActionResult SavePerson(Guid userKey, MarkingPersonRequest request)
    {
        if (!gate.IsAllowed)
        {
            return NotAllowed();
        }

        if (links.Get(userKey) is not { } link)
        {
            return NotFound();
        }

        links.Save(link with { Enabled = request.Enabled });
        if (!request.Enabled)
        {
            queue.Clear(userKey);
        }

        return NoContent();
    }

    [HttpDelete("marking/people/{userKey:guid}")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public IActionResult RemovePerson(Guid userKey)
    {
        if (!gate.IsAllowed)
        {
            return NotAllowed();
        }

        if (links.Get(userKey) is null)
        {
            return NotFound();
        }

        links.Remove(userKey);
        queue.Clear(userKey);
        return NoContent();
    }

    [HttpPut("marking/rules")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public IActionResult SaveRules(MarkingRules request)
    {
        if (!gate.IsAllowed)
        {
            return NotAllowed();
        }

        if (MarkingRulesValidation.Check(request) is { Count: > 0 } problems)
        {
            return BadRequest(Problem(string.Join(" ", problems)));
        }

        rules.Save(request);
        return NoContent();
    }

    private ConflictObjectResult NotAllowed() => Conflict(Problem(
        "Marking is off on this site. It needs the setting Umbraco:Mcp:Marking:Enabled, and never works on a live site."));

    private static ProblemDetails Problem(string detail) => new() { Title = "Marking", Detail = detail };
}

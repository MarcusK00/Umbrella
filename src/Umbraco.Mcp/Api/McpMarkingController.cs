using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.ApiUser;
using Umbraco.Mcp.Marking;

namespace Umbraco.Mcp.Api;

/// <summary>Setting up marking: who may do it, with which API user, and what their AI tools must follow.</summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("mcp")]
[ApiExplorerSettings(GroupName = "MCP")]
[Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
public sealed class McpMarkingController(
    IMarkingGate gate,
    IMarkingPeople people,
    IMarkingPeopleStore links,
    IMarkQueue queue,
    IMarkingRulesStore rules,
    IMcpApiUserDirectory apiUsers) : ManagementApiControllerBase
{
    [HttpGet("marking")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(McpMarkingResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMarking()
    {
        if (!gate.IsAllowed)
        {
            return Ok(new McpMarkingResponse(false, [], [], null));
        }

        IReadOnlyList<MarkingPersonInfo> linked = await people.GetAllAsync();
        HashSet<Guid> taken = linked.Select(p => p.ApiUserKey).ToHashSet();
        List<MarkingUserName> free = (await apiUsers.GetAllAsync())
            .Where(u => !taken.Contains(u.Key))
            .Select(u => new MarkingUserName(u.Key, u.Name))
            .ToList();
        return Ok(new McpMarkingResponse(true, linked, free, rules.Get()));
    }

    [HttpPut("marking/people/{userKey:guid}")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SavePerson(Guid userKey, MarkingPersonRequest request)
    {
        if (!gate.IsAllowed)
        {
            return NotAllowed();
        }

        MarkingPerson? before = links.Get(userKey);
        switch (await people.SaveAsync(userKey, request.ApiUserKey, request.Enabled))
        {
            case MarkingSaveResult.PersonNotFound:
                return NotFound();
            case MarkingSaveResult.ApiUserNotFound:
                return BadRequest(Problem("This API user doesn't exist."));
            case MarkingSaveResult.ApiUserTaken:
                return Conflict(Problem("Somebody else marks with this API user. Each person needs their own."));
        }

        // The wishes were meant for the AI tool that signs in as the earlier API user.
        if (before is not null && (before.ApiUserKey != request.ApiUserKey || !request.Enabled))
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

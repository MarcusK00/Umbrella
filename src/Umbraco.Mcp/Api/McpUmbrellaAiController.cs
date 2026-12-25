using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.UmbrellaAi;

namespace Umbraco.Mcp.Api;

/// <summary>Looking after Umbrella AI: who uses it, with which API user, and what their AI tools must follow.</summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("mcp")]
[ApiExplorerSettings(GroupName = "MCP")]
[Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]
public sealed class McpUmbrellaAiController(
    IUmbrellaAiGate gate,
    IUmbrellaAiPeople people,
    IAskQueue queue,
    IUmbrellaAiRulesStore rules,
    ILogger<McpUmbrellaAiController> logger) : ManagementApiControllerBase
{
    [HttpGet("umbrella-ai")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(McpUmbrellaAiResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUmbrellaAi()
    {
        if (!gate.IsAllowed)
        {
            return Ok(new McpUmbrellaAiResponse(false, [], null, gate.IsLiveSite));
        }

        return Ok(new McpUmbrellaAiResponse(true, await people.GetAllAsync(), rules.Get()));
    }

    /// <summary>
    /// Switches a person off, or on again. It makes no links: only the person can, with a code from the chat on the site.
    /// </summary>
    [HttpPut("umbrella-ai/people/{userKey:guid}")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SavePerson(Guid userKey, UmbrellaAiPersonRequest request)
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
            "Umbrella AI was switched {State} for user {UserKey} with API user {ApiUserKey}.",
            request.Enabled ? "on" : "off", userKey, link.ApiUserKey);
        return NoContent();
    }

    [HttpDelete("umbrella-ai/people/{userKey:guid}")]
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

    [HttpPut("umbrella-ai/rules")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public IActionResult SaveRules(UmbrellaAiRules request)
    {
        if (!gate.IsAllowed)
        {
            return NotAllowed();
        }

        if (UmbrellaAiRulesValidation.Check(request) is { Count: > 0 } problems)
        {
            return BadRequest(Problem(string.Join(" ", problems)));
        }

        rules.Save(request);
        return NoContent();
    }

    private ConflictObjectResult NotAllowed() => Conflict(Problem(
        "Umbrella AI is off on this site. It needs the setting Umbraco:Mcp:UmbrellaAi:Enabled, and never works on a live site."));

    private static ProblemDetails Problem(string detail) => new() { Title = "Umbrella AI", Detail = detail };
}

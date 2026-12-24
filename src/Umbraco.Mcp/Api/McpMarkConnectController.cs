using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Api.Management.Controllers;
using Umbraco.Cms.Api.Management.Routing;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.Marking;

namespace Umbraco.Mcp.Api;

/// <summary>
/// The only way to link a person to an API user for Point &amp; Ask. The person gets a code in the chat on the site and
/// gives it to their AI tool, which signs in as the API user and sends the code back. So neither can link the other alone.
/// </summary>
[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("mcp")]
[ApiExplorerSettings(GroupName = "MCP")]
[Authorize(Policy = AuthorizationPolicies.BackOfficeAccess)]
public sealed class McpMarkConnectController(
    IMarkingPeople people,
    IMarkingPeopleStore links,
    IMarkingCodes codes,
    IMarkQueue queue,
    IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
    TimeProvider clock,
    ILogger<McpMarkConnectController> logger) : ManagementApiControllerBase
{
    private IUser? Caller => backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser;

    /// <summary>The code of the signed-in person, who isn't linked yet.</summary>
    [HttpPost("marks/code")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(MarkCodeResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCode()
    {
        if (Caller is not { } user || await people.StateOfAsync(user) != MarkerState.NotLinked)
        {
            return Refused();
        }

        return Ok(MarkCodeResponse.From(codes.GetOrCreate(user.Key), clock.GetUtcNow()));
    }

    /// <summary>Whose code this is. Links that person to the calling API user only when the request confirms it.</summary>
    [HttpPost("marks/connect")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(MarkConnectResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Connect(MarkConnectRequest request)
    {
        if (Caller is not { Kind: UserKind.Api } api)
        {
            return Refused();
        }

        switch (codes.Find(api.Key, request.Code, out Guid person))
        {
            case MarkingCodeResult.Blocked:
                return StatusCode(StatusCodes.Status429TooManyRequests, Problem(
                    "Too many wrong codes. Wait 10 minutes, then get a new one in the Point & Ask chat on the site."));
            case MarkingCodeResult.Unknown:
                return UnknownCode();
        }

        if (await people.PreviewAsync(person, api.Key) is not { } link)
        {
            return UnknownCode();
        }

        // Before the code is used up, so the person can give it to another AI tool.
        if ((await people.GetAllAsync()).Any(p => p.ApiUserKey == api.Key && p.Key != person))
        {
            return Taken();
        }

        var answer = new MarkConnectResponse(request.Confirm, new MarkingUserName(link.Key, link.Name), link.ExtraRights);
        if (!request.Confirm)
        {
            return Ok(answer);
        }

        if (!codes.Take(request.Code!, person))
        {
            return UnknownCode();
        }

        // Whatever is left was meant for an earlier API user.
        queue.Clear(person);
        switch (await people.SaveAsync(person, api.Key, true))
        {
            case MarkingSaveResult.Saved:
                logger.LogInformation("User {UserKey} connected to API user {ApiUserKey} for marking.", person, api.Key);
                return Ok(answer);
            case MarkingSaveResult.ApiUserTaken:
                return Taken();
            default:
                return UnknownCode();
        }
    }

    /// <summary>Ends the signed-in person's own link, and drops their marks.</summary>
    [HttpDelete("marks/link")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Disconnect()
    {
        // Somebody who is switched off stays so: without the link they could connect again.
        if (Caller is not { } user || await people.StateOfAsync(user) != MarkerState.Ready)
        {
            return Refused();
        }

        links.Remove(user.Key);
        queue.Clear(user.Key);
        logger.LogInformation("User {UserKey} disconnected from marking.", user.Key);
        return NoContent();
    }

    private NotFoundObjectResult UnknownCode() => NotFound(Problem(
        "This code doesn't work. It may have run out or been used. Get a new one in the Point & Ask chat on the site."));

    private ConflictObjectResult Taken() => Conflict(Problem(
        "Somebody else uses Point & Ask with this API user. Each person needs their own."));

    private StatusCodeResult Refused() => StatusCode(StatusCodes.Status403Forbidden);

    private static ProblemDetails Problem(string detail) => new() { Title = "Point & Ask", Detail = detail };
}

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
using Umbraco.Mcp.ApiUser;
using Umbraco.Mcp.Capabilities;
using Umbraco.Mcp.Connections;
using Umbraco.Mcp.PointAndAsk;

namespace Umbraco.Mcp.Api;

[ApiVersion("1.0")]
[VersionedApiBackOfficeRoute("mcp")]
[ApiExplorerSettings(GroupName = "MCP")]
[Authorize(Policy = AuthorizationPolicies.BackOfficeAccess)]
public sealed class McpCapabilitiesController(
    IMcpCapabilitiesService capabilities,
    IBackOfficeSecurityAccessor backOfficeSecurityAccessor,
    IMcpConnectionStore connections,
    IPointAndAskGate pointAndAsk,
    ILogger<McpCapabilitiesController> logger) : ManagementApiControllerBase
{
    [HttpGet("capabilities")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(McpCapabilities), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public IActionResult GetCapabilities()
    {
        IUser? apiUser = CurrentApiUser();
        RecordConnection(apiUser?.Key);
        try
        {
            McpCapabilities caps = capabilities.GetCapabilitiesForMcpServer(
                apiUser?.Key,
                apiUser is null ? null : ConnectedMcpApiUserProvider.ToSectionNames(apiUser.AllowedSections));
            return Ok(pointAndAsk.IsAllowed ? caps with { PointAndAsk = true } : caps);
        }
        catch (Exception ex)
        {
            // Answering with "nothing restricted" would hand the MCP server every tool; it loads read-only on a 503 instead.
            logger.LogWarning(ex, "Could not read the MCP tool settings. The MCP server is told they are unavailable.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails
            {
                Title = "MCP tool settings unavailable",
                Detail = "The site could not read its MCP tool settings.",
            });
        }
    }

    /// <summary>
    /// The calling API user, or null for a normal backoffice user (for example someone trying the endpoint in Swagger),
    /// who gets the site defaults and is not the MCP server.
    /// </summary>
    private IUser? CurrentApiUser()
    {
        try
        {
            IUser? user = backOfficeSecurityAccessor.BackOfficeSecurity?.CurrentUser;
            return user?.Kind == UserKind.Api ? user : null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read the calling user. The default tool settings apply.");
            return null;
        }
    }

    /// <summary>
    /// The MCP server calls this endpoint once when it starts, signed in as its API user. Remembering that user lets
    /// the "MCP API user" health check report on the user the MCP really uses, whatever its name or client id.
    /// </summary>
    private void RecordConnection(Guid? apiUserKey)
    {
        if (apiUserKey is not { } key)
        {
            return;
        }

        try
        {
            connections.Record(key, DateTimeOffset.UtcNow);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not record the MCP server's connection. The capabilities are returned anyway.");
        }
    }
}

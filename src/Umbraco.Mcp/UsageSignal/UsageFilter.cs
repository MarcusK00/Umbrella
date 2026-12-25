using Microsoft.AspNetCore.Mvc.Filters;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;

namespace Umbraco.Mcp.UsageSignal;

/// <summary>
/// Sees that an AI tool uses the site: a request of an API user with a session and the AI tool's name. The MCP server
/// sends that name only once a tool has connected, so starting the server alone isn't use. The name is not read further.
/// </summary>
public sealed class UsageFilter(IBackOfficeSecurityAccessor security, UsageNotes notes) : IAsyncActionFilter
{
    private const string SessionHeader = "X-Umbrella-Session";
    private const string ClientHeader = "X-Umbrella-Client";

    public Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        // The headers first: it runs for every request to the site, and only the MCP server sends them.
        var headers = context.HttpContext.Request.Headers;
        if (!string.IsNullOrWhiteSpace(headers[ClientHeader])
            && Guid.TryParse(headers[SessionHeader], out _)
            && IsApiUser())
        {
            notes.Note();
        }

        return next();
    }

    private bool IsApiUser()
    {
        try
        {
            return security.BackOfficeSecurity?.CurrentUser is { Kind: UserKind.Api };
        }
        catch (Exception)
        {
            return false;
        }
    }
}

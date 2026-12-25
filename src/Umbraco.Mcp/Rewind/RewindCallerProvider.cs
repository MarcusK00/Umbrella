using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Mcp.Connections;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// An API user whose changes are recorded, with the AI client's session and name when it sends them.
/// <paramref name="UserId"/> is what Umbraco stores as the writer of the items it saves.
/// </summary>
public sealed record RewindCaller(Guid UserKey, int UserId, Guid? ClientSessionId, string? ClientName);

/// <summary>Tells whose changes are recorded. No member throws.</summary>
public interface IRewindCallerProvider
{
    /// <summary>Whether anyone is signed in to the backoffice: false for background work.</summary>
    bool HasCurrentUser { get; }

    /// <summary>The caller to record, or null for a person, or an API user that isn't recorded.</summary>
    RewindCaller? Current();

    /// <summary>For background work, from the user who wrote the item. There is no client session then.</summary>
    RewindCaller? FromWriter(int writerId);
}

/// <summary>
/// An API user is recorded when the MCP server has connected as it, or when the request names a client session. A person
/// is turned away before anything is read from the database.
/// </summary>
public sealed class RewindCallerProvider(
    IBackOfficeSecurityAccessor security,
    IHttpContextAccessor http,
    IMcpConnectionStore connections,
    IUserService users,
    ILogger<RewindCallerProvider> logger) : IRewindCallerProvider
{
    private const string SessionHeader = "X-Umbrella-Session";
    private const string ClientHeader = "X-Umbrella-Client";
    private const int ClientNameLength = 50;

    public bool HasCurrentUser
    {
        get
        {
            try
            {
                return security.BackOfficeSecurity?.CurrentUser is not null;
            }
            catch (Exception ex)
            {
                // Somebody may be there, so this isn't background work.
                logger.LogWarning("Rewind could not read the calling user. {Failure}", RewindLog.Describe(ex));
                return true;
            }
        }
    }

    public RewindCaller? Current()
    {
        try
        {
            if (security.BackOfficeSecurity?.CurrentUser is not { Kind: UserKind.Api } user)
            {
                return null;
            }

            IHeaderDictionary? headers = http.HttpContext?.Request.Headers;
            Guid? session = Guid.TryParse(headers?[SessionHeader].ToString(), out Guid id) ? id : null;

            return session is null && !HasConnected(user.Key)
                ? null
                : new RewindCaller(user.Key, user.Id, session, ClientName(headers?[ClientHeader].ToString()));
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Rewind could not tell who is calling. The change is not recorded. {Failure}",
                RewindLog.Describe(ex));
            return null;
        }
    }

    public RewindCaller? FromWriter(int writerId)
    {
        try
        {
            return users.GetUserById(writerId) is { Kind: UserKind.Api } user && HasConnected(user.Key)
                ? new RewindCaller(user.Key, writerId, null, null)
                : null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Rewind could not tell who wrote an item. The change is not recorded. {Failure}",
                RewindLog.Describe(ex));
            return null;
        }
    }

    private bool HasConnected(Guid userKey) => connections.GetAll().Any(connection => connection.UserKey == userKey);

    // The client chooses the text, so it is kept short; not cut through a surrogate pair.
    private static string? ClientName(string? header)
    {
        string name = header?.Trim() ?? string.Empty;
        if (name.Length > ClientNameLength)
        {
            name = name[..(char.IsHighSurrogate(name[ClientNameLength - 1]) ? ClientNameLength - 1 : ClientNameLength)];
        }

        return name.Length == 0 ? null : name;
    }
}

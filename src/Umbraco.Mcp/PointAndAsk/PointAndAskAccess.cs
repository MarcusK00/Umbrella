using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Umbraco.Cms.Core.Actions;
using Umbraco.Cms.Core.Security.Authorization;
using Umbraco.Cms.Web.Common.Authorization;

namespace Umbraco.Mcp.PointAndAsk;

public interface IPointAndAskAccess
{
    /// <summary>Whether the person may open the document in the backoffice.</summary>
    Task<bool> MayOpenAsync(ClaimsPrincipal person, Guid documentKey);
}

/// <summary>Asks what Umbraco's own endpoint for reading a document asks: access to the tree, then to the document.</summary>
public sealed class PointAndAskAccess(IAuthorizationService authorization) : IPointAndAskAccess
{
    public async Task<bool> MayOpenAsync(ClaimsPrincipal person, Guid documentKey) =>
        (await authorization.AuthorizeAsync(person, null, AuthorizationPolicies.TreeAccessDocuments)).Succeeded
        && (await authorization.AuthorizeAsync(
            person,
            ContentPermissionResource.WithKeys(ActionBrowse.ActionLetter, documentKey),
            AuthorizationPolicies.ContentPermissionByResource)).Succeeded;
}

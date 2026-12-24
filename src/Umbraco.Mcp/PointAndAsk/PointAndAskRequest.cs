using Microsoft.AspNetCore.Http;

namespace Umbraco.Mcp.PointAndAsk;

/// <summary>Remembers, for one request, that the page is for a person who may use Point &amp; ask.</summary>
internal static class PointAndAskRequest
{
    private static readonly object Key = new();

    public static void Activate(HttpContext context) => context.Items[Key] = true;

    public static bool IsActive(HttpContext? context) => context?.Items.ContainsKey(Key) == true;
}

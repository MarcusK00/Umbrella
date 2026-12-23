using Microsoft.AspNetCore.Http;

namespace Umbraco.Mcp.Marking;

/// <summary>Remembers, for one request, that the page is for a person who may mark.</summary>
internal static class MarkingRequest
{
    private static readonly object Key = new();

    public static void Activate(HttpContext context) => context.Items[Key] = true;

    public static bool IsActive(HttpContext? context) => context?.Items.ContainsKey(Key) == true;
}

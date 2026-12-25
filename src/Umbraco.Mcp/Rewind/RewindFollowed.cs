using Microsoft.AspNetCore.Http;

namespace Umbraco.Mcp.Rewind;

/// <summary>Remembers, for one request, that the CMS told the recorder about it, so that its tool isn't listed as well.</summary>
internal static class RewindFollowed
{
    private static readonly object Key = new();

    public static void Mark(HttpContext? context)
    {
        if (context is not null)
        {
            context.Items[Key] = true;
        }
    }

    public static bool Is(HttpContext context) => context.Items.ContainsKey(Key);
}

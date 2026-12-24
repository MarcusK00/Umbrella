using System.Text.Json;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// What a <see cref="RewindItemType.Tool"/> entry adds to a change: the product's id and the tools that changed the item,
/// without the product's prefix, first used first.
/// </summary>
public sealed record RewindToolDetail(string Product, IReadOnlyList<string> Tools)
{
    private const int MaxTools = 20;

    public string ToJson() => JsonSerializer.Serialize(this);

    public static RewindToolDetail? FromJson(string? json) => RewindDetails.Read<RewindToolDetail>(json);

    /// <summary>Adds one use of a tool to what is stored already.</summary>
    public static Func<string?, string> With(string product, string tool) => stored =>
    {
        IReadOnlyList<string> tools = FromJson(stored)?.Tools ?? [];
        return new RewindToolDetail(product, tools.Contains(tool) || tools.Count >= MaxTools ? tools : [.. tools, tool]).ToJson();
    };
}

/// <summary>
/// What a <see cref="RewindItemType.Mark"/> entry adds to a change: the page that was marked, and what the AI says it did.
/// The site can't check the answer, as the AI may have edited files.
/// </summary>
public sealed record RewindMarkDetail(string? Page, string Answer)
{
    public string ToJson() => JsonSerializer.Serialize(this);

    public static RewindMarkDetail? FromJson(string? json) => RewindDetails.Read<RewindMarkDetail>(json);
}

internal static class RewindDetails
{
    /// <summary>Null when there is none, or when it can't be read: an entry without its detail is still worth showing.</summary>
    public static T? Read<T>(string? json)
        where T : class
    {
        try
        {
            return json is null ? null : JsonSerializer.Deserialize<T>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

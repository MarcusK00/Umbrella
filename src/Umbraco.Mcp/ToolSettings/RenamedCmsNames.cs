namespace Umbraco.Mcp.ToolSettings;

/// <summary>
/// The CMS tools for Umbraco 19 replaced the <c>indexer</c> and <c>searcher</c> tool groups with <c>search</c>. Settings
/// saved on Umbraco 17 or 18 still hold the old names, and a name that isn't listed counts as on, so without this an
/// upgrade would switch the tools back on. If either old group was off, <c>search</c> is off.
/// </summary>
internal static class RenamedCmsNames
{
    private static readonly Dictionary<string, string?> CollectionNames = new(StringComparer.Ordinal)
    {
        ["indexer"] = "search",
        ["searcher"] = "search",
    };

    /// <summary>A null value is a tool without a replacement.</summary>
    private static readonly Dictionary<string, string?> ToolNames = new(StringComparer.Ordinal)
    {
        ["get-indexer"] = "get-search-indexes",
        ["get-indexer-by-index-name"] = "get-search-index",
        ["post-indexer-by-index-name-rebuild"] = "rebuild-search-index",
        ["get-searcher-by-searcher-name-query"] = "search-indexed-content",
        ["get-searcher"] = null,
    };

    public static IReadOnlyList<string>? Collections(IReadOnlyList<string>? names) => Translate(names, CollectionNames);

    public static IReadOnlyList<string>? Tools(IReadOnlyList<string>? names) => Translate(names, ToolNames);

    private static List<string>? Translate(IReadOnlyList<string>? names, Dictionary<string, string?> renamed) =>
        names?
            .Select(name => name is not null && renamed.TryGetValue(name, out string? replacement) ? replacement : name)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
}

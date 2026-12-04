namespace Umbraco.Mcp.Capabilities;

public interface IMcpCapabilitiesService
{
    /// <summary>
    /// The detected products with their tool settings. With <paramref name="apiUserKey"/> the API user's own
    /// per-product settings replace the site defaults for the products it overrides. With
    /// <paramref name="allowedSections"/> (the caller's section names) a product whose section is not among them is
    /// marked <see cref="Detection.McpProductStatus.NoSectionAccess"/>.
    /// </summary>
    McpCapabilities GetCapabilities(Guid? apiUserKey = null, IReadOnlyCollection<string>? allowedSections = null);

    /// <summary>
    /// As <see cref="GetCapabilities"/>, for the MCP server: a settings read that fails throws instead of falling back to
    /// "nothing restricted", so the server can fail closed. A failing detector is still an issue, not an exception.
    /// </summary>
    McpCapabilities GetCapabilitiesForMcpServer(Guid? apiUserKey, IReadOnlyCollection<string>? allowedSections) =>
        GetCapabilities(apiUserKey, allowedSections);
}

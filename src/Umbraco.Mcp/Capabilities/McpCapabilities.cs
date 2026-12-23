using Umbraco.Mcp.Detection;

namespace Umbraco.Mcp.Capabilities;

/// <param name="Marking">Whether people can mark places on this site, so the MCP server offers the tools for it.</param>
public sealed record McpCapabilities(string AddonVersion, IReadOnlyList<McpProductStatus> Products, bool Marking = false);

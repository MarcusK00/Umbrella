using Umbraco.Mcp.Detection;

namespace Umbraco.Mcp.Capabilities;

/// <param name="PointAndAsk">Whether people can point at places on this site and ask for changes, so the MCP server offers the tools for it.</param>
public sealed record McpCapabilities(string AddonVersion, IReadOnlyList<McpProductStatus> Products, bool PointAndAsk = false);

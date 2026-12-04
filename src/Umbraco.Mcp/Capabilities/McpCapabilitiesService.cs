using Microsoft.Extensions.Logging;
using Umbraco.Mcp.Detection;
using Umbraco.Mcp.ToolSettings;

namespace Umbraco.Mcp.Capabilities;

public sealed class McpCapabilitiesService(
    IEnumerable<IMcpProductDetector> detectors,
    IMcpToolSettingsStore toolSettings,
    ILogger<McpCapabilitiesService> logger) : IMcpCapabilitiesService
{
    public McpCapabilities GetCapabilities(Guid? apiUserKey = null, IReadOnlyCollection<string>? allowedSections = null) =>
        Build(apiUserKey, allowedSections, strict: false);

    public McpCapabilities GetCapabilitiesForMcpServer(Guid? apiUserKey, IReadOnlyCollection<string>? allowedSections) =>
        Build(apiUserKey, allowedSections, strict: true);

    /// <param name="strict">A failing settings read throws, instead of logging a warning and applying no restriction.</param>
    private McpCapabilities Build(Guid? apiUserKey, IReadOnlyCollection<string>? allowedSections, bool strict)
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>> disabled = SafeDisabledCollections(strict);
        IReadOnlyDictionary<string, IReadOnlyList<string>> disabledTools = SafeDisabledTools(strict);
        IReadOnlyList<string> readOnly = SafeReadOnlyModules(strict);
        IReadOnlyList<string> noDestructive = SafeNoDestructiveModules(strict);
        IReadOnlyList<string> off = SafeOffModules(strict);
        IReadOnlyDictionary<string, McpProductOverride> overrides = SafeUserOverrides(apiUserKey, strict);
        return new(
            McpAddon.Version,
            detectors.Select(d =>
            {
                McpProductStatus status = SafeDetect(d) with { NoSectionAccess = LacksSection(d, allowedSections) };
                if (overrides.TryGetValue(d.Id, out McpProductOverride? own))
                {
                    // All or nothing: a product the user overrides ignores the defaults completely.
                    return status with
                    {
                        DisabledCollections = own.DisabledCollections,
                        DisabledTools = own.DisabledTools ?? [],
                        ReadOnly = own.Level == McpToolLevel.ReadOnly,
                        NoDestructive = own.Level == McpToolLevel.NoDestructive,
                        Off = own.Level == McpToolLevel.Off,
                        SettingsScope = McpSettingsScope.User,
                    };
                }

                return status with
                {
                    DisabledCollections = disabled.GetValueOrDefault(d.Id),
                    DisabledTools = disabledTools.GetValueOrDefault(d.Id) ?? [],
                    ReadOnly = readOnly.Contains(d.Id, StringComparer.Ordinal),
                    NoDestructive = noDestructive.Contains(d.Id, StringComparer.Ordinal),
                    Off = off.Contains(d.Id, StringComparer.Ordinal),
                };
            }).ToList());
    }

    /// <summary>The product's tools need a backoffice section that the caller's user groups don't grant.</summary>
    private static bool LacksSection(IMcpProductDetector detector, IReadOnlyCollection<string>? allowedSections) =>
        allowedSections is not null
        && detector.SectionAlias is { } section
        && !allowedSections.Contains(section, StringComparer.OrdinalIgnoreCase);

    private IReadOnlyDictionary<string, McpProductOverride> SafeUserOverrides(Guid? apiUserKey, bool strict)
    {
        if (apiUserKey is not { } key)
        {
            return new Dictionary<string, McpProductOverride>();
        }

        try
        {
            return toolSettings.GetUserOverrides(key);
        }
        catch (Exception ex) when (!strict)
        {
            logger.LogWarning(ex, "Could not read the MCP tool settings for API user {Key}. The defaults apply.", key);
            return new Dictionary<string, McpProductOverride>();
        }
    }

    private IReadOnlyDictionary<string, IReadOnlyList<string>> SafeDisabledTools(bool strict)
    {
        try
        {
            return toolSettings.GetDisabledTools();
        }
        catch (Exception ex) when (!strict)
        {
            logger.LogWarning(ex, "Could not read the MCP switched-off tools. No tool is switched off in the capabilities.");
            return new Dictionary<string, IReadOnlyList<string>>();
        }
    }

    private IReadOnlyList<string> SafeOffModules(bool strict)
    {
        try
        {
            return toolSettings.GetOffModules();
        }
        catch (Exception ex) when (!strict)
        {
            logger.LogWarning(ex, "Could not read the MCP off settings. No product is off in the capabilities.");
            return [];
        }
    }

    private IReadOnlyList<string> SafeNoDestructiveModules(bool strict)
    {
        try
        {
            return toolSettings.GetNoDestructiveModules();
        }
        catch (Exception ex) when (!strict)
        {
            logger.LogWarning(ex, "Could not read the MCP no-destructive settings. No product is limited in the capabilities.");
            return [];
        }
    }

    private IReadOnlyList<string> SafeReadOnlyModules(bool strict)
    {
        try
        {
            return toolSettings.GetReadOnlyModules();
        }
        catch (Exception ex) when (!strict)
        {
            logger.LogWarning(ex, "Could not read the MCP read-only settings. No product is read-only in the capabilities.");
            return [];
        }
    }

    private IReadOnlyDictionary<string, IReadOnlyList<string>> SafeDisabledCollections(bool strict)
    {
        try
        {
            return toolSettings.GetDisabledCollections();
        }
        catch (Exception ex) when (!strict)
        {
            logger.LogWarning(ex, "Could not read the MCP tool settings. No tool groups are disabled in the capabilities.");
            return new Dictionary<string, IReadOnlyList<string>>();
        }
    }

    private static McpProductStatus SafeDetect(IMcpProductDetector detector)
    {
        try
        {
            return detector.Detect();
        }
        catch (Exception ex)
        {
            return new McpProductStatus(detector.Id, detector.DisplayName, false, false, null, [$"Detection failed: {ex.Message}"]);
        }
    }
}

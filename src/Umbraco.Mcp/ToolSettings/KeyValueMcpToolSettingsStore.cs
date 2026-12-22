using System.Text.Json;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Services;
using Umbraco.Mcp.Detection;

namespace Umbraco.Mcp.ToolSettings;

/// <summary>
/// Keeps the tool settings and the catalogue as JSON in Umbraco's key/value table (<c>umbracoKeyValue</c>), so they
/// survive restarts and are shared by every server of a load-balanced site.
/// </summary>
public sealed class KeyValueMcpToolSettingsStore(IKeyValueService keyValues, ILogger<KeyValueMcpToolSettingsStore> logger)
    : IMcpToolSettingsStore
{
    internal const string SettingsKey = "Umbraco.Mcp.ToolSettings";
    internal const string CatalogueKey = "Umbraco.Mcp.Catalogue";
    internal const string DisabledToolsKey = "Umbraco.Mcp.DisabledTools";
    internal const string ReadOnlyKey = "Umbraco.Mcp.ReadOnlyModules";
    internal const string NoDestructiveKey = "Umbraco.Mcp.NoDestructiveModules";
    internal const string OffKey = "Umbraco.Mcp.OffModules";
    internal const string UserOverridesKeyPrefix = "Umbraco.Mcp.UserToolSettings.";
    internal const string UserCatalogueKeyPrefix = "Umbraco.Mcp.UserCatalogue.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public IReadOnlyDictionary<string, IReadOnlyList<string>> GetDisabledCollections() =>
        ReadNames(SettingsKey, RenamedCmsNames.Collections);

    public void SetDisabledCollections(IReadOnlyDictionary<string, IReadOnlyList<string>> disabled) =>
        keyValues.SetValue(SettingsKey, JsonSerializer.Serialize(disabled, Json));

    public IReadOnlyDictionary<string, IReadOnlyList<string>> GetDisabledTools() =>
        ReadNames(DisabledToolsKey, RenamedCmsNames.Tools);

    public void SetDisabledTools(IReadOnlyDictionary<string, IReadOnlyList<string>> disabled) =>
        keyValues.SetValue(DisabledToolsKey, JsonSerializer.Serialize(disabled, Json));

    public IReadOnlyList<string> GetReadOnlyModules() => Read<List<string>>(ReadOnlyKey) ?? [];

    public void SetReadOnlyModules(IReadOnlyList<string> moduleIds) =>
        keyValues.SetValue(ReadOnlyKey, JsonSerializer.Serialize(moduleIds, Json));

    public IReadOnlyList<string> GetNoDestructiveModules() => Read<List<string>>(NoDestructiveKey) ?? [];

    public void SetNoDestructiveModules(IReadOnlyList<string> moduleIds) =>
        keyValues.SetValue(NoDestructiveKey, JsonSerializer.Serialize(moduleIds, Json));

    public IReadOnlyList<string> GetOffModules() => Read<List<string>>(OffKey) ?? [];

    public void SetOffModules(IReadOnlyList<string> moduleIds) =>
        keyValues.SetValue(OffKey, JsonSerializer.Serialize(moduleIds, Json));

    public McpToolCatalogue GetCatalogue() => ReadCatalogue(CatalogueKey) ?? McpToolCatalogue.Empty;

    public void MergeCatalogue(McpCatalogueReport report, DateTimeOffset at) => Merge(report, at, null);

    public void MergeCatalogue(McpCatalogueReport report, DateTimeOffset at, IReadOnlySet<string> knownModuleIds) =>
        Merge(report, at, knownModuleIds);

    private void Merge(McpCatalogueReport report, DateTimeOffset at, IReadOnlySet<string>? knownModuleIds)
    {
        var modules = new Dictionary<string, McpModuleCatalogue>(StringComparer.Ordinal);
        foreach ((string id, McpModuleCatalogue module) in GetCatalogue().Modules)
        {
            if (knownModuleIds is null || knownModuleIds.Contains(id))
            {
                modules[id] = module;
            }
        }

        foreach (McpModuleReport module in report.Modules)
        {
            if (knownModuleIds is null || knownModuleIds.Contains(module.Id))
            {
                modules[module.Id] = new McpModuleCatalogue(at, module.Collections);
            }
        }

        keyValues.SetValue(CatalogueKey, JsonSerializer.Serialize(new McpToolCatalogue(report.UmbrellaVersion, modules), Json));
    }

    public IReadOnlyDictionary<string, McpProductOverride> GetUserOverrides(Guid userKey) =>
        NormalizeOverrides(Read<Dictionary<string, McpProductOverride?>>(UserOverridesKeyPrefix + userKey.ToString("D")));

    /// <summary>IKeyValueService has no delete, so an empty map blanks the row; readers skip blank values.</summary>
    public void SetUserOverrides(Guid userKey, IReadOnlyDictionary<string, McpProductOverride> overrides) =>
        keyValues.SetValue(
            UserOverridesKeyPrefix + userKey.ToString("D"),
            overrides.Count == 0 ? "" : JsonSerializer.Serialize(overrides, Json));

    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, McpProductOverride>> GetAllUserOverrides()
    {
        var result = new Dictionary<Guid, IReadOnlyDictionary<string, McpProductOverride>>();
        foreach ((string key, string? _) in keyValues.FindByKeyPrefix(UserOverridesKeyPrefix) ?? new Dictionary<string, string?>())
        {
            if (Guid.TryParse(key[UserOverridesKeyPrefix.Length..], out Guid userKey)
                && GetUserOverrides(userKey) is { Count: > 0 } overrides)
            {
                result[userKey] = overrides;
            }
        }

        return result;
    }

    public McpToolCatalogue? GetUserCatalogue(Guid userKey) => ReadCatalogue(UserCatalogueKeyPrefix + userKey.ToString("D"));

    public void SetUserCatalogue(Guid userKey, McpCatalogueReport report, DateTimeOffset at)
    {
        var modules = new Dictionary<string, McpModuleCatalogue>(StringComparer.Ordinal);
        foreach (McpModuleReport module in report.Modules)
        {
            modules[module.Id] = new McpModuleCatalogue(at, module.Collections);
        }

        keyValues.SetValue(
            UserCatalogueKeyPrefix + userKey.ToString("D"),
            JsonSerializer.Serialize(new McpToolCatalogue(report.UmbrellaVersion, modules), Json));
    }

    public IReadOnlyDictionary<Guid, McpToolCatalogue> GetAllUserCatalogues()
    {
        var result = new Dictionary<Guid, McpToolCatalogue>();
        foreach ((string key, string? _) in keyValues.FindByKeyPrefix(UserCatalogueKeyPrefix) ?? new Dictionary<string, string?>())
        {
            if (Guid.TryParse(key[UserCatalogueKeyPrefix.Length..], out Guid userKey) && GetUserCatalogue(userKey) is { } catalogue)
            {
                result[userKey] = catalogue;
            }
        }

        return result;
    }

    /// <summary>IKeyValueService has no delete, so the row is blanked; readers skip blank values.</summary>
    public void ClearUserCatalogue(Guid userKey) => keyValues.SetValue(UserCatalogueKeyPrefix + userKey.ToString("D"), "");

    /// <summary>Drops entries without a valid level (a hand-edited row), so that product follows the defaults.</summary>
    private static Dictionary<string, McpProductOverride> NormalizeOverrides(Dictionary<string, McpProductOverride?>? stored)
    {
        var result = new Dictionary<string, McpProductOverride>(StringComparer.Ordinal);
        foreach ((string productId, McpProductOverride? value) in stored ?? [])
        {
            if (value is not null && McpToolLevel.IsValid(value.Level))
            {
                bool cms = productId == McpProducts.RequiredId;
                result[productId] = value with
                {
                    DisabledCollections = (cms ? RenamedCmsNames.Collections(value.DisabledCollections) : value.DisabledCollections) ?? [],
                    DisabledTools = (cms ? RenamedCmsNames.Tools(value.DisabledTools) : value.DisabledTools) ?? [],
                };
            }
        }

        return result;
    }

    /// <summary>Switched-off names per product, with the CMS names from before Umbraco 19 translated.</summary>
    private Dictionary<string, IReadOnlyList<string>> ReadNames(
        string key, Func<IReadOnlyList<string>?, IReadOnlyList<string>?> translateCms)
    {
        Dictionary<string, IReadOnlyList<string>> names = Read<Dictionary<string, IReadOnlyList<string>>>(key) ?? [];
        if (names.TryGetValue(McpProducts.RequiredId, out IReadOnlyList<string>? cms) && translateCms(cms) is { } translated)
        {
            names[McpProducts.RequiredId] = translated;
        }

        return names;
    }

    private McpToolCatalogue? ReadCatalogue(string key) =>
        Read<McpToolCatalogue>(key) is { Modules: not null } c ? RenamedCmsNames.WithoutReplacedGroups(c) : null;

    private T? Read<T>(string key)
        where T : class
    {
        string? value = keyValues.GetValue(key);
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(value, Json);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "The stored MCP tool settings ({Key}) are not valid JSON and are ignored.", key);
            return null;
        }
    }
}

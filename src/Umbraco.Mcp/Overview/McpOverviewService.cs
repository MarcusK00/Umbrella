using System.Globalization;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Mcp.ApiUser;
using Umbraco.Mcp.Capabilities;
using Umbraco.Mcp.Client;
using Umbraco.Mcp.Connections;
using Umbraco.Mcp.Detection;
using Umbraco.Mcp.ToolSettings;

namespace Umbraco.Mcp.Overview;

/// <inheritdoc />
public sealed class McpOverviewService(
    IMcpCapabilitiesService capabilities,
    IMcpToolSettingsStore toolSettings,
    IMcpApiUserProvider apiUsers,
    IMcpCreatedUserStore created,
    IMcpApiUserDirectory directory,
    IEnumerable<IMcpProductDetector> detectors,
    ILogger<McpOverviewService> logger) : IMcpOverviewService
{
    public async Task<McpOverview> GetOverviewAsync()
    {
        McpCapabilities? caps = Read(() => capabilities.GetCapabilities(), "the detected products");
        McpToolCatalogue? catalogue = Read(toolSettings.GetCatalogue, "what the MCP server last reported");
        IReadOnlyList<McpApiUser>? users = null;
        try
        {
            users = await apiUsers.GetConnectedAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read the API users the MCP server connected as. The overview leaves them out.");
        }

        IReadOnlyDictionary<Guid, McpToolCatalogue> userCatalogues = ReadConnectedCatalogues(users);

        string addonVersion = caps?.AddonVersion ?? McpAddon.Version;
        IReadOnlyList<McpProductStatus> products = caps?.Products ?? [];
        var sectionByProduct = detectors.ToDictionary(d => d.Id, d => d.SectionAlias);
        IReadOnlyList<McpApiUser> notConnected = await ReadNotConnectedAsync(users);
        var userCapabilities = new Dictionary<Guid, McpCapabilities>();
        foreach (McpApiUser u in (users ?? []).Concat(notConnected))
        {
            if (Read(() => capabilities.GetCapabilities(u.Key), $"the tool access of \"{u.Name}\"") is { } own)
            {
                userCapabilities[u.Key] = own;
            }
        }

        McpToolCatalogue defaultCatalogue = McpCatalogueFallback.Highest(
            userCatalogues,
            catalogue ?? McpToolCatalogue.Empty,
            (users ?? []).Select(u => u.Key).ToHashSet());

        return new McpOverview(
            addonVersion,
            BuildFindings(caps, catalogue, users, sectionByProduct, addonVersion, userCatalogues, userCapabilities),
            products.Select(p => BuildProduct(p, sectionByProduct.GetValueOrDefault(p.Id), defaultCatalogue)).ToList(),
            BuildServer(catalogue, addonVersion),
            (users ?? []).Select(u => BuildUser(
                    u,
                    products,
                    sectionByProduct,
                    userCatalogues.GetValueOrDefault(u.Key),
                    userCapabilities.GetValueOrDefault(u.Key),
                    connected: true))
                .Concat(notConnected.Select(u => BuildUser(
                    u,
                    products,
                    sectionByProduct,
                    ownCatalogue: null,
                    userCapabilities.GetValueOrDefault(u.Key),
                    connected: false)))
                .ToList());
    }

    /// <summary>
    /// The API users the New connection flow created that have not connected yet, sorted by name. A user that no
    /// longer exists, or is no longer an API user, is left out. Reading them failing leaves them all out.
    /// </summary>
    private async Task<IReadOnlyList<McpApiUser>> ReadNotConnectedAsync(IReadOnlyList<McpApiUser>? connected)
    {
        var result = new List<McpApiUser>();
        try
        {
            var connectedKeys = (connected ?? []).Select(u => u.Key).ToHashSet();
            foreach (McpConnection record in created.GetAll().Where(c => !connectedKeys.Contains(c.UserKey)))
            {
                if (await directory.GetAsync(record.UserKey) is not { } info)
                {
                    continue;
                }

                result.Add(new McpApiUser(
                    info.Key,
                    info.Name,
                    info.State,
                    info.AllowedSections ?? [],
                    info.ClientIds,
                    record.LastConnected,
                    info.Groups));
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read the API users created from the dashboard. The overview leaves them out.");
            return [];
        }

        return result.OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private T? Read<T>(Func<T> read, string what) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read {What}. The overview leaves it out.", what);
            return null;
        }
    }

    /// <summary>
    /// What each connected API user's MCP server last reported, for the users that have a report of their own. Empty when
    /// there are none, or when reading them failed: the overview then falls back to the shared report.
    /// </summary>
    private IReadOnlyDictionary<Guid, McpToolCatalogue> ReadConnectedCatalogues(IReadOnlyList<McpApiUser>? users)
    {
        var result = new Dictionary<Guid, McpToolCatalogue>();
        if (users is not { Count: > 0 })
        {
            return result;
        }

        IReadOnlyDictionary<Guid, McpToolCatalogue>? all = Read(toolSettings.GetAllUserCatalogues, "what each API user's MCP server last reported");
        foreach (McpApiUser user in users.DistinctBy(u => u.Key))
        {
            if (all is not null && all.TryGetValue(user.Key, out McpToolCatalogue? own) && HasReport(own))
            {
                result[user.Key] = own;
            }
        }

        return result;
    }

    /// <summary>A catalogue counts as a report only with a version and at least one module.</summary>
    private static bool HasReport(McpToolCatalogue? catalogue) =>
        catalogue is not null && !string.IsNullOrEmpty(catalogue.UmbrellaVersion) && catalogue.Modules.Count > 0;

    /// <summary>
    /// When the last report was made. Every module in one report gets the same time (<c>MergeCatalogue</c>),
    /// so a module with an older time was not part of the latest start.
    /// </summary>
    private static DateTimeOffset LatestReportedAt(McpToolCatalogue catalogue) => catalogue.Modules.Values.Max(m => m.ReportedAt);

    private static string AccessLevel(McpProductStatus p) =>
        p.Off ? McpToolLevel.Off : p.ReadOnly ? McpToolLevel.ReadOnly : p.NoDestructive ? McpToolLevel.NoDestructive : McpToolLevel.Full;

    private static McpOverviewProduct BuildProduct(McpProductStatus p, string? sectionAlias, McpToolCatalogue defaultCatalogue)
    {
        McpModuleCatalogue? module = defaultCatalogue.Modules.GetValueOrDefault(p.Id);
        int? totalToolCount = module?.Collections.Sum(c => c.ToolCount);
        int? toolCount = module is not null ? McpToolCounts.Effective(module, p) : p.Off ? 0 : null;
        return new(p.Id, p.DisplayName, p.Installed, p.Enabled, p.Version, p.Issues, AccessLevel(p), sectionAlias, toolCount, totalToolCount);
    }

    private static McpServerReport? BuildServer(McpToolCatalogue? catalogue, string addonVersion)
    {
        if (!HasReport(catalogue))
        {
            return null;
        }

        return new McpServerReport(
            catalogue!.UmbrellaVersion!,
            LatestReportedAt(catalogue),
            string.Equals(catalogue.UmbrellaVersion, addonVersion, StringComparison.Ordinal));
    }

    private static McpOverviewApiUser BuildUser(
        McpApiUser user,
        IReadOnlyList<McpProductStatus> products,
        IReadOnlyDictionary<string, string?> sectionByProduct,
        McpToolCatalogue? ownCatalogue,
        McpCapabilities? userCapabilities,
        bool connected)
    {
        var reachable = new List<string>();
        var unreachable = new List<string>();
        // A product switched off for the user (its own settings, else the defaults) needs no section.
        IReadOnlyList<McpProductStatus> loadable = (userCapabilities?.Products ?? products).Where(p => !p.Off).ToList();
        foreach ((McpProductStatus p, string section) in ProductsWithSection(loadable, sectionByProduct))
        {
            (user.AllowedSections.Contains(section, StringComparer.OrdinalIgnoreCase) ? reachable : unreachable).Add(p.DisplayName);
        }

        // Without the section the product's API refuses every tool, so the user gets none of them.
        List<McpOverviewAccess> access = (userCapabilities?.Products ?? [])
            .Where(p => p.Installed && p.Enabled)
            .Select(p =>
            {
                bool sectionAccess = !unreachable.Contains(p.DisplayName);
                return new McpOverviewAccess(
                    p.Id, p.DisplayName, AccessLevel(p), p.SettingsScope, sectionAccess ? ToolCount(ownCatalogue, p) : 0, sectionAccess,
                    sectionAccess && AccessLevel(p) != McpToolLevel.Off ? p.DisabledTools.Count : 0,
                    sectionAccess ? SizeBytes(ownCatalogue, p) : 0);
            })
            .ToList();
        return new McpOverviewApiUser(
            user.Key,
            user.Name,
            user.ClientIds.ToList(),
            McpUserStates.Name(user.State),
            connected ? user.LastConnected : null,
            reachable,
            unreachable,
            ownCatalogue?.UmbrellaVersion,
            ownCatalogue is null ? null : LatestReportedAt(ownCatalogue),
            access.Count == 0 || access.Any(a => a.ToolCount is null) ? null : access.Sum(a => a.ToolCount),
            access,
            (user.Groups ?? []).Order(StringComparer.OrdinalIgnoreCase).ToList(),
            user.AllowedSections.ToList(),
            connected,
            access.Count == 0 || access.Any(a => a.SizeBytes is null) ? null : access.Sum(a => a.SizeBytes));
    }

    /// <summary>
    /// The tools a user's last start got from a product with the settings the site now resolves for it. A catalogue is
    /// replaced on every start, so a product missing from it was not loaded: none.
    /// </summary>
    private static int? ToolCount(McpToolCatalogue? ownCatalogue, McpProductStatus product) =>
        ownCatalogue is null ? null
        : ownCatalogue.Modules.TryGetValue(product.Id, out McpModuleCatalogue? module) ? McpToolCounts.Effective(module, product)
        : 0;

    private static int? SizeBytes(McpToolCatalogue? ownCatalogue, McpProductStatus product) =>
        ownCatalogue is null ? null
        : ownCatalogue.Modules.TryGetValue(product.Id, out McpModuleCatalogue? module) ? McpToolCounts.EffectiveSizeBytes(module, product)
        : 0;

    /// <summary>Installed and enabled products whose tools need a backoffice section. CMS needs none.</summary>
    private static IEnumerable<(McpProductStatus Product, string Section)> ProductsWithSection(
        IEnumerable<McpProductStatus> products,
        IReadOnlyDictionary<string, string?> sectionByProduct)
    {
        foreach (McpProductStatus p in products.Where(p => p.Installed && p.Enabled))
        {
            if (sectionByProduct.TryGetValue(p.Id, out string? section) && section is not null)
            {
                yield return (p, section);
            }
        }
    }

    /// <summary>
    /// The findings, with the wording of the MCP health checks, as plain text. A null input means reading it failed.
    /// Warnings come first; within a severity, products, then server, then API users. When connected API users have a
    /// report of their own (<paramref name="userCatalogues"/>), the server findings are one version note per older
    /// umbrella-mcp version, naming its users, and the shared report is not looked at.
    /// </summary>
    internal static IReadOnlyList<McpFinding> BuildFindings(
        McpCapabilities? caps,
        McpToolCatalogue? catalogue,
        IReadOnlyList<McpApiUser>? users,
        IReadOnlyDictionary<string, string?> sectionByProduct,
        string addonVersion,
        IReadOnlyDictionary<Guid, McpToolCatalogue>? userCatalogues = null,
        IReadOnlyDictionary<Guid, McpCapabilities>? userCapabilities = null)
    {
        var productFindings = new List<McpFinding>();
        var serverFindings = new List<McpFinding>();
        var userFindings = new List<McpFinding>();

        if (caps is null)
        {
            productFindings.Add(new(McpFinding.Info, McpFindingArea.Products, "Could not read the detected products. See the log."));
        }
        else
        {
            foreach (McpProductStatus p in caps.Products.Where(p => p.Issues.Count > 0 || p.Installed))
            {
                string name = p.Version is null ? p.DisplayName : $"{p.DisplayName} {p.Version}";
                if (p.Issues.Count > 0 || !p.Enabled)
                {
                    string detail = p.Issues.Count > 0 ? string.Join(" ", p.Issues) : "Installed, but its API is not available.";
                    productFindings.Add(new(McpFinding.Warning, McpFindingArea.Products, $"{name}: {detail}"));
                }
                else if (NotLoadedBy(p, users ?? [], sectionByProduct, userCatalogues, userCapabilities) is { Count: > 0 } missed)
                {
                    productFindings.Add(new(McpFinding.Warning, McpFindingArea.Products,
                        $"{name}: installed, but not loaded when {JoinNames(missed)} last started umbrella-mcp. Its umbrella-health-check tool says why."));
                }

                if (p.Issues.Count == 0 && p.Enabled
                    && IgnoringDisabledTools(p, users ?? [], userCatalogues, userCapabilities) is { Count: > 0 } ignoring)
                {
                    int count = (userCapabilities?.GetValueOrDefault(users!.First(u => ignoring[0] == $"\"{u.Name}\"").Key)?.Products
                        .FirstOrDefault(x => x.Id == p.Id) ?? p).DisabledTools.Count;
                    productFindings.Add(new(McpFinding.Warning, McpFindingArea.Products,
                        $"{p.DisplayName}: {(count == 1 ? "1 tool is" : $"{count} tools are")} switched off, but the MCP server of {JoinNames(ignoring)} is older and still offers them. {UseAddonVersion(addonVersion)}"));
                }
            }
        }

        if (userCatalogues is { Count: > 0 })
        {
            serverFindings.AddRange(BuildUserVersionFindings(users ?? [], userCatalogues, addonVersion));
        }
        else if (catalogue is null)
        {
            serverFindings.Add(new(McpFinding.Info, McpFindingArea.Server, "Could not read what the MCP server last reported. See the log."));
        }
        else if (!HasReport(catalogue))
        {
            serverFindings.Add(new(McpFinding.Info, McpFindingArea.Server,
                "The MCP server has not reported to this site yet. It reports when your AI tool starts it."));
        }
        else if (!string.Equals(catalogue.UmbrellaVersion, addonVersion, StringComparison.Ordinal))
        {
            serverFindings.Add(new(McpFinding.Info, McpFindingArea.Server,
                $"The MCP server last started as umbrella-mcp {catalogue.UmbrellaVersion} on {FormatUtc(LatestReportedAt(catalogue))}. {UseAddonVersion(addonVersion)}"));
        }

        if (users is null)
        {
            userFindings.Add(new(McpFinding.Info, McpFindingArea.ApiUsers, "Could not read the API users the MCP server connected as. See the log."));
        }
        else if (users.Count == 0)
        {
            userFindings.Add(new(McpFinding.Info, McpFindingArea.ApiUsers,
                "No MCP server has connected to this site yet. The MCP server connects when your AI tool starts it; start it, then check again."));
        }
        else
        {
            foreach (McpApiUser user in users)
            {
                userFindings.AddRange(BuildUserFindings(user));
            }
        }

        // OrderBy is stable, so the area and input order inside a severity is kept.
        return productFindings.Concat(serverFindings).Concat(userFindings)
            .OrderBy(f => f.Severity == McpFinding.Warning ? 0 : 1)
            .ToList();
    }

    /// <summary>
    /// The connected API users whose last start should have loaded the product but did not: their own settings (else the
    /// defaults) leave it on and their groups grant its section. Only users with a report of their own count; that report
    /// is replaced on every start, so a module missing from it was not loaded.
    /// </summary>
    private static List<string> NotLoadedBy(
        McpProductStatus product,
        IReadOnlyList<McpApiUser> users,
        IReadOnlyDictionary<string, string?> sectionByProduct,
        IReadOnlyDictionary<Guid, McpToolCatalogue>? userCatalogues,
        IReadOnlyDictionary<Guid, McpCapabilities>? userCapabilities)
    {
        var missed = new List<string>();
        foreach (McpApiUser user in users)
        {
            if (userCatalogues?.GetValueOrDefault(user.Key) is not { } own || own.Modules.ContainsKey(product.Id))
            {
                continue;
            }

            McpProductStatus resolved = userCapabilities?.GetValueOrDefault(user.Key)?.Products.FirstOrDefault(p => p.Id == product.Id) ?? product;
            bool sectionAccess = sectionByProduct.GetValueOrDefault(product.Id) is not { } section
                || user.AllowedSections.Contains(section, StringComparer.OrdinalIgnoreCase);
            if (!resolved.Off && sectionAccess)
            {
                missed.Add($"\"{user.Name}\"");
            }
        }

        return missed;
    }

    /// <summary>
    /// The connected users whose resolved settings switch tools off in the product while their last start reported the
    /// module without per-tool lists: an older server that ignores the switches. Users without a report of their own are
    /// not judged.
    /// </summary>
    private static List<string> IgnoringDisabledTools(
        McpProductStatus product,
        IReadOnlyList<McpApiUser> users,
        IReadOnlyDictionary<Guid, McpToolCatalogue>? userCatalogues,
        IReadOnlyDictionary<Guid, McpCapabilities>? userCapabilities)
    {
        var names = new List<string>();
        foreach (McpApiUser user in users)
        {
            if (userCatalogues?.GetValueOrDefault(user.Key) is not { } own
                || !own.Modules.TryGetValue(product.Id, out McpModuleCatalogue? module)
                || module.Collections.Any(c => c.Tools is not null))
            {
                continue;
            }

            McpProductStatus resolved = userCapabilities?.GetValueOrDefault(user.Key)?.Products.FirstOrDefault(p => p.Id == product.Id) ?? product;
            if (resolved.DisabledTools.Count > 0 && !resolved.Off)
            {
                names.Add($"\"{user.Name}\"");
            }
        }

        return names;
    }

    private static string JoinNames(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";

    private static string FormatUtc(DateTimeOffset at) => $"{at.UtcDateTime.ToString("dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture)} UTC";

    /// <summary>
    /// A version mismatch is a note: the server still works, and after an add-on upgrade every user's config needs the new
    /// version, so one line per version, naming its users, instead of one per user.
    /// </summary>
    private static IEnumerable<McpFinding> BuildUserVersionFindings(
        IReadOnlyList<McpApiUser> users,
        IReadOnlyDictionary<Guid, McpToolCatalogue> userCatalogues,
        string addonVersion)
    {
        IEnumerable<IGrouping<string?, McpApiUser>> byVersion = users
            .Where(u => userCatalogues.TryGetValue(u.Key, out McpToolCatalogue? own)
                && !string.Equals(own.UmbrellaVersion, addonVersion, StringComparison.Ordinal))
            .GroupBy(u => userCatalogues[u.Key].UmbrellaVersion);
        foreach (IGrouping<string?, McpApiUser> group in byVersion)
        {
            yield return new(McpFinding.Info, McpFindingArea.Server,
                $"{JoinNames(group.Select(u => $"\"{u.Name}\"").ToList())} last started umbrella-mcp {group.Key}. {UseAddonVersion(addonVersion)}");
        }
    }

    private static string UseAddonVersion(string addonVersion) =>
        $"Set {McpClientConfig.NpmPackage}@{addonVersion}, the add-on's version, in the AI tool's MCP configuration.";

    /// <summary>
    /// Only a user that cannot sign in is a finding. Missing section access and products that are not installed are
    /// choices, not faults, so they are not reported here (the Overview's access table shows them as "No access").
    /// </summary>
    private static IEnumerable<McpFinding> BuildUserFindings(McpApiUser user)
    {
        string? blocked = user.State switch
        {
            UserState.Disabled => "disabled",
            UserState.LockedOut => "locked out",
            _ => null,
        };
        if (blocked is not null)
        {
            string name = user.ClientIds.Count > 0
                ? $"\"{user.Name}\" ({string.Join(", ", user.ClientIds)})"
                : $"\"{user.Name}\"";
            yield return new(McpFinding.Warning, McpFindingArea.ApiUsers,
                $"The API user {name} is {blocked}, so the MCP server can no longer sign in with it.");
        }
    }
}

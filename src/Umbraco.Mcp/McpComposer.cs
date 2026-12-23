using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Infrastructure.BackgroundJobs;
using Umbraco.Mcp.ApiUser;
using Umbraco.Mcp.Capabilities;
using Umbraco.Mcp.Connections;
using Umbraco.Mcp.Dashboard;
using Umbraco.Mcp.Detection;
using Umbraco.Mcp.Detection.Detectors;
using Umbraco.Mcp.Overview;
using Umbraco.Mcp.Rewind;
using Umbraco.Mcp.ToolSettings;

namespace Umbraco.Mcp;

public sealed class McpComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        builder.Services.AddSingleton<ILoadedAssemblyProvider, AppDomainLoadedAssemblyProvider>();
        builder.Services.AddSingleton<IRegisteredApiProvider, ActionDescriptorRegisteredApiProvider>();

        // One line per product. Order here is the order products appear in capabilities and health.
        builder.Services.AddSingleton<IMcpProductDetector, CmsDetector>();
        builder.Services.AddSingleton<IMcpProductDetector, FormsDetector>();
        builder.Services.AddSingleton<IMcpProductDetector, AutomateDetector>();
        builder.Services.AddSingleton<IMcpProductDetector, EngageDetector>();

        builder.Services.AddSingleton<IMcpCapabilitiesService, McpCapabilitiesService>();
        builder.Services.AddSingleton<IMcpConnectionStore, KeyValueMcpConnectionStore>();
        builder.Services.AddSingleton<IMcpCreatedUserStore, KeyValueMcpCreatedUserStore>();
        builder.Services.AddSingleton<IMcpToolSettingsStore, KeyValueMcpToolSettingsStore>();
        builder.Services.AddScoped<IMcpApiUserProvider, ConnectedMcpApiUserProvider>();
        builder.Services.AddScoped<IMcpApiUserDirectory, UserServiceMcpApiUserDirectory>();
        builder.Services.AddScoped<IMcpOverviewService, McpOverviewService>();

        // Rewind. Its tables come from RewindMigrationPlan, which Umbraco finds by itself.
        builder.Services.Configure<RewindOptions>(builder.Config.GetSection("Umbraco:Mcp:Rewind"));
        builder.Services.AddSingleton<IRewindRepository, RewindRepository>();
        builder.Services.AddSingleton<IDistributedBackgroundJob, RewindCleanupJob>();

        // The dashboard's ES modules have no version in their address; make browsers revalidate them.
        builder.Services.AddTransient<IStartupFilter, McpDashboardCacheStartupFilter>();
    }
}

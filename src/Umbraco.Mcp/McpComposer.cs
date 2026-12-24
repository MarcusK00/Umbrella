using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Core.Notifications;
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
        AddRewindRecording(builder);
        // Scoped, as ASP.NET's authorization service is made per request.
        builder.Services.AddScoped<IRewindPermissions, RewindPermissions>();
        builder.Services.AddScoped<IRewindUndoService, RewindUndoService>();
        builder.Services.AddScoped<IRewindNames, RewindNames>();
        builder.Services.AddScoped<RewindComparer>();

        // The dashboard's ES modules have no version in their address; make browsers revalidate them.
        builder.Services.AddTransient<IStartupFilter, McpDashboardCacheStartupFilter>();
    }

    // Records what an API user changes. The recorder is one per process: its lock and the states of background work
    // are shared, while Umbraco may make a handler per notification.
    private static void AddRewindRecording(IUmbracoBuilder builder)
    {
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<RewindRestorer>();
        builder.Services.AddSingleton<IRewindContentAccess, RewindContentAccess>();
        builder.Services.AddSingleton<IRewindScope, RewindScope>();
        builder.Services.AddSingleton<IRewindCallerProvider, RewindCallerProvider>();
        builder.Services.AddSingleton<RewindRecorder>();
        // For what the notifications below don't tell: the other products, and the rest of the CMS.
        builder.Services.AddScoped<RewindToolFilter>();
        builder.Services.Configure<MvcOptions>(mvc => mvc.Filters.AddService<RewindToolFilter>());

        builder.AddNotificationHandler<ContentSavingNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ContentPublishingNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ContentPublishedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ContentUnpublishingNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ContentMovingNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ContentMovingToRecycleBinNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ContentCopiedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ContentDeletedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ElementSavingNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ElementPublishingNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ElementUnpublishingNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ElementMovingNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ElementMovingToRecycleBinNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ElementCopiedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ElementDeletedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<MediaSavingNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<MediaMovingNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<MediaMovingToRecycleBinNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<MediaDeletedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ContentTypeSavedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<ContentTypeDeletedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<MediaTypeSavedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<MediaTypeDeletedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<DataTypeSavedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<DataTypeDeletedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<TemplateSavedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<TemplateDeletedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<DictionaryItemSavedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<DictionaryItemDeletedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<EntityContainerMovedNotification, RewindNotificationHandlers>();
        builder.AddNotificationHandler<EntityContainerMovedToRecycleBinNotification, RewindNotificationHandlers>();
    }
}

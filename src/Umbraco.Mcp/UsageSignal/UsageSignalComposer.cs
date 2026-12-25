using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Infrastructure.BackgroundJobs;

namespace Umbraco.Mcp.UsageSignal;

/// <summary>The weekly usage signal: one anonymous message for each week an AI tool used the site, after a person's yes.</summary>
public sealed class UsageSignalComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        builder.Services.Configure<UsageSignalOptions>(builder.Config.GetSection("Umbraco:Mcp:UsageSignal"));
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IUsageSignalStore, KeyValueUsageSignalStore>();
        builder.Services.AddSingleton<IUsageSignalGate, UsageSignalGate>();
        builder.Services.AddSingleton<UsageNotes>();
        builder.Services.AddScoped<UsageFilter>();
        builder.Services.Configure<MvcOptions>(mvc => mvc.Filters.AddService<UsageFilter>());
        UsageSignalSender.AddClient(builder.Services);
        builder.Services.AddSingleton<IUsageSignalSender, UsageSignalSender>();
        builder.Services.AddSingleton<IDistributedBackgroundJob, UsageSignalJob>();
    }
}

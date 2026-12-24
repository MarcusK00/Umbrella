using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;

namespace Umbraco.Mcp.Marking;

/// <summary>Marking: pointing at a place on the site and asking one's own AI tool to change it.</summary>
public sealed class MarkingComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        builder.Services.Configure<MarkingOptions>(builder.Config.GetSection("Umbraco:Mcp:Marking"));
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IMarkingGate, MarkingGate>();
        builder.Services.AddSingleton<IMarkingPeopleStore, KeyValueMarkingPeopleStore>();
        builder.Services.AddSingleton<IMarkingPeople, MarkingPeople>();
        builder.Services.AddSingleton<IMarkingCodes, MarkingCodes>();
        builder.Services.AddSingleton<IMarkQueue, MarkQueue>();
        builder.Services.AddSingleton<IMarkOwnerFinder, MarkOwnerFinder>();
        builder.Services.AddSingleton<IMarkingRulesStore, KeyValueMarkingRulesStore>();
        builder.Services.AddScoped<IMarkingAccess, MarkingAccess>();

        // Both only change pages for people who may mark, and nothing at all while the setting is off.
        builder.Services.AddTransient<IStartupFilter, MarkingPageStartupFilter>();
        if (builder.Config.GetValue<bool>("Umbraco:Mcp:Marking:Enabled"))
        {
            WrapViewEngine(builder.Services);
        }
    }
    internal static void WrapViewEngine(IServiceCollection services)
    {
        ServiceDescriptor? engine = services.LastOrDefault(d => d.ServiceType == typeof(ICompositeViewEngine) && !d.IsKeyedService);
        if (engine is null)
        {
            return;
        }

        services.Remove(engine);
        services.AddSingleton<ICompositeViewEngine>(provider => new MarkingViewEngine(
            (ICompositeViewEngine)(engine.ImplementationInstance
                ?? engine.ImplementationFactory?.Invoke(provider)
                ?? ActivatorUtilities.CreateInstance(provider, engine.ImplementationType!)),
            provider.GetRequiredService<IHttpContextAccessor>()));
    }
}

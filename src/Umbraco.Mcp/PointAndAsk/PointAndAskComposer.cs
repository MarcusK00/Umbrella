using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;

namespace Umbraco.Mcp.PointAndAsk;

/// <summary>Point &amp; ask: pointing at a place on the site and asking one's own AI tool to change it.</summary>
public sealed class PointAndAskComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        builder.Services.Configure<PointAndAskOptions>(builder.Config.GetSection("Umbraco:Mcp:PointAndAsk"));
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IPointAndAskGate, PointAndAskGate>();
        builder.Services.AddSingleton<IPointAndAskPeopleStore, KeyValuePointAndAskPeopleStore>();
        builder.Services.AddSingleton<IPointAndAskPeople, PointAndAskPeople>();
        builder.Services.AddSingleton<IPointAndAskCodes, PointAndAskCodes>();
        builder.Services.AddSingleton<IAskQueue, AskQueue>();
        builder.Services.AddSingleton<IAskOwnerFinder, AskOwnerFinder>();
        builder.Services.AddSingleton<IPointAndAskRulesStore, KeyValuePointAndAskRulesStore>();
        builder.Services.AddScoped<IPointAndAskAccess, PointAndAskAccess>();

        // Both only change pages for people who may use it, and nothing at all while the setting is false.
        builder.Services.AddTransient<IStartupFilter, PointAndAskPageStartupFilter>();
        if (builder.Config.GetValue("Umbraco:Mcp:PointAndAsk:Enabled", new PointAndAskOptions().Enabled))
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
        services.AddSingleton<ICompositeViewEngine>(provider => new PointAndAskViewEngine(
            (ICompositeViewEngine)(engine.ImplementationInstance
                ?? engine.ImplementationFactory?.Invoke(provider)
                ?? ActivatorUtilities.CreateInstance(provider, engine.ImplementationType!)),
            provider.GetRequiredService<IHttpContextAccessor>()));
    }
}

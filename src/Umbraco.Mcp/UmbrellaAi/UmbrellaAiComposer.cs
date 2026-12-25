using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;

namespace Umbraco.Mcp.UmbrellaAi;

/// <summary>Umbrella AI: pointing at a place on the site and asking one's own AI tool to change it.</summary>
public sealed class UmbrellaAiComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        builder.Services.Configure<UmbrellaAiOptions>(builder.Config.GetSection("Umbraco:Mcp:UmbrellaAi"));
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IUmbrellaAiGate, UmbrellaAiGate>();
        builder.Services.AddSingleton<IUmbrellaAiPeopleStore, KeyValueUmbrellaAiPeopleStore>();
        builder.Services.AddSingleton<IUmbrellaAiPeople, UmbrellaAiPeople>();
        builder.Services.AddSingleton<IUmbrellaAiCodes, UmbrellaAiCodes>();
        builder.Services.AddSingleton<IAskQueue, AskQueue>();
        builder.Services.AddSingleton<IAskOwnerFinder, AskOwnerFinder>();
        builder.Services.AddSingleton<IUmbrellaAiRulesStore, KeyValueUmbrellaAiRulesStore>();
        builder.Services.AddScoped<IUmbrellaAiAccess, UmbrellaAiAccess>();

        // Both only change pages for people who may use it, and nothing at all while the setting is false.
        builder.Services.AddTransient<IStartupFilter, UmbrellaAiPageStartupFilter>();
        if (builder.Config.GetValue("Umbraco:Mcp:UmbrellaAi:Enabled", new UmbrellaAiOptions().Enabled))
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
        services.AddSingleton<ICompositeViewEngine>(provider => new UmbrellaAiViewEngine(
            (ICompositeViewEngine)(engine.ImplementationInstance
                ?? engine.ImplementationFactory?.Invoke(provider)
                ?? ActivatorUtilities.CreateInstance(provider, engine.ImplementationType!)),
            provider.GetRequiredService<IHttpContextAccessor>()));
    }
}

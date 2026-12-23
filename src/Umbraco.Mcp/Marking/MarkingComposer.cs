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
        builder.Services.AddSingleton<IMarkQueue, MarkQueue>();
        builder.Services.AddSingleton<IMarkOwnerFinder, MarkOwnerFinder>();
        builder.Services.AddSingleton<IMarkingRulesStore, KeyValueMarkingRulesStore>();
        builder.Services.AddScoped<IMarkingAccess, MarkingAccess>();
    }
}

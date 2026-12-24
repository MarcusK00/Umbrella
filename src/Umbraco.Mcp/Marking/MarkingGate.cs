using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Configuration.Models;

namespace Umbraco.Mcp.Marking;

/// <summary>Whether marking is allowed on this site at all.</summary>
public interface IMarkingGate
{
    bool IsAllowed { get; }

    /// <summary>Whether the setting could not help either: marking never works on a live site.</summary>
    bool IsLiveSite { get; }
}

/// <summary>
/// Marking changes styles and templates, which are live at once, so it needs the setting and a site that isn't live.
/// ASP.NET's environment is Production unless something else is configured, so a forgotten setting refuses too.
/// </summary>
public sealed class MarkingGate(
    IOptionsMonitor<MarkingOptions> options,
    IOptionsMonitor<RuntimeSettings> runtime,
    IHostEnvironment environment) : IMarkingGate
{
    public bool IsAllowed =>
        options.CurrentValue.Enabled && !IsLiveSite;

    public bool IsLiveSite =>
        environment.IsProduction() || runtime.CurrentValue.Mode == RuntimeMode.Production;
}

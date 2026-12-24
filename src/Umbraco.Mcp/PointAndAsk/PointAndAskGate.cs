using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Configuration.Models;

namespace Umbraco.Mcp.PointAndAsk;

/// <summary>Whether Point &amp; ask is allowed on this site at all.</summary>
public interface IPointAndAskGate
{
    bool IsAllowed { get; }

    /// <summary>Whether the setting could not help either: Point &amp; ask never works on a live site.</summary>
    bool IsLiveSite { get; }
}

/// <summary>
/// Point &amp; ask changes styles and templates, which are live at once, so it needs a site that isn't live and a setting nobody has switched off.
/// ASP.NET's environment is Production unless something else is configured, so a site with nothing configured refuses.
/// </summary>
public sealed class PointAndAskGate(
    IOptionsMonitor<PointAndAskOptions> options,
    IOptionsMonitor<RuntimeSettings> runtime,
    IHostEnvironment environment) : IPointAndAskGate
{
    public bool IsAllowed =>
        options.CurrentValue.Enabled && !IsLiveSite;

    public bool IsLiveSite =>
        environment.IsProduction() || runtime.CurrentValue.Mode == RuntimeMode.Production;
}

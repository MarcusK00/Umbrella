namespace Umbraco.Mcp.PointAndAsk;

/// <summary>The settings in <c>Umbraco:Mcp:PointAndAsk</c>.</summary>
public sealed class PointAndAskOptions
{
    /// <summary>Whether people can point at places on the site's pages and ask for changes. On unless switched off; never has an effect on a live site.</summary>
    public bool Enabled { get; set; } = true;
}

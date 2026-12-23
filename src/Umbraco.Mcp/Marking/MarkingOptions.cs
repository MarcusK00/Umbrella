namespace Umbraco.Mcp.Marking;

/// <summary>The settings in <c>Umbraco:Mcp:Marking</c>.</summary>
public sealed class MarkingOptions
{
    /// <summary>Whether people can mark places on the site's pages. Never has an effect on a live site.</summary>
    public bool Enabled { get; set; }
}

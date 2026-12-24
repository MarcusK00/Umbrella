namespace Umbraco.Mcp.UmbrellaAi;

/// <summary>The settings in <c>Umbraco:Mcp:UmbrellaAi</c>.</summary>
public sealed class UmbrellaAiOptions
{
    /// <summary>Whether people can point at places on the site's pages and ask for changes. On unless switched off; never has an effect on a live site.</summary>
    public bool Enabled { get; set; } = true;
}

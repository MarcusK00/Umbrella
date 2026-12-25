namespace Umbraco.Mcp.UsageSignal;

/// <summary><c>Umbraco:Mcp:UsageSignal</c>.</summary>
public sealed class UsageSignalOptions
{
    /// <summary>False: never ask and never send, also after somebody said yes.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>For trying it out against a receiver of your own. Sites leave it empty.</summary>
    public string? Address { get; set; }
}

internal static class UsageSignalAddress
{
    /// <summary>Where released add-ons send it. While it is null, nothing is asked, noted or sent.</summary>
    internal static readonly string? Released = null;

    /// <summary>Null when there is none, or it isn't HTTPS and not on this computer either.</summary>
    public static Uri? Of(UsageSignalOptions options) =>
        Uri.TryCreate(options.Address ?? Released, UriKind.Absolute, out Uri? address)
        && (address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback))
            ? address
            : null;
}

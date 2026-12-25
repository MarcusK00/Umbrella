using System.Net.Http.Json;
using Microsoft.Extensions.Options;

namespace Umbraco.Mcp.UsageSignal;

/// <summary>
/// Everything that leaves the site: Umbrella's major version, and on how many days last week it was used
/// (<c>1</c>, <c>2-4</c> or <c>5-7</c>). People said yes to these two, so another field needs a new yes.
/// </summary>
public sealed record WeeklySignal(string Umbrella, string Days)
{
    internal static string Major => McpAddon.Version.Split('.')[0];
}

public interface IUsageSignalSender
{
    /// <summary>True when the receiver took it. Throws when it can't be reached.</summary>
    Task<bool> SendAsync(WeeklySignal signal);
}

/// <summary>
/// Sends with a client of its own, and not one of <see cref="IHttpClientFactory"/>: a site can give all of those a user
/// agent, extra headers or a retry, which would say whose signal it is or count it twice.
/// </summary>
public sealed class UsageSignalSender(IOptionsMonitor<UsageSignalOptions> options) : IUsageSignalSender
{
    public async Task<bool> SendAsync(WeeklySignal signal)
    {
        if (UsageSignalAddress.Of(options.CurrentValue) is not { } address)
        {
            return false;
        }

        // Once a week, so there is no connection worth keeping.
        using var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            // Or .NET adds the current trace id.
            ActivityHeadersPropagator = null,
        });
        client.Timeout = TimeSpan.FromSeconds(10);
        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri(address, "/v1/signal"), signal);
        return response.IsSuccessStatusCode;
    }
}

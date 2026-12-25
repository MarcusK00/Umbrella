using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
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

public sealed class UsageSignalSender(IHttpClientFactory clients, IOptionsMonitor<UsageSignalOptions> options)
    : IUsageSignalSender
{
    private const string ClientName = "UmbrellaUsageSignal";

    /// <summary>A client that adds nothing of its own to a request: no cookies, no trace id, and it logs no address.</summary>
    public static void AddClient(IServiceCollection services) =>
        services.AddHttpClient(ClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ActivityHeadersPropagator = null,
            })
            // They log every request at Information.
            .RemoveAllLoggers();

    public async Task<bool> SendAsync(WeeklySignal signal)
    {
        if (UsageSignalAddress.Of(options.CurrentValue) is not { } address)
        {
            return false;
        }

        using HttpClient client = clients.CreateClient(ClientName);
        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri(address, "/v1/signal"), signal);
        return response.IsSuccessStatusCode;
    }
}

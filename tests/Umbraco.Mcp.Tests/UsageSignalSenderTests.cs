using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Umbraco.Mcp.UsageSignal;

namespace Umbraco.Mcp.Tests;

/// <summary>Against a real listener, as only that shows everything that is sent.</summary>
[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class UsageSignalSenderTests : IDisposable
{
    private sealed class SiteHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Add("X-Correlation", "contoso-prod");
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed record Received(string Method, string? Path, string[] Headers, string Body);

    private readonly HttpListener _listener = new();
    private readonly List<Received> _received = [];
    private readonly string _address;
    private int _status = 204;

    public UsageSignalSenderTests()
    {
        var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        _address = $"http://127.0.0.1:{((IPEndPoint)free.LocalEndpoint).Port}";
        free.Stop();
        _listener.Prefixes.Add(_address + "/");
        _listener.Start();
        _ = AnswerAsync();
    }

    public void Dispose() => _listener.Close();

    private async Task AnswerAsync()
    {
        while (true)
        {
            HttpListenerContext call;
            try
            {
                call = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            using var body = new StreamReader(call.Request.InputStream);
            _received.Add(new Received(
                call.Request.HttpMethod, call.Request.RawUrl, call.Request.Headers.AllKeys!, await body.ReadToEndAsync()));
            call.Response.StatusCode = _status;
            if (_status == 302)
            {
                call.Response.RedirectLocation = _address + "/elsewhere";
            }

            call.Response.Close();
        }
    }

    private async Task<bool> Send(string? address)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        // What a site may set for all its clients; none of it may reach the signal.
        services.ConfigureHttpClientDefaults(all => all
            .ConfigureHttpClient(client => client.DefaultRequestHeaders.Add("User-Agent", "ContosoSite/1.0"))
            .AddHttpMessageHandler(() => new SiteHandler()));
        services.AddHttpClient();
        services.AddSingleton<IOptionsMonitor<UsageSignalOptions>>(
            new FixedOptions<UsageSignalOptions>(new UsageSignalOptions { Address = address }));
        services.AddSingleton<IUsageSignalSender, UsageSignalSender>();
        await using ServiceProvider provider = services.BuildServiceProvider();
        return await provider.GetRequiredService<IUsageSignalSender>().SendAsync(new WeeklySignal("17", "2-4"));
    }

    [Test]
    public async Task Sends_the_two_fields_and_nothing_else()
    {
        // .NET would add this activity's id as a traceparent header.
        using Activity activity = new Activity("request").Start();

        Assert.That(await Send(_address), Is.True);

        Received received = _received.Single();
        Assert.That((received.Method, received.Path), Is.EqualTo(("POST", "/v1/signal")));
        Assert.That(received.Body, Is.EqualTo("{\"umbrella\":\"17\",\"days\":\"2-4\"}"));
        Assert.That(received.Headers, Is.SubsetOf(new[] { "Host", "Content-Type", "Content-Length", "Transfer-Encoding" }));
    }

    [Test]
    public async Task An_error_is_not_sent()
    {
        _status = 500;

        Assert.That(await Send(_address), Is.False);
    }

    [Test]
    public async Task A_redirect_is_not_followed()
    {
        _status = 302;

        Assert.That(await Send(_address), Is.False);
        Assert.That(_received, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Without_an_address_nothing_is_sent() => Assert.That(await Send("nonsense"), Is.False);

    [Test]
    public void The_major_is_the_add_ons() =>
        Assert.That(WeeklySignal.Major, Is.EqualTo(McpAddon.Version.Split('.')[0]).And.Match("^(17|18|19)$"));
}

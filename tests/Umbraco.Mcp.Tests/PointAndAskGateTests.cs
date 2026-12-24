using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Mcp.PointAndAsk;

namespace Umbraco.Mcp.Tests;

[TestFixture]
public class PointAndAskGateTests
{
    [TestCase(true, "Development", RuntimeMode.BackofficeDevelopment, true)]
    [TestCase(true, "Staging", RuntimeMode.Development, true)]
    [TestCase(false, "Development", RuntimeMode.BackofficeDevelopment, false)]
    [TestCase(true, "Production", RuntimeMode.BackofficeDevelopment, false)]
    [TestCase(true, "production", RuntimeMode.BackofficeDevelopment, false)]
    [TestCase(true, "Development", RuntimeMode.Production, false)]
    public void It_needs_the_setting_and_a_site_that_is_not_live(
        bool enabled, string environment, RuntimeMode mode, bool expected)
    {
        var gate = new PointAndAskGate(
            new Monitor<PointAndAskOptions>(new PointAndAskOptions { Enabled = enabled }),
            new Monitor<RuntimeSettings>(new RuntimeSettings { Mode = mode }),
            new Host(environment));

        Assert.That(gate.IsAllowed, Is.EqualTo(expected));
    }

    [TestCase("Development", RuntimeMode.BackofficeDevelopment, false)]
    [TestCase("Staging", RuntimeMode.Development, false)]
    [TestCase("Production", RuntimeMode.BackofficeDevelopment, true)]
    [TestCase("Development", RuntimeMode.Production, true)]
    public void A_live_site_is_told_apart_from_one_where_the_setting_is_off(string environment, RuntimeMode mode, bool expected)
    {
        var gate = new PointAndAskGate(
            new Monitor<PointAndAskOptions>(new PointAndAskOptions { Enabled = false }),
            new Monitor<RuntimeSettings>(new RuntimeSettings { Mode = mode }),
            new Host(environment));

        Assert.That((gate.IsAllowed, gate.IsLiveSite), Is.EqualTo((false, expected)));
    }

    [Test]
    public void It_is_on_unless_it_is_switched_off() => Assert.That(new PointAndAskOptions().Enabled, Is.True);

    private sealed class Monitor<T>(T value) : Microsoft.Extensions.Options.IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class Host(string environment) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environment;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = "/";

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

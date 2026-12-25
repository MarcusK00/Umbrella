using NUnit.Framework;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Umbraco.Mcp.UsageSignal;

namespace Umbraco.Mcp.Tests;

public class UsageSignalGateTests
{
    private const string Address = "https://signal.example.com";

    private static UsageSignalGate Gate(
        bool? answer, string? address = Address, bool enabled = true, TelemetryLevel? level = TelemetryLevel.Basic)
    {
        var store = new KeyValueUsageSignalStore(new FakeKeyValueService());
        if (answer is { } share)
        {
            store.SaveAnswer(new UsageAnswer(share, DateTimeOffset.UnixEpoch, Guid.NewGuid()));
        }

        // Without an answer the stub throws.
        var consent = Stub.Create<IMetricsConsentService>(
            level is null ? new() : new() { [nameof(IMetricsConsentService.GetConsentLevel)] = level });
        return new UsageSignalGate(
            store, consent, new FixedOptions<UsageSignalOptions>(new UsageSignalOptions { Enabled = enabled, Address = address }));
    }

    [Test]
    public void Off_until_somebody_says_yes()
    {
        UsageSignalGate gate = Gate(null);

        Assert.That(gate.BlockedBy, Is.Null);
        Assert.That(gate.IsOn, Is.False);
    }

    [Test]
    public void On_after_a_yes() => Assert.That(Gate(true).IsOn, Is.True);

    [Test]
    public void Off_after_a_no() => Assert.That(Gate(false).IsOn, Is.False);

    [Test]
    public void The_setting_beats_a_yes() => AssertBlocked(Gate(true, enabled: false), UsageBlock.Setting);

    [Test]
    public void Minimal_beats_a_yes() =>
        AssertBlocked(Gate(true, level: TelemetryLevel.Minimal), UsageBlock.UmbracoTelemetry);

    [Test]
    public void A_consent_level_that_cannot_be_read_blocks() =>
        AssertBlocked(Gate(true, level: null), UsageBlock.UmbracoTelemetry);

    // Fails once Released has a value: then the address can't be missing any more, and this test can go.
    [Test]
    public void Without_an_address_nothing_happens() => AssertBlocked(Gate(true, address: null), UsageBlock.NoAddress);

    [Test]
    public void An_answer_that_cannot_be_read_is_a_no()
    {
        var gate = new UsageSignalGate(
            new BrokenStore(),
            Stub.Create<IMetricsConsentService>(new() { [nameof(IMetricsConsentService.GetConsentLevel)] = TelemetryLevel.Basic }),
            new FixedOptions<UsageSignalOptions>(new UsageSignalOptions { Address = Address }));

        Assert.That(gate.IsOn, Is.False);
    }

    [Test]
    public void The_released_address_is_https()
    {
        Assert.That(UsageSignalAddress.Released is null || UsageSignalAddress.Released.StartsWith("https://", StringComparison.Ordinal));
    }

    [TestCase("https://signal.example.com", true)]
    [TestCase("http://127.0.0.1:5005", true)]
    [TestCase("http://localhost:5005", true)]
    [TestCase("http://example.com", false)]
    [TestCase("ftp://127.0.0.1", false)]
    [TestCase("nonsense", false)]
    public void Only_https_or_this_computer_is_an_address(string address, bool taken) =>
        Assert.That(UsageSignalAddress.Of(new UsageSignalOptions { Address = address }), taken ? Is.Not.Null : Is.Null);

    private static void AssertBlocked(UsageSignalGate gate, string by)
    {
        Assert.That(gate.BlockedBy, Is.EqualTo(by));
        Assert.That(gate.IsOn, Is.False);
    }
}

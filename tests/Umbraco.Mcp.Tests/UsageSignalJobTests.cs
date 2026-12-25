using NUnit.Framework;
using Umbraco.Mcp.UsageSignal;

namespace Umbraco.Mcp.Tests;

[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class UsageSignalJobTests
{
    private sealed class FakeSender : IUsageSignalSender
    {
        public List<WeeklySignal> Sent { get; } = [];

        public bool Answer { get; set; } = true;

        public Exception? Throws { get; set; }

        public Task<bool> SendAsync(WeeklySignal signal)
        {
            Sent.Add(signal);
            return Throws is null ? Task.FromResult(Answer) : throw Throws;
        }
    }

    // Wednesday 23-12-2026, so last week is 14-12 to 20-12.
    private readonly FakeClock _clock = new();
    private readonly KeyValueUsageSignalStore _store = new(new FakeKeyValueService());
    private readonly FakeUsageGate _gate = new();
    private readonly FakeSender _sender = new();
    private readonly CapturingLogger<UsageSignalJob> _log = new();

    private Task Run(IUsageSignalStore? store = null) =>
        new UsageSignalJob(_gate, store ?? _store, _sender, _clock, _log).ExecuteAsync();

    private void Used(params int[] december)
    {
        foreach (int day in december)
        {
            _store.AddDay(new DateOnly(2026, 12, day));
        }
    }

    [Test]
    public async Task Sends_last_week_once()
    {
        Used(14, 16, 20);

        await Run();
        await Run();

        Assert.That(_sender.Sent, Is.EqualTo(new[] { new WeeklySignal(WeeklySignal.Major, "2-4") }));
        Assert.That(_store.GetWeekSent(), Is.EqualTo(new DateOnly(2026, 12, 14)));
    }

    [Test]
    public async Task Only_last_weeks_days_count()
    {
        Used(13, 20, 21, 22);

        await Run();

        Assert.That(_sender.Sent.Single().Days, Is.EqualTo("1"));
    }

    [Test]
    public async Task The_next_week_is_sent_too()
    {
        Used(14, 21);
        await Run();

        // Monday, a minute past midnight.
        _clock.Now = new(2026, 12, 28, 0, 1, 0, TimeSpan.Zero);
        await Run();

        Assert.That(_sender.Sent, Has.Count.EqualTo(2));
        Assert.That(_store.GetWeekSent(), Is.EqualTo(new DateOnly(2026, 12, 21)));
    }

    [Test]
    public async Task This_week_waits()
    {
        Used(21, 22);

        await Run();

        Assert.That(_sender.Sent, Is.Empty);
    }

    [Test]
    public async Task A_week_without_use_sends_nothing()
    {
        Used(13);

        await Run();

        Assert.That(_sender.Sent, Is.Empty);
        Assert.That(_store.GetWeekSent(), Is.Null);
    }

    [Test]
    public async Task Tries_again_after_a_failure()
    {
        Used(14);
        _sender.Answer = false;
        await Run();
        Assert.That(_store.GetWeekSent(), Is.Null);

        _sender.Answer = true;
        await Run();

        Assert.That(_sender.Sent, Has.Count.EqualTo(2));
        Assert.That(_store.GetWeekSent(), Is.EqualTo(new DateOnly(2026, 12, 14)));
    }

    [Test]
    public async Task Sends_nothing_while_it_is_off()
    {
        Used(14);
        _gate.IsOn = false;

        await Run();

        Assert.That(_sender.Sent, Is.Empty);
    }

    [Test]
    public async Task Never_throws_when_sending_fails()
    {
        Used(14);
        _sender.Throws = new HttpRequestException("no route to signal.example.com");

        await Run();

        Assert.That(_store.GetWeekSent(), Is.Null);
        Assert.That(_log.All, Does.Contain(nameof(HttpRequestException)).And.Not.Contain("example.com"));
    }

    [Test]
    public async Task Never_throws_when_the_store_fails()
    {
        await Run(new BrokenStore());

        Assert.That(_sender.Sent, Is.Empty);
        Assert.That(_log.All, Does.Not.Contain(BrokenStore.Message));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Days_older_than_two_weeks_go_also_while_it_is_off(bool isOn)
    {
        Used(8, 9);
        _gate.IsOn = isOn;

        await Run();

        Assert.That(_store.GetDays(), Is.EqualTo(new[] { new DateOnly(2026, 12, 9) }));
    }
}

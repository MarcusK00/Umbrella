using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using NUnit.Framework;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Mcp.UsageSignal;

namespace Umbraco.Mcp.Tests;

[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class UsageFilterTests
{
    private static readonly DateOnly Today = new(2026, 12, 23);

    private readonly KeyValueUsageSignalStore _store = new(new FakeKeyValueService());
    private readonly FakeUsageGate _gate = new();
    private readonly FakeClock _clock = new();
    private readonly CapturingLogger<UsageNotes> _log = new();
    private UsageNotes _notes;

    public UsageFilterTests() => _notes = new UsageNotes(_gate, _store, _clock, _log);

    private async Task<bool> Call(
        UserKind? kind = UserKind.Api, string? session = "0d9f7d1c-52a5-4f0e-9d51-6a3f2b7c8e10", string? client = "claude-code")
    {
        var http = new DefaultHttpContext();
        if (session is not null)
        {
            http.Request.Headers["X-Umbrella-Session"] = session;
        }

        if (client is not null)
        {
            http.Request.Headers["X-Umbrella-Client"] = client;
        }

        var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
        // Without a kind the stub throws when it is read.
        var user = Stub.Create<IUser>(kind is null ? new() : new() { [nameof(IUser.Kind)] = kind });
        var called = false;
        await new UsageFilter(new FakeBackOfficeSecurityAccessor(user), _notes).OnActionExecutionAsync(
            new ActionExecutingContext(action, [], new Dictionary<string, object?>(), new object()),
            () =>
            {
                called = true;
                return Task.FromResult(new ActionExecutedContext(action, [], new object()));
            });
        return called;
    }

    [Test]
    public async Task A_request_from_a_connected_AI_tool_notes_today()
    {
        Assert.That(await Call(), Is.True);
        Assert.That(_store.GetDays(), Is.EqualTo(new[] { Today }));
    }

    // The server sends the AI tool's name only once one has connected; its own startup requests don't have it.
    [TestCase(null)]
    [TestCase("")]
    [TestCase(" ")]
    public async Task Starting_the_server_is_not_use(string? client)
    {
        Assert.That(await Call(client: client), Is.True);
        Assert.That(_store.GetDays(), Is.Empty);
    }

    [TestCase(null)]
    [TestCase("not-a-guid")]
    public async Task A_request_without_a_session_is_not_use(string? session)
    {
        await Call(session: session);

        Assert.That(_store.GetDays(), Is.Empty);
    }

    [Test]
    public async Task A_person_is_not_noted_even_with_the_headers()
    {
        await Call(UserKind.Default);

        Assert.That(_store.GetDays(), Is.Empty);
    }

    [Test]
    public async Task Nothing_is_noted_while_it_is_off()
    {
        _gate.IsOn = false;

        await Call();

        Assert.That(_store.GetDays(), Is.Empty);
    }

    [Test]
    public async Task It_looks_once_in_ten_minutes()
    {
        _gate.IsOn = false;
        for (var i = 0; i < 50; i++)
        {
            await Call();
        }

        Assert.That(_gate.Looks, Is.EqualTo(1));

        // Somebody said yes in the meantime.
        _gate.IsOn = true;
        _clock.Now += TimeSpan.FromMinutes(10);
        await Call();

        Assert.That(_store.GetDays(), Is.EqualTo(new[] { Today }));
    }

    [Test]
    public async Task A_new_day_is_noted_at_once()
    {
        _clock.Now = new(2026, 12, 23, 23, 59, 0, TimeSpan.Zero);
        await Call();
        _clock.Now += TimeSpan.FromMinutes(2);
        await Call();

        Assert.That(_store.GetDays(), Is.EqualTo(new[] { Today, Today.AddDays(1) }));
    }

    [Test]
    public async Task A_failing_store_does_not_fail_the_request()
    {
        _notes = new UsageNotes(_gate, new BrokenStore(), _clock, _log);

        Assert.That(await Call(), Is.True);
        Assert.That(_log.All, Does.Contain(nameof(InvalidOperationException)).And.Not.Contain(BrokenStore.Message));
    }

    [Test]
    public async Task A_user_that_cannot_be_read_does_not_fail_the_request()
    {
        Assert.That(await Call(kind: null), Is.True);
        Assert.That(_store.GetDays(), Is.Empty);
    }

    [Test]
    public async Task A_no_while_a_day_is_being_written_leaves_no_days()
    {
        _store.AddDay(Today.AddDays(-1));
        _notes = new UsageNotes(_gate, new SaysNoMeanwhile(_store, _gate), _clock, _log);

        await Call();

        Assert.That(_store.GetDays(), Is.Empty);
    }

    /// <summary>Somebody turns it off after the filter has read the days, so it writes them all back.</summary>
    private sealed class SaysNoMeanwhile(IUsageSignalStore store, FakeUsageGate gate) : IUsageSignalStore
    {
        public void AddDay(DateOnly day)
        {
            DateOnly[] read = [.. store.GetDays(), day];
            gate.IsOn = false;
            store.SaveAnswer(new UsageAnswer(false, DateTimeOffset.UnixEpoch, Guid.Empty));
            Array.ForEach(read, store.AddDay);
        }

        public UsageAnswer? GetAnswer() => store.GetAnswer();

        public void SaveAnswer(UsageAnswer answer) => store.SaveAnswer(answer);

        public IReadOnlyCollection<DateOnly> GetDays() => store.GetDays();

        public void ForgetDaysBefore(DateOnly day) => store.ForgetDaysBefore(day);

        public void ForgetDays() => store.ForgetDays();

        public DateOnly? GetWeekSent() => store.GetWeekSent();

        public void SaveWeekSent(DateOnly monday) => store.SaveWeekSent(monday);
    }
}

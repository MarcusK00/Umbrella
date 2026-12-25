using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using NUnit.Framework;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.Api;
using Umbraco.Mcp.UsageSignal;

namespace Umbraco.Mcp.Tests;

[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class McpUsageSignalControllerTests
{
    private static readonly Guid Anna = Guid.Parse("6f1c3b0e-8a2d-4e57-9b14-2c7d5a9e0f31");

    private readonly KeyValueUsageSignalStore _store = new(new FakeKeyValueService());
    private readonly FakeUsageGate _gate = new();
    private readonly FakeConnectionStore _connections = new();
    private readonly FakeClock _clock = new();

    public McpUsageSignalControllerTests() => _connections.Record(Guid.NewGuid(), DateTimeOffset.UnixEpoch);

    private McpUsageSignalController Controller(UserKind kind = UserKind.Default) =>
        new(
            _store,
            _gate,
            _connections,
            new FakeBackOfficeSecurityAccessor(
                Stub.Create<IUser>(new() { [nameof(IUser.Kind)] = kind, [nameof(IUser.Key)] = Anna })),
            _clock);

    private McpUsageSignal Get() => (McpUsageSignal)((OkObjectResult)Controller().GetUsageSignal()).Value!;

    private int? Put(bool? share, UserKind kind = UserKind.Default) =>
        ((IStatusCodeActionResult)Controller(kind).SaveUsageSignal(new McpUsageSignalRequest(share))).StatusCode;

    [Test]
    public void Needs_the_Settings_section() =>
        Assert.That(
            typeof(McpUsageSignalController).GetCustomAttribute<AuthorizeAttribute>(inherit: false)!.Policy,
            Is.EqualTo(AuthorizationPolicies.SectionAccessSettings));

    [Test]
    public void An_API_user_gets_403()
    {
        Assert.That(((IStatusCodeActionResult)Controller(UserKind.Api).GetUsageSignal()).StatusCode, Is.EqualTo(403));
        Assert.That(Put(true, UserKind.Api), Is.EqualTo(403));
        Assert.That(Put(false, UserKind.Api), Is.EqualTo(403));
        Assert.That(_store.GetAnswer(), Is.Null);
    }

    [Test]
    public void Asks_after_the_first_connection()
    {
        Assert.That(Get().CanAsk, Is.True);

        _connections.Recorded.Clear();

        Assert.That(Get().CanAsk, Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Does_not_ask_twice(bool share)
    {
        Assert.That(Put(share), Is.EqualTo(204));

        Assert.That((Get().CanAsk, Get().Share), Is.EqualTo((false, (bool?)share)));
    }

    [Test]
    public void Does_not_ask_while_blocked()
    {
        _gate.BlockedBy = UsageBlock.UmbracoTelemetry;

        Assert.That((Get().CanAsk, Get().BlockedBy), Is.EqualTo((false, "umbracoTelemetry")));
    }

    [Test]
    public void Saves_the_answer_with_time_and_person()
    {
        Put(true);

        Assert.That(_store.GetAnswer(), Is.EqualTo(new UsageAnswer(true, _clock.Now, Anna)));
    }

    [Test]
    public void A_no_works_while_blocked()
    {
        Put(true);
        _gate.BlockedBy = UsageBlock.UmbracoTelemetry;

        Assert.That(Put(false), Is.EqualTo(204));
        Assert.That(_store.GetAnswer()!.Share, Is.False);
    }

    [Test]
    public void A_yes_while_blocked_is_409()
    {
        _gate.BlockedBy = UsageBlock.NoAddress;

        Assert.That(Put(true), Is.EqualTo(409));
        Assert.That(_store.GetAnswer(), Is.Null);
    }

    [Test]
    public void An_answer_without_share_is_400()
    {
        Assert.That(Put(null), Is.EqualTo(400));
        Assert.That(_store.GetAnswer(), Is.Null);
    }

    [Test]
    public void The_example_is_a_real_signal() =>
        Assert.That(Get().Example, Is.EqualTo(new WeeklySignal(WeeklySignal.Major, "2-4")));
}

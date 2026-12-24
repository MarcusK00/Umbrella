using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.Api;
using Umbraco.Mcp.Marking;

namespace Umbraco.Mcp.Tests;

[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class MarkConnectControllerTests
{
    private static readonly Guid Anna = Guid.Parse("6f1c3b0e-8a2d-4e57-9b14-2c7d5a9e0f31");
    private static readonly Guid Bo = Guid.Parse("a3e9d1f7-0b64-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid Mcp = Guid.Parse("11111111-aaaa-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid BosMcp = Guid.Parse("22222222-aaaa-4c28-8e5a-71f2c6b4d093");

    private readonly IUser[] _users =
    [
        MarkingUsers.Person(Anna, "Anna"),
        MarkingUsers.Person(Bo, "Bo"),
        MarkingUsers.Api(Mcp, "Anna's MCP", sections: ["content", "settings"]),
        MarkingUsers.Api(BosMcp, "Bo's MCP"),
    ];

    private readonly FakeMarkingGate _gate = new();
    private readonly KeyValueMarkingPeopleStore _links = new(new FakeKeyValueService());
    private readonly MarkQueue _queue = new(TimeProvider.System);
    private readonly MarkingCodes _codes = new(TimeProvider.System);
    private readonly MarkingPeople _people;

    public MarkConnectControllerTests() => _people = new MarkingPeople(_links, FakeUsers.Of(_users), _gate);

    [Test]
    public void Backoffice_access_is_enough() => Assert.That(
        typeof(McpMarkConnectController).GetCustomAttribute<AuthorizeAttribute>(inherit: false)?.Policy,
        Is.EqualTo(AuthorizationPolicies.BackOfficeAccess));

    [Test]
    public async Task A_code_says_how_long_it_works() =>
        Assert.That(Value<MarkCodeResponse>(await As(Anna).GetCode()).ValidSeconds, Is.InRange(595, 600));

    [Test]
    public async Task Without_confirm_it_says_who_and_links_nobody()
    {
        string code = await Code(Anna);

        MarkConnectResponse answer = Value<MarkConnectResponse>(await As(Mcp).Connect(new MarkConnectRequest(code)));

        Assert.That((answer.Connected, answer.Person), Is.EqualTo((false, new MarkingUserName(Anna, "Anna"))));
        Assert.That(answer.ExtraRights, Is.EqualTo(new[] { "Settings section" }));
        Assert.That(_links.GetAll(), Is.Empty);
        Assert.That(await Connect(Mcp, code), Is.EqualTo(200));
    }

    [Test]
    public async Task With_confirm_it_links_and_uses_the_code_up()
    {
        string code = await Code(Anna);

        MarkConnectResponse answer = Value<MarkConnectResponse>(await As(Mcp).Connect(new MarkConnectRequest(code, true)));

        Assert.That((answer.Connected, answer.Person.Name), Is.EqualTo((true, "Anna")));
        Assert.That(await _people.StateOfAsync(_users[0]), Is.EqualTo(MarkerState.Ready));
        Assert.That((await _people.MarkerForApiUserAsync(Mcp))?.Key, Is.EqualTo(Anna));
        Assert.That(await Connect(Mcp, code), Is.EqualTo(404));
    }

    [Test]
    public async Task Two_ai_tools_with_one_code_make_one_link()
    {
        string code = await Code(Anna);

        int?[] results = await Task.WhenAll(new[] { Mcp, BosMcp }.Select(api => Task.Run(() => Connect(api, code))));

        Assert.That(results, Is.EquivalentTo(new int?[] { 200, 404 }));
        Assert.That(_links.GetAll(), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Only_a_person_gets_a_code_and_only_an_api_user_connects()
    {
        Assert.That(Status(await As(Mcp).GetCode()), Is.EqualTo(403));
        Assert.That(await Connect(Bo, await Code(Anna)), Is.EqualTo(403));
        Assert.That(_links.GetAll(), Is.Empty);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Somebody_linked_or_switched_off_gets_no_code(bool enabled)
    {
        _links.Save(new MarkingPerson(Anna, Mcp, enabled));

        Assert.That(Status(await As(Anna).GetCode()), Is.EqualTo(403));
    }

    [Test]
    public async Task Switched_off_after_getting_the_code_does_not_connect()
    {
        string code = await Code(Anna);
        var off = new MarkingPerson(Anna, Guid.NewGuid(), false);
        _links.Save(off);

        Assert.That(await Connect(Mcp, code), Is.EqualTo(404));
        Assert.That(_links.Get(Anna), Is.EqualTo(off));
    }

    [Test]
    public async Task An_api_user_somebody_else_uses_is_refused_and_the_code_is_kept()
    {
        _links.Save(new MarkingPerson(Bo, BosMcp, true));
        string code = await Code(Anna);

        Assert.That(Status(await As(BosMcp).Connect(new MarkConnectRequest(code))), Is.EqualTo(409));
        Assert.That(await Connect(BosMcp, code), Is.EqualTo(409));
        Assert.That(await Connect(Mcp, code), Is.EqualTo(200));
        Assert.That(_links.Get(Bo)?.ApiUserKey, Is.EqualTo(BosMcp));
    }

    [Test]
    public async Task Too_many_wrong_codes_give_429()
    {
        string code = await Code(Anna);
        for (var i = 0; i < 5; i++)
        {
            Assert.That(await Connect(Mcp, "nope"), Is.EqualTo(404));
        }

        Assert.That(await Connect(Mcp, code), Is.EqualTo(429));
    }

    [Test]
    public async Task Disconnecting_removes_only_your_own_link_and_marks()
    {
        _links.Save(new MarkingPerson(Anna, Mcp, true));
        _links.Save(new MarkingPerson(Bo, BosMcp, true));
        _queue.Add(Anna, [], "Anna's wish", [], null);
        _queue.Add(Bo, [], "Bo's wish", [], null);

        Assert.That(Status(await As(Anna).Disconnect()), Is.EqualTo(204));

        Assert.That(await _people.StateOfAsync(_users[0]), Is.EqualTo(MarkerState.NotLinked));
        Assert.That(_queue.GetAll(Anna), Is.Empty);
        Assert.That(await _people.StateOfAsync(_users[1]), Is.EqualTo(MarkerState.Ready));
        Assert.That(_queue.GetAll(Bo), Has.Count.EqualTo(1));
        Assert.That(Status(await As(Anna).Disconnect()), Is.EqualTo(403));
    }

    [Test]
    public async Task Disconnecting_does_not_undo_being_switched_off()
    {
        _links.Save(new MarkingPerson(Anna, Mcp, false));

        Assert.That(Status(await As(Anna).Disconnect()), Is.EqualTo(403));
        Assert.That(_links.Get(Anna)?.Enabled, Is.False);
    }

    [Test]
    public async Task Nothing_works_on_a_live_site()
    {
        string code = await Code(Anna);
        _links.Save(new MarkingPerson(Bo, BosMcp, true));
        _gate.IsAllowed = false;

        Assert.That(Status(await As(Anna).GetCode()), Is.EqualTo(403));
        Assert.That(await Connect(Mcp, code), Is.EqualTo(404));
        Assert.That(Status(await As(Bo).Disconnect()), Is.EqualTo(403));
        Assert.That(_links.GetAll(), Has.Count.EqualTo(1));
    }

    private async Task<string> Code(Guid person) => Value<MarkCodeResponse>(await As(person).GetCode()).Code;

    private async Task<int?> Connect(Guid caller, string code) =>
        Status(await As(caller).Connect(new MarkConnectRequest(code, true)));

    private McpMarkConnectController As(Guid caller) => new(
        _people, _links, _codes, _queue, new FakeBackOfficeSecurityAccessor(_users.Single(u => u.Key == caller)), TimeProvider.System,
        NullLogger<McpMarkConnectController>.Instance);

    private static T Value<T>(IActionResult result) => (T)((ObjectResult)result).Value!;

    private static int? Status(IActionResult result) => result switch
    {
        ObjectResult o => o.StatusCode,
        StatusCodeResult s => s.StatusCode,
        _ => null,
    };
}

using NUnit.Framework;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Mcp.PointAndAsk;

namespace Umbraco.Mcp.Tests;

[TestFixture]
public class PointAndAskPeopleTests
{
    private static readonly Guid Anna = Guid.Parse("6f1c3b0e-8a2d-4e57-9b14-2c7d5a9e0f31");
    private static readonly Guid Bo = Guid.Parse("a3e9d1f7-0b64-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid AnnasMcp = Guid.Parse("11111111-aaaa-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid BosMcp = Guid.Parse("22222222-aaaa-4c28-8e5a-71f2c6b4d093");

    private readonly IUser _anna = PointAndAskUsers.Person(Anna, "Anna");
    private readonly IUser _bo = PointAndAskUsers.Person(Bo, "Bo");
    private FakeKeyValueService _values = null!;
    private FakePointAndAskGate _gate = null!;
    private IUserService _users = null!;
    private PointAndAskPeople _people = null!;

    [SetUp]
    public void SetUp() =>
        Use(_anna, _bo, PointAndAskUsers.Api(AnnasMcp, "Anna's MCP"), PointAndAskUsers.Api(BosMcp, "Bo's MCP"));

    [Test]
    public async Task An_unlinked_person_is_not_linked() =>
        Assert.That(await _people.StateOfAsync(_anna), Is.EqualTo(AskerState.NotLinked));

    [Test]
    public async Task An_editor_without_settings_can_be_linked_and_is_ready()
    {
        Assert.That(await _people.SaveAsync(Anna, AnnasMcp, true), Is.EqualTo(PointAndAskSaveResult.Saved));

        Assert.That(await _people.StateOfAsync(_anna), Is.EqualTo(AskerState.Ready));
        Assert.That((await _people.AskerForApiUserAsync(AnnasMcp))?.Key, Is.EqualTo(Anna));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task An_api_user_belongs_to_one_person(bool annaIsOn)
    {
        await _people.SaveAsync(Anna, AnnasMcp, annaIsOn);

        Assert.That(await _people.SaveAsync(Bo, AnnasMcp, true), Is.EqualTo(PointAndAskSaveResult.ApiUserTaken));
        Assert.That(await _people.StateOfAsync(_bo), Is.EqualTo(AskerState.NotLinked));
    }

    [Test]
    public async Task Two_people_linked_to_one_api_user_at_the_same_time_leave_one_link()
    {
        PointAndAskSaveResult[] results = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(i => Task.Run(() => _people.SaveAsync(i % 2 == 0 ? Anna : Bo, AnnasMcp, true))));

        Assert.That(results, Does.Contain(PointAndAskSaveResult.ApiUserTaken));
        Assert.That(await _people.GetAllAsync(), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task An_api_user_that_two_rows_claim_gets_nobodys_requests()
    {
        // Two servers with the same database can save at the same moment.
        var store = new KeyValuePointAndAskPeopleStore(_values);
        store.Save(new PointAndAskPerson(Anna, AnnasMcp, true));
        store.Save(new PointAndAskPerson(Bo, AnnasMcp, true));

        Assert.That(await _people.AskerForApiUserAsync(AnnasMcp), Is.Null);
    }

    [Test]
    public async Task Switching_off_keeps_the_link()
    {
        await _people.SaveAsync(Anna, AnnasMcp, false);

        Assert.That(await _people.StateOfAsync(_anna), Is.EqualTo(AskerState.SwitchedOff));
        Assert.That((await _people.GetAllAsync()).Single().ApiUserKey, Is.EqualTo(AnnasMcp));
        Assert.That(await _people.AskerForApiUserAsync(AnnasMcp), Is.Null);
    }

    [Test]
    public async Task An_api_user_never_asks()
    {
        Assert.That(await _people.SaveAsync(BosMcp, AnnasMcp, true), Is.EqualTo(PointAndAskSaveResult.PersonNotFound));
        Assert.That(
            await _people.StateOfAsync(PointAndAskUsers.Api(BosMcp, "Bo's MCP")), Is.EqualTo(AskerState.NotAllowedHere));
    }

    [Test]
    public async Task A_person_is_not_an_api_user() =>
        Assert.That(await _people.SaveAsync(Anna, Bo, true), Is.EqualTo(PointAndAskSaveResult.ApiUserNotFound));

    [TestCase(UserState.Disabled)]
    [TestCase(UserState.LockedOut)]
    public async Task A_disabled_backoffice_user_is_not_ready(UserState state)
    {
        IUser anna = PointAndAskUsers.Person(Anna, "Anna", state);
        Use(anna, PointAndAskUsers.Api(AnnasMcp, "Anna's MCP"));
        await _people.SaveAsync(Anna, AnnasMcp, true);

        Assert.That(await _people.StateOfAsync(anna), Is.EqualTo(AskerState.SwitchedOff));
        Assert.That(await _people.AskerForApiUserAsync(AnnasMcp), Is.Null);
    }

    [Test]
    public async Task A_deleted_persons_api_user_can_be_chosen_again()
    {
        await _people.SaveAsync(Anna, AnnasMcp, true);
        FakeUsers.Delete(_users, Anna);

        Assert.That(await _people.SaveAsync(Bo, AnnasMcp, true), Is.EqualTo(PointAndAskSaveResult.Saved));
        Assert.That((await _people.GetAllAsync()).Select(p => p.Name), Is.EqualTo(new[] { "Bo" }));
        Assert.That((await _people.AskerForApiUserAsync(AnnasMcp))?.Key, Is.EqualTo(Bo));
    }

    [Test]
    public async Task A_person_whose_api_user_is_deleted_is_not_linked()
    {
        await _people.SaveAsync(Anna, AnnasMcp, true);
        FakeUsers.Delete(_users, AnnasMcp);

        Assert.That(await _people.StateOfAsync(_anna), Is.EqualTo(AskerState.NotLinked));
        Assert.That(await _people.GetAllAsync(), Is.Empty);
    }

    [Test]
    public async Task Switched_off_stays_off_when_the_api_user_is_deleted()
    {
        await _people.SaveAsync(Anna, AnnasMcp, false);
        FakeUsers.Delete(_users, AnnasMcp);

        Assert.That(await _people.StateOfAsync(_anna), Is.EqualTo(AskerState.SwitchedOff));
    }

    [Test]
    public async Task A_preview_names_the_person_and_the_extra_rights_and_stores_nothing()
    {
        Use(_anna, PointAndAskUsers.Api(AnnasMcp, "Anna's MCP", sections: ["content", "settings"]));

        PointAndAskPersonInfo? preview = await _people.PreviewAsync(Anna, AnnasMcp);

        Assert.That((preview?.Name, preview?.ApiUserName), Is.EqualTo(("Anna", "Anna's MCP")));
        Assert.That(preview!.ExtraRights, Is.EqualTo(new[] { "Settings section" }));
        Assert.That(await _people.GetAsync(Anna), Is.Null);
    }

    [Test]
    public async Task There_is_no_preview_for_somebody_linked_or_switched_off_or_without_an_api_user()
    {
        Assert.That(await _people.PreviewAsync(Anna, Bo), Is.Null);
        await _people.SaveAsync(Anna, AnnasMcp, true);
        await _people.SaveAsync(Bo, BosMcp, false);

        Assert.That(await _people.PreviewAsync(Anna, AnnasMcp), Is.Null);
        Assert.That(await _people.PreviewAsync(Bo, BosMcp), Is.Null);
        Assert.That((await _people.GetAsync(Anna))?.ApiUserName, Is.EqualTo("Anna's MCP"));
    }

    [TestCase("")]
    [TestCase("not json")]
    [TestCase("null")]
    [TestCase("{}")]
    [TestCase("""{"apiUserKey":"nonsense","enabled":true}""")]
    public async Task A_broken_row_counts_as_not_linked(string row)
    {
        _values.Values[KeyValuePointAndAskPeopleStore.KeyPrefix + Anna.ToString("D")] = row;

        Assert.That(await _people.StateOfAsync(_anna), Is.EqualTo(AskerState.NotLinked));
        Assert.That(await _people.GetAllAsync(), Is.Empty);
    }

    [Test]
    public async Task Removing_a_link_leaves_the_person_not_linked()
    {
        await _people.SaveAsync(Anna, AnnasMcp, true);

        new KeyValuePointAndAskPeopleStore(_values).Remove(Anna);

        Assert.That(await _people.StateOfAsync(_anna), Is.EqualTo(AskerState.NotLinked));
    }

    [Test]
    public async Task Nobody_may_use_it_when_the_site_does_not_allow_it()
    {
        await _people.SaveAsync(Anna, AnnasMcp, true);
        _gate.IsAllowed = false;

        Assert.That(await _people.StateOfAsync(_anna), Is.EqualTo(AskerState.NotAllowedHere));
        Assert.That(await _people.AskerForApiUserAsync(AnnasMcp), Is.Null);
    }

    [Test]
    public async Task Extra_rights_name_what_the_person_lacks()
    {
        IUser api = PointAndAskUsers.Api(
            AnnasMcp, "Anna's MCP", sections: ["content", "settings"],
            permissions: ["Umb.Document.Read", "Umb.Document.Publish", "Umb.Document.PublicAccess"]);
        Use(_anna, api);
        await _people.SaveAsync(Anna, AnnasMcp, true);

        Assert.That(
            (await _people.GetAllAsync()).Single().ExtraRights,
            Is.EqualTo(new[] { "Settings section", "Public access", "Publish" }));
    }

    [Test]
    public async Task The_same_rights_give_no_extra_rights()
    {
        await _people.SaveAsync(Anna, AnnasMcp, true);

        Assert.That((await _people.GetAllAsync()).Single().ExtraRights, Is.Empty);
    }

    [Test]
    public async Task An_administrator_gets_no_warning()
    {
        Use(PointAndAskUsers.Person(Anna, "Anna", group: "admin"), PointAndAskUsers.Api(AnnasMcp, "Anna's MCP", sections: ["settings"]));
        await _people.SaveAsync(Anna, AnnasMcp, true);

        Assert.That((await _people.GetAllAsync()).Single().ExtraRights, Is.Empty);
    }

    private void Use(params IUser[] users)
    {
        _values = new FakeKeyValueService();
        _gate = new FakePointAndAskGate();
        _users = FakeUsers.Of(users);
        _people = new PointAndAskPeople(new KeyValuePointAndAskPeopleStore(_values), _users, _gate);
    }
}

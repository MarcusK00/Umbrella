using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.Api;
using Umbraco.Mcp.ApiUser;
using Umbraco.Mcp.PointAndAsk;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class PointAndAskControllerTests
{
    private static readonly Guid Anna = Guid.Parse("6f1c3b0e-8a2d-4e57-9b14-2c7d5a9e0f31");
    private static readonly Guid Bo = Guid.Parse("a3e9d1f7-0b64-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid AnnasMcp = Guid.Parse("11111111-aaaa-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid BosMcp = Guid.Parse("22222222-aaaa-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid FreeMcp = Guid.Parse("33333333-aaaa-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid Page = Guid.Parse("44444444-aaaa-4c28-8e5a-71f2c6b4d093");
    private static readonly Guid Hero = Guid.Parse("55555555-aaaa-4c28-8e5a-71f2c6b4d093");
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private readonly IUser[] _users =
    [
        PointAndAskUsers.Person(Anna, "Anna"),
        PointAndAskUsers.Person(Bo, "Bo"),
        PointAndAskUsers.Api(AnnasMcp, "Anna's MCP"),
        PointAndAskUsers.Api(BosMcp, "Bo's MCP"),
        PointAndAskUsers.Api(FreeMcp, "Free MCP"),
    ];

    private readonly FakePointAndAskGate _gate = new();
    private readonly FakeAccess _access = new();
    private readonly KeyValuePointAndAskPeopleStore _links = new(new FakeKeyValueService());
    private readonly KeyValuePointAndAskRulesStore _rules = new(new FakeKeyValueService());
    private readonly AskQueue _queue = new(TimeProvider.System);
    private readonly PointAndAskCodes _codes = new(TimeProvider.System);
    private readonly PointAndAskPeople _people;

    public PointAndAskControllerTests()
    {
        _people = new PointAndAskPeople(_links, FakeUsers.Of(_users), _gate);
        _links.Save(new PointAndAskPerson(Anna, AnnasMcp, true));
        _links.Save(new PointAndAskPerson(Bo, BosMcp, true));
    }

    // Who may call what.

    [Test]
    public void An_editor_without_settings_can_ask_but_not_set_up()
    {
        Assert.That(Policy(typeof(McpAsksController)), Is.EqualTo(AuthorizationPolicies.BackOfficeAccess));
        Assert.That(Policy(typeof(McpPointAndAskController)), Is.EqualTo(AuthorizationPolicies.SectionAccessSettings));
    }

    [Test]
    public async Task Every_endpoint_refuses_on_a_live_site()
    {
        Guid id = await Add(Anna);
        _gate.IsAllowed = false;
        McpAsksController person = Requests(Anna);
        McpAsksController api = Requests(AnnasMcp);

        Assert.That(Value<AsksResponse>(await person.GetAsks()).State, Is.EqualTo(AskerState.NotAllowedHere));
        Assert.That(Value<AsksResponse>(await person.GetAsks()).Asks, Is.Empty);
        Assert.That(Status(await person.AddAsk(NewAsk())), Is.EqualTo(403));
        Assert.That(Status(await person.Keep(id, new AskKeepRequest("Bold"))), Is.EqualTo(403));
        Assert.That(Status(await person.NoneOfThese(id, new AskCommentRequest())), Is.EqualTo(403));
        Assert.That(Status(await person.SendAgain(id)), Is.EqualTo(403));
        Assert.That(Status(await person.RemoveAsk(id)), Is.EqualTo(403));
        Assert.That(Status(await person.SaveShortcuts(new AskShortcutsRequest([]))), Is.EqualTo(403));
        Assert.That(Status(await api.TakeNext()), Is.EqualTo(409));
        Assert.That(Status(await api.GetPicture(id, Guid.NewGuid())), Is.EqualTo(409));
        Assert.That(Status(await api.Answer(id, new AskAnswerRequest("done", "Done"))), Is.EqualTo(409));
        Assert.That(Status(await api.ShowOptions(id, Options("Bold"))), Is.EqualTo(409));

        McpPointAndAskResponse setup = Value<McpPointAndAskResponse>(await Setup().GetPointAndAsk());
        Assert.That((setup.Allowed, setup.People.Count, setup.Rules), Is.EqualTo((false, 0, (PointAndAskRules?)null)));
        Assert.That(Status(await Setup().SavePerson(Anna, new PointAndAskPersonRequest(false))), Is.EqualTo(409));
        Assert.That(Status(await Setup().RemovePerson(Anna)), Is.EqualTo(409));
        Assert.That(Status(Setup().SaveRules(PointAndAskRules.Starters)), Is.EqualTo(409));
        Assert.That(_links.Get(Anna)?.ApiUserKey, Is.EqualTo(AnnasMcp));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Setting_up_says_whether_the_site_is_live_or_the_setting_is_off(bool live)
    {
        _gate.IsAllowed = false;
        _gate.IsLiveSite = live;

        McpPointAndAskResponse setup = Value<McpPointAndAskResponse>(await Setup().GetPointAndAsk());

        Assert.That((setup.Allowed, setup.LiveSite), Is.EqualTo((false, live)));
    }

    [Test]
    public async Task Only_a_person_who_is_not_linked_hears_whether_their_code_still_works()
    {
        PointAndAskCode code = _codes.GetOrCreate(Anna);
        Assert.That(Value<AsksResponse>(await Requests(Anna).GetAsks()).Code, Is.Null);

        _links.Remove(Anna);
        Assert.That(Value<AsksResponse>(await Requests(Anna).GetAsks()).Code?.Code, Is.EqualTo(code.Code));

        _codes.Take(code.Code, Anna);
        Assert.That(Value<AsksResponse>(await Requests(Anna).GetAsks()).Code, Is.Null);
    }

    [Test]
    public async Task A_person_cannot_take_or_answer()
    {
        Guid id = await Add(Anna);
        McpAsksController person = Requests(Anna);

        Assert.That(Status(await person.TakeNext()), Is.EqualTo(403));
        Assert.That(Status(await person.Answer(id, new AskAnswerRequest("done", "Done"))), Is.EqualTo(403));
        Assert.That(Status(await person.ShowOptions(id, Options("Bold"))), Is.EqualTo(403));
        Assert.That(Status(await person.GetPicture(id, Guid.NewGuid())), Is.EqualTo(403));
    }

    [Test]
    public async Task An_api_user_cannot_add_or_keep()
    {
        Guid id = await Add(Anna);
        McpAsksController api = Requests(AnnasMcp);

        Assert.That(Status(await api.AddAsk(NewAsk())), Is.EqualTo(403));
        Assert.That(Status(await api.Keep(id, new AskKeepRequest("Bold"))), Is.EqualTo(403));
        Assert.That(Status(await api.RemoveAsk(id)), Is.EqualTo(403));
        Assert.That(Value<AsksResponse>(await api.GetAsks()).Asks, Is.Empty);
    }

    [Test]
    public async Task An_api_user_nobody_uses_is_told_what_to_do()
    {
        IActionResult result = await Requests(FreeMcp).TakeNext();

        Assert.That(Status(result), Is.EqualTo(409));
        Assert.That(((ProblemDetails)((ObjectResult)result).Value!).Detail, Does.Contain("the sentence with the code"));
    }

    [Test]
    public async Task Asking_on_a_page_the_person_may_not_open_is_refused()
    {
        _access.Closed.Add(Page);

        Assert.That(Status(await Requests(Anna).AddAsk(NewAsk())), Is.EqualTo(403));
        Assert.That(_queue.GetAll(Anna), Is.Empty);
    }

    // The requests.

    [Test]
    public async Task Next_gives_only_the_linked_persons_requests()
    {
        await Add(Anna, "Anna's request");

        Assert.That(Status(await Requests(BosMcp).TakeNext()), Is.EqualTo(204));
        NextAskResponse next = Value<NextAskResponse>(await Requests(AnnasMcp).TakeNext());
        Assert.That((next.From.Name, next.Ask.Text), Is.EqualTo(("Anna", "Anna's request")));
        Assert.That(Status(await Requests(AnnasMcp).TakeNext()), Is.EqualTo(204));
    }

    [Test]
    public async Task Next_remembers_the_session_of_the_ai_tool()
    {
        await Add(Anna);
        Guid session = Guid.NewGuid();
        McpAsksController api = Requests(AnnasMcp);
        api.Request.Headers["X-Umbrella-Session"] = session.ToString();

        Assert.That(Value<NextAskResponse>(await api.TakeNext()).Ask.SessionId, Is.EqualTo(session));
    }

    [Test]
    public async Task Next_sends_only_the_notes_for_the_section_types_pointed_at()
    {
        _rules.Save(new PointAndAskRules("Our colours.", new Dictionary<string, string> { ["hero"] = "Keep the picture.", ["quote"] = "Short." }, []));
        await Add(Anna);

        NextAskResponse next = Value<NextAskResponse>(await Requests(AnnasMcp).TakeNext());

        Assert.That(next.HouseRules, Is.EqualTo("Our colours."));
        Assert.That(next.SectionNotes.Keys, Is.EqualTo(new[] { "hero" }));
    }

    [Test]
    public async Task The_site_fills_in_which_document_holds_the_section()
    {
        // The request has no field for it, so a browser can't say otherwise.
        await Add(Anna);

        AskBlock block = _queue.GetAll(Anna).Single().Places.Single().Block!;

        Assert.That((block.DocumentKey, block.PropertyAlias), Is.EqualTo(((Guid?)Page, "main")));
        Assert.That(typeof(AskBlockRequest).GetProperties().Select(p => p.Name), Is.EquivalentTo(new[] { "Key", "TypeAlias" }));
    }

    [Test]
    public async Task The_AI_gets_what_lies_around_an_area()
    {
        await Requests(Anna).AddAsk(AreaAsk());

        AskPlace place = Value<NextAskResponse>(await Requests(AnnasMcp).TakeNext()).Ask.Places.Single();

        Assert.That(place.Area, Is.EqualTo(new AskArea(40, 900, 300, 120, 1280)));
        Assert.That(place.Near!.Select(n => (n.Side, n.Distance, n.Element.Text)), Is.EqualTo(new[] { (AskSide.Around, 0, (string?)null), (AskSide.Below, 24, "Opening hours") }));
        Assert.That(place.Html, Is.EqualTo("<section class=\"intro\">secret-html</section>"));
    }

    // The chat asks for the list all the time, and has no use for these.
    [Test]
    public async Task The_chat_does_not_get_the_html_back()
    {
        AskPlace added = Value<AskResponse>(await Requests(Anna).AddAsk(AreaAsk())).Places.Single();
        AsksResponse list = Value<AsksResponse>(await Requests(Anna).GetAsks());

        foreach (AskPlace place in new[] { added, list.Asks.Single().Places.Single() })
        {
            Assert.That((place.Area?.Width, place.Near, place.Html), Is.EqualTo(((int?)300, (IReadOnlyList<AskNeighbour>?)null, (string?)null)));
        }
    }

    [Test]
    public async Task Sides_are_camel_case_words()
    {
        await Requests(Anna).AddAsk(AreaAsk());

        string json = JsonSerializer.Serialize(Value<NextAskResponse>(await Requests(AnnasMcp).TakeNext()), JsonSerializerOptions.Web);

        Assert.That(json, Does.Contain("\"side\":\"around\"").And.Contain("\"side\":\"below\"").And.Contain("\"pageWidth\":1280"));
    }

    [Test]
    public async Task An_answer_keeps_the_mark()
    {
        _rules.Save(new PointAndAskRules("", new Dictionary<string, string> { ["hero"] = "Keep the picture." }, []));
        Guid first = await Add(Anna, "Change this");
        await Requests(AnnasMcp).TakeNext();
        await Requests(AnnasMcp).Answer(first, new AskAnswerRequest("question", "How?"));
        Guid second = Value<AskResponse>(await Requests(Anna).AddAsk(new AskRequest("Bolder", [], ReplyTo: first))).Id;
        await Requests(AnnasMcp).TakeNext();
        await Requests(AnnasMcp).Answer(second, new AskAnswerRequest("question", "How bold?"));
        Guid third = Value<AskResponse>(await Requests(Anna).AddAsk(new AskRequest("Very", [], ReplyTo: second))).Id;

        NextAskResponse next = Value<NextAskResponse>(await Requests(AnnasMcp).TakeNext());

        Assert.That((next.Ask.Id, next.Ask.Places.Single().Block!.Key), Is.EqualTo((third, Hero)));
        Assert.That(next.SectionNotes.Keys, Is.EqualTo(new[] { "hero" }));
        // Otherwise the page would show the same pin three times.
        AsksResponse list = Value<AsksResponse>(await Requests(Anna).GetAsks());
        Assert.That(list.Asks.Where(a => a.ReplyTo is not null).SelectMany(a => a.Places), Is.Empty);

        await Requests(AnnasMcp).Answer(third, new AskAnswerRequest("done", "It is bold"));
        Assert.That(RewindAskDetail.FromJson(_sessions.Changes.Values.Single().Detail)!.Page, Is.EqualTo("/"));
    }

    [Test]
    public async Task Another_persons_request_and_picture_are_not_found()
    {
        Guid id = Value<AskResponse>(await Requests(Anna).AddAsk(NewAsk() with { Pictures = [new("sketch.png", Png)] })).Id;
        Guid picture = _queue.GetAll(Anna).Single().Pictures.Single().Id;

        Assert.That(Status(await Requests(Bo).RemoveAsk(id)), Is.EqualTo(404));
        Assert.That(Status(await Requests(BosMcp).GetPicture(id, picture)), Is.EqualTo(404));
        Assert.That(Status(await Requests(BosMcp).Answer(id, new AskAnswerRequest("done", "Done"))), Is.EqualTo(404));
        Assert.That(((AskPictureResponse)((OkObjectResult)await Requests(AnnasMcp).GetPicture(id, picture)).Value!).Data, Is.EqualTo(Png));
    }

    [Test]
    public async Task The_picture_type_is_read_from_the_bytes()
    {
        byte[] svg = "<svg onload='x'/>"u8.ToArray();

        Assert.That(Status(await Requests(Anna).AddAsk(NewAsk() with { Pictures = [new("photo.png", svg)] })), Is.EqualTo(400));
        Assert.That(Status(await Requests(Anna).AddAsk(NewAsk() with { Pictures = [new("photo.png", null)] })), Is.EqualTo(400));
        AskResponse added = Value<AskResponse>(await Requests(Anna).AddAsk(NewAsk() with { Pictures = [new("photo.svg", Png)] }));
        Assert.That(added.Pictures.Single().ContentType, Is.EqualTo("image/png"));
    }

    [TestCase("/news?page=2", 201)]
    [TestCase("//evil.example/", 400)]
    [TestCase("https://evil.example/", 400)]
    [TestCase("/\\evil.example", 400)]
    [TestCase(null, 400)]
    public async Task A_request_is_on_a_page_of_this_site(string? url, int expected) =>
        Assert.That(Status(await Requests(Anna).AddAsk(NewAsk(url: url))), Is.EqualTo(expected));

    [Test]
    public async Task A_request_over_a_limit_is_refused()
    {
        AskPlaceRequest place = NewAsk().Places!.Single();
        AskNeighbourRequest near = new(AskSide.Below, 24, new AskElementRequest("p"));
        AskRequest[] tooMuch =
        [
            NewAsk() with { Text = " " },
            NewAsk() with { Text = new string('a', 2001) },
            NewAsk() with { Places = [] },
            NewAsk() with { Places = Enumerable.Range(1, 6).Select(n => place with { Number = n }).ToList() },
            NewAsk() with { Places = [place, place] },
            NewAsk() with { Places = [place with { Contains = Enumerable.Repeat(new AskBlockRequest(Hero), 21).ToList() }] },
            NewAsk() with { Places = [place with { Element = new AskElementRequest("p", Text: new string('a', 201)) }] },
            NewAsk() with { Places = [place with { Html = new string('a', 4001) }] },
            NewAsk() with { Places = [place with { Near = Enumerable.Repeat(near, 10).ToList() }] },
            NewAsk() with { Places = [place with { Near = [near with { Element = new AskElementRequest("p", Text: new string('a', 201)) }] }] },
            NewAsk() with { Places = [place with { Near = [near with { Distance = -1 }] }] },
            NewAsk() with { Places = [place with { Area = new AskArea(0, 0, 0, 10, 1280) }] },
            NewAsk() with { Places = [place with { Area = new AskArea(-1, 0, 10, 10, 1280) }] },
            NewAsk() with { Pictures = Enumerable.Repeat(new AskPictureRequest("a.png", Png), 4).ToList() },
            NewAsk() with { Pictures = [new("a.png", [.. Png, .. new byte[3 * 1024 * 1024]])] },
        ];

        foreach (AskRequest request in tooMuch)
        {
            Assert.That(Status(await Requests(Anna).AddAsk(request)), Is.EqualTo(400));
        }

        Assert.That(_queue.GetAll(Anna), Is.Empty);
    }

    // JSON can hold null where the types say it can't.
    [Test]
    public async Task Empty_entries_in_a_list_are_refused()
    {
        AskPlaceRequest place = NewAsk().Places!.Single();
        AskRequest[] asks =
        [
            NewAsk() with { Places = [null!] },
            NewAsk() with { Places = [place with { Contains = [null!] }] },
            NewAsk() with { Places = [place with { Near = [null!] }] },
            NewAsk() with { Places = [place with { Near = [new AskNeighbourRequest(AskSide.Below, 24, null)] }] },
            NewAsk() with { Places = [place with { Near = [new AskNeighbourRequest(AskSide.Below, 24, new AskElementRequest("p", Styles: new Dictionary<string, string> { ["color"] = null! }))] }] },
            NewAsk() with { Places = [place with { Element = new AskElementRequest("p", Styles: new Dictionary<string, string> { ["color"] = null! }) }] },
            NewAsk() with { Pictures = [null!] },
        ];
        foreach (AskRequest ask in asks)
        {
            Assert.That(Status(await Requests(Anna).AddAsk(ask)), Is.EqualTo(400));
        }

        Guid id = await Add(Anna);
        await Requests(AnnasMcp).TakeNext();
        AskControlRequest choice = new("look", "Look", "choice", "a", Choices: [null!]);
        AskOptionRequest[] options = [null!, new("A", Css: "&{}", Controls: [null!]), new("A", Css: "&{}", Controls: [choice])];
        foreach (AskOptionRequest option in options)
        {
            Assert.That(Status(await Requests(AnnasMcp).ShowOptions(id, new AskOptionsRequest([option]))), Is.EqualTo(400));
        }

        Assert.That(Status(await Requests(Anna).SaveShortcuts(new AskShortcutsRequest([null!]))), Is.EqualTo(400));
        PointAndAskRules rules = PointAndAskRules.Starters with { SectionNotes = new Dictionary<string, string> { ["hero"] = null! } };
        Assert.That(Status(Setup().SaveRules(rules)), Is.EqualTo(400));
    }

    [Test]
    public async Task A_full_list_is_a_conflict()
    {
        for (var i = 0; i < 50; i++)
        {
            await Add(Anna);
        }

        Assert.That(Status(await Requests(Anna).AddAsk(NewAsk())), Is.EqualTo(409));
    }

    [Test]
    public async Task An_option_goes_from_the_ai_tool_to_the_person_and_back()
    {
        Guid id = await Add(Anna);
        await Requests(AnnasMcp).TakeNext();
        Assert.That(Status(await Requests(AnnasMcp).ShowOptions(id, Options("Bold", "Calm"))), Is.EqualTo(204));

        Assert.That(Status(await Requests(Anna).Keep(id, new AskKeepRequest("Unknown"))), Is.EqualTo(404));
        Assert.That(
            Status(await Requests(Anna).Keep(id, new AskKeepRequest("Calm", new Dictionary<string, string> { ["other"] = "1" }))),
            Is.EqualTo(400));
        Assert.That(
            Status(await Requests(Anna).Keep(id, new AskKeepRequest("Calm", new Dictionary<string, string> { ["size"] = "60" }))),
            Is.EqualTo(204));

        AskKept kept = Value<NextAskResponse>(await Requests(AnnasMcp).TakeNext()).Ask.Kept!;
        Assert.That((kept.Name, kept.Values["size"], kept.Values["color"]), Is.EqualTo(("Calm", "60", "#ff0000")));
    }

    [Test]
    public async Task None_of_these_and_again_send_the_request_back()
    {
        Guid id = await Add(Anna);
        await Requests(AnnasMcp).TakeNext();
        await Requests(AnnasMcp).ShowOptions(id, Options("Bold"));
        Assert.That(Status(await Requests(Anna).NoneOfThese(id, new AskCommentRequest(new string('a', 2001)))), Is.EqualTo(400));
        Assert.That(Status(await Requests(Anna).NoneOfThese(id, new AskCommentRequest("Calmer"))), Is.EqualTo(204));

        Assert.That(Value<NextAskResponse>(await Requests(AnnasMcp).TakeNext()).Ask.Text, Does.Contain("Calmer"));
        Assert.That(Status(await Requests(Anna).SendAgain(id)), Is.EqualTo(404));
        Assert.That(Status(await Requests(AnnasMcp).Answer(id, new AskAnswerRequest("failed", "No stylesheet"))), Is.EqualTo(204));
        Assert.That(Status(await Requests(Anna).SendAgain(id)), Is.EqualTo(204));
    }

    [Test]
    public async Task An_answer_needs_a_known_status_and_a_message()
    {
        Guid id = await Add(Anna);
        await Requests(AnnasMcp).TakeNext();

        Assert.That(Status(await Requests(AnnasMcp).Answer(id, new AskAnswerRequest("noAnswer", "x"))), Is.EqualTo(400));
        Assert.That(Status(await Requests(AnnasMcp).Answer(id, new AskAnswerRequest("done", " "))), Is.EqualTo(400));
        Assert.That(Status(await Requests(AnnasMcp).Answer(id, new AskAnswerRequest("working", "Adding the form"))), Is.EqualTo(204));
        Assert.That(Value<AsksResponse>(await Requests(Anna).GetAsks()).Asks.Single().Message, Is.EqualTo("Adding the form"));
    }

    [Test]
    public async Task Options_that_cannot_work_are_refused()
    {
        Guid id = await Add(Anna);
        await Requests(AnnasMcp).TakeNext();
        AskControlRequest range = new("size", "Size", "range", "40", 60, 20);
        AskOptionRequest[][] broken =
        [
            [],
            [.. Options("A", "B", "C", "D", "E").Options!],
            [.. Options("Same", "Same").Options!],
            [new("Nothing")],
            [new("Long", Css: new string('a', 20_001))],
            [new("Backwards", Css: "&{}", Controls: [range])],
            [new("Bad key", Css: "&{}", Controls: [range with { Key = "a}b", Min = 1, Max = 2 }])],
            [new("No choices", Css: "&{}", Controls: [new("look", "Look", "choice", "a")])],
            [new("Unknown", Css: "&{}", Controls: [new("look", "Look", "script", "a")])],
        ];

        foreach (AskOptionRequest[] options in broken)
        {
            Assert.That(Status(await Requests(AnnasMcp).ShowOptions(id, new AskOptionsRequest(options))), Is.EqualTo(400));
        }
    }

    [Test]
    public async Task Own_shortcuts_are_saved_and_checked()
    {
        AskShortcut own = new(Guid.NewGuid(), "Bolder", "text", "Make this bolder.", "any", []);
        Assert.That(Status(await Requests(Anna).SaveShortcuts(new AskShortcutsRequest([own]))), Is.EqualTo(204));
        Assert.That(Status(await Requests(Anna).SaveShortcuts(new AskShortcutsRequest([own with { Name = "" }]))), Is.EqualTo(400));

        AsksResponse asks = Value<AsksResponse>(await Requests(Anna).GetAsks());
        Assert.That(asks.OwnShortcuts.Single().Name, Is.EqualTo("Bolder"));
        Assert.That(asks.Shortcuts, Has.Count.EqualTo(7));
        Assert.That(Value<AsksResponse>(await Requests(Bo).GetAsks()).OwnShortcuts, Is.Empty);
    }

    [Test]
    public async Task Pictures_are_never_in_the_list_and_words_are_camel_case()
    {
        await Requests(Anna).AddAsk(NewAsk() with { Pictures = [new("sketch.png", Png)] });

        string json = JsonSerializer.Serialize(Value<AsksResponse>(await Requests(Anna).GetAsks()), JsonSerializerOptions.Web);

        Assert.That(json, Does.Contain("\"state\":\"ready\"").And.Contain("\"status\":\"waiting\"").And.Contain("\"kind\":\"element\""));
        Assert.That(json, Does.Not.Contain(Convert.ToBase64String(Png)));
    }

    // Setting up.

    [Test]
    public async Task Setup_lists_the_people()
    {
        McpPointAndAskResponse setup = Value<McpPointAndAskResponse>(await Setup().GetPointAndAsk());

        Assert.That(setup.People.Select(p => p.Name), Is.EqualTo(new[] { "Anna", "Bo" }));
        Assert.That(setup.Rules!.Shortcuts, Has.Count.EqualTo(7));
    }

    [Test]
    public async Task An_admin_switches_a_link_off_and_on_but_makes_none()
    {
        _links.Remove(Bo);

        Assert.That(Status(await Setup().SavePerson(Bo, new PointAndAskPersonRequest(true))), Is.EqualTo(404));
        Assert.That(Status(await Setup().SavePerson(Anna, new PointAndAskPersonRequest(false))), Is.EqualTo(204));
        Assert.That(_links.Get(Anna), Is.EqualTo(new PointAndAskPerson(Anna, AnnasMcp, false)));
        Assert.That(Status(await Setup().SavePerson(Anna, new PointAndAskPersonRequest(true))), Is.EqualTo(204));
        Assert.That(_links.Get(Anna), Is.EqualTo(new PointAndAskPerson(Anna, AnnasMcp, true)));
        Assert.That(_links.Get(Bo), Is.Null);
    }

    [Test]
    public async Task Removing_a_link_twice_finds_nothing()
    {
        Assert.That(Status(await Setup().RemovePerson(Anna)), Is.EqualTo(204));
        Assert.That(Status(await Setup().RemovePerson(Anna)), Is.EqualTo(404));
    }

    [Test]
    public async Task Switching_off_or_unlinking_clears_the_persons_requests()
    {
        await Add(Anna);
        await Add(Bo);

        await Setup().SavePerson(Anna, new PointAndAskPersonRequest(false));
        await Setup().RemovePerson(Bo);

        Assert.That(_queue.GetAll(Anna), Is.Empty);
        Assert.That(_queue.GetAll(Bo), Is.Empty);
    }

    [Test]
    public async Task Switching_on_what_is_on_keeps_the_requests()
    {
        await Add(Anna);

        await Setup().SavePerson(Anna, new PointAndAskPersonRequest(true));

        Assert.That(_queue.GetAll(Anna), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task The_chat_knows_what_it_is_connected_to()
    {
        Assert.That(Value<AsksResponse>(await Requests(Anna).GetAsks()).Connection?.ApiUserName, Is.EqualTo("Anna's MCP"));

        _links.Remove(Anna);
        Assert.That(Value<AsksResponse>(await Requests(Anna).GetAsks()).Connection, Is.Null);
    }

    [Test]
    public void Rules_are_saved_and_checked()
    {
        Assert.That(Status(Setup().SaveRules(PointAndAskRules.Starters with { HouseRules = "Our colours." })), Is.EqualTo(204));
        Assert.That(Status(Setup().SaveRules(PointAndAskRules.Starters with { HouseRules = new string('a', 4001) })), Is.EqualTo(400));
        Assert.That(_rules.Get().HouseRules, Is.EqualTo("Our colours."));
    }

    [Test]
    public async Task A_finished_request_is_listed_in_the_session()
    {
        Guid id = await Add(Anna, "Make this\n  bolder");
        await Requests(AnnasMcp).TakeNext();
        await Requests(AnnasMcp).Answer(id, new AskAnswerRequest("working", "Making it bold"));
        Assert.That(_sessions.Changes, Is.Empty);

        await Requests(AnnasMcp).Answer(id, new AskAnswerRequest("done", "Changed home.cshtml"));

        RewindChange change = _sessions.Changes.Values.Single();
        Assert.That(
            (change.ItemType, change.ItemKey, change.Name, change.What),
            Is.EqualTo((RewindItemType.Ask, id, "Make this bolder", RewindWhat.None)));
        Assert.That(RewindAskDetail.FromJson(change.Detail), Is.EqualTo(new RewindAskDetail("/", "Changed home.cshtml")));
    }

    [Test]
    public async Task A_finished_request_keeps_no_html()
    {
        Guid id = Value<AskResponse>(await Requests(Anna).AddAsk(AreaAsk())).Id;
        await Requests(AnnasMcp).TakeNext();
        await Requests(AnnasMcp).Answer(id, new AskAnswerRequest("done", "Done"));

        Assert.That(_sessions.Changes.Values.Single().Detail, Does.Not.Contain("secret-html").And.Not.Contain("Opening hours"));
    }

    [Test]
    public async Task A_long_text_is_cut()
    {
        Guid id = await Add(Anna, new string('a', 300));
        await Requests(AnnasMcp).TakeNext();
        await Requests(AnnasMcp).Answer(id, new AskAnswerRequest("done", "Done"));

        Assert.That(_sessions.Changes.Values.Single().Name, Is.EqualTo(new string('a', 100) + "…"));
    }

    [TestCase("failed")]
    [TestCase("question")]
    public async Task A_request_that_changed_nothing_is_not_listed(string status)
    {
        Guid id = await Add(Anna);
        await Requests(AnnasMcp).TakeNext();
        await Requests(AnnasMcp).Answer(id, new AskAnswerRequest(status, "Which one?"));

        Assert.That(_sessions.Changes, Is.Empty);
    }

    private readonly FakeRewindRepository _sessions = new();

    private RewindRecorder Recorder() => new(
        _sessions, new FakeRewindContentAccess(), new FakeRewindScope(),
        new FakeRewindCallerProvider { Caller = new RewindCaller(AnnasMcp, 1, Guid.NewGuid(), "claude-code") },
        Microsoft.Extensions.Options.Options.Create(new RewindOptions()), TimeProvider.System, NullLogger<RewindRecorder>.Instance);

    private McpAsksController Requests(Guid caller) =>
        new(_people, _queue, _rules, new FakeOwners(), _access, new FakeBackOfficeSecurityAccessor(_users.Single(u => u.Key == caller)), Recorder(), _codes, TimeProvider.System)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

    private McpPointAndAskController Setup() => new(_gate, _people, _queue, _rules, NullLogger<McpPointAndAskController>.Instance);

    private async Task<Guid> Add(Guid person, string text = "Make this bolder") =>
        Value<AskResponse>(await Requests(person).AddAsk(NewAsk() with { Text = text })).Id;

    private static AskRequest NewAsk(string? url = "/") => new(
        "Make this bolder",
        [new AskPlaceRequest(1, AskKind.Element, "Heading", url, Page, "en-US", new AskBlockRequest(Hero, "hero"))]);

    private static AskRequest AreaAsk() => new(
        "Put the hours here",
        [
            new AskPlaceRequest(
                1, AskKind.Area, "Area of 1 section", "/", Page, "en-US", Contains: [new AskBlockRequest(Hero, "hero")],
                Area: new AskArea(40, 900, 300, 120, 1280),
                Near: [new(AskSide.Around, 0, new AskElementRequest("section", Classes: "intro")), new(AskSide.Below, 24, new AskElementRequest("h2", Text: "Opening hours"))],
                Html: "<section class=\"intro\">secret-html</section>"),
        ]);

    private static AskOptionsRequest Options(params string[] names) => new(names
        .Select(name => new AskOptionRequest(name, Css: "&{font-size:var(--um-size)}", Controls:
        [
            new("size", "Size", "range", "40", 20, 80, 1, "px"),
            new("color", "Colour", "color", "#ff0000"),
        ]))
        .ToList());

    private static T Value<T>(IActionResult result) => (T)((ObjectResult)result).Value!;

    private static int? Status(IActionResult result) => result switch
    {
        ObjectResult o => o.StatusCode,
        StatusCodeResult s => s.StatusCode,
        _ => null,
    };

    private static string? Policy(Type controller) => controller.GetCustomAttribute<AuthorizeAttribute>(inherit: false)?.Policy;

    private sealed class FakeAccess : IPointAndAskAccess
    {
        public HashSet<Guid> Closed { get; } = [];

        public Task<bool> MayOpenAsync(ClaimsPrincipal person, Guid documentKey) => Task.FromResult(!Closed.Contains(documentKey));
    }

    private sealed class FakeOwners : IAskOwnerFinder
    {
        public (Guid DocumentKey, string PropertyAlias)? Find(Guid blockKey, Guid pageKey) =>
            blockKey == Hero ? (pageKey, "main") : null;
    }
}

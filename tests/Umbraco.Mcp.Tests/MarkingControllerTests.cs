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
using Umbraco.Mcp.Marking;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class MarkingControllerTests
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
        MarkingUsers.Person(Anna, "Anna"),
        MarkingUsers.Person(Bo, "Bo"),
        MarkingUsers.Api(AnnasMcp, "Anna's MCP"),
        MarkingUsers.Api(BosMcp, "Bo's MCP"),
        MarkingUsers.Api(FreeMcp, "Free MCP"),
    ];

    private readonly FakeMarkingGate _gate = new();
    private readonly FakeAccess _access = new();
    private readonly KeyValueMarkingPeopleStore _links = new(new FakeKeyValueService());
    private readonly KeyValueMarkingRulesStore _rules = new(new FakeKeyValueService());
    private readonly MarkQueue _queue = new(TimeProvider.System);
    private readonly MarkingCodes _codes = new(TimeProvider.System);
    private readonly MarkingPeople _people;

    public MarkingControllerTests()
    {
        _people = new MarkingPeople(_links, FakeUsers.Of(_users), _gate);
        _links.Save(new MarkingPerson(Anna, AnnasMcp, true));
        _links.Save(new MarkingPerson(Bo, BosMcp, true));
    }

    // Who may call what.

    [Test]
    public void An_editor_without_settings_can_mark_but_not_set_up()
    {
        Assert.That(Policy(typeof(McpMarksController)), Is.EqualTo(AuthorizationPolicies.BackOfficeAccess));
        Assert.That(Policy(typeof(McpMarkingController)), Is.EqualTo(AuthorizationPolicies.SectionAccessSettings));
    }

    [Test]
    public async Task Every_marking_endpoint_refuses_on_a_live_site()
    {
        Guid id = await Add(Anna);
        _gate.IsAllowed = false;
        McpMarksController person = Marks(Anna);
        McpMarksController api = Marks(AnnasMcp);

        Assert.That(Value<MarksResponse>(await person.GetMarks()).State, Is.EqualTo(MarkerState.NotAllowedHere));
        Assert.That(Value<MarksResponse>(await person.GetMarks()).Marks, Is.Empty);
        Assert.That(Status(await person.AddMark(Wish())), Is.EqualTo(403));
        Assert.That(Status(await person.Keep(id, new MarkKeepRequest("Bold"))), Is.EqualTo(403));
        Assert.That(Status(await person.NoneOfThese(id, new MarkCommentRequest())), Is.EqualTo(403));
        Assert.That(Status(await person.SendAgain(id)), Is.EqualTo(403));
        Assert.That(Status(await person.RemoveMark(id)), Is.EqualTo(403));
        Assert.That(Status(await person.SaveShortcuts(new MarkShortcutsRequest([]))), Is.EqualTo(403));
        Assert.That(Status(await api.TakeNext()), Is.EqualTo(409));
        Assert.That(Status(await api.GetPicture(id, Guid.NewGuid())), Is.EqualTo(409));
        Assert.That(Status(await api.Answer(id, new MarkAnswerRequest("done", "Done"))), Is.EqualTo(409));
        Assert.That(Status(await api.ShowOptions(id, Options("Bold"))), Is.EqualTo(409));

        McpMarkingResponse setup = Value<McpMarkingResponse>(await Setup().GetMarking());
        Assert.That((setup.Allowed, setup.People.Count, setup.Rules), Is.EqualTo((false, 0, (MarkingRules?)null)));
        Assert.That(Status(await Setup().SavePerson(Anna, new MarkingPersonRequest(false))), Is.EqualTo(409));
        Assert.That(Status(await Setup().RemovePerson(Anna)), Is.EqualTo(409));
        Assert.That(Status(Setup().SaveRules(MarkingRules.Starters)), Is.EqualTo(409));
        Assert.That(_links.Get(Anna)?.ApiUserKey, Is.EqualTo(AnnasMcp));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Setting_up_says_whether_the_site_is_live_or_the_setting_is_off(bool live)
    {
        _gate.IsAllowed = false;
        _gate.IsLiveSite = live;

        McpMarkingResponse setup = Value<McpMarkingResponse>(await Setup().GetMarking());

        Assert.That((setup.Allowed, setup.LiveSite), Is.EqualTo((false, live)));
    }

    [Test]
    public async Task Only_a_person_who_is_not_linked_hears_whether_their_code_still_works()
    {
        MarkingCode code = _codes.GetOrCreate(Anna);
        Assert.That(Value<MarksResponse>(await Marks(Anna).GetMarks()).Code, Is.Null);

        _links.Remove(Anna);
        Assert.That(Value<MarksResponse>(await Marks(Anna).GetMarks()).Code?.Code, Is.EqualTo(code.Code));

        _codes.Take(code.Code, Anna);
        Assert.That(Value<MarksResponse>(await Marks(Anna).GetMarks()).Code, Is.Null);
    }

    [Test]
    public async Task A_person_cannot_take_or_answer()
    {
        Guid id = await Add(Anna);
        McpMarksController person = Marks(Anna);

        Assert.That(Status(await person.TakeNext()), Is.EqualTo(403));
        Assert.That(Status(await person.Answer(id, new MarkAnswerRequest("done", "Done"))), Is.EqualTo(403));
        Assert.That(Status(await person.ShowOptions(id, Options("Bold"))), Is.EqualTo(403));
        Assert.That(Status(await person.GetPicture(id, Guid.NewGuid())), Is.EqualTo(403));
    }

    [Test]
    public async Task An_api_user_cannot_add_or_keep()
    {
        Guid id = await Add(Anna);
        McpMarksController api = Marks(AnnasMcp);

        Assert.That(Status(await api.AddMark(Wish())), Is.EqualTo(403));
        Assert.That(Status(await api.Keep(id, new MarkKeepRequest("Bold"))), Is.EqualTo(403));
        Assert.That(Status(await api.RemoveMark(id)), Is.EqualTo(403));
        Assert.That(Value<MarksResponse>(await api.GetMarks()).Marks, Is.Empty);
    }

    [Test]
    public async Task An_api_user_nobody_marks_with_is_told_what_to_do()
    {
        IActionResult result = await Marks(FreeMcp).TakeNext();

        Assert.That(Status(result), Is.EqualTo(409));
        Assert.That(((ProblemDetails)((ObjectResult)result).Value!).Detail, Does.Contain("the sentence with the code"));
    }

    [Test]
    public async Task Marking_a_page_the_person_may_not_open_is_refused()
    {
        _access.Closed.Add(Page);

        Assert.That(Status(await Marks(Anna).AddMark(Wish())), Is.EqualTo(403));
        Assert.That(_queue.GetAll(Anna), Is.Empty);
    }

    // The marks.

    [Test]
    public async Task Next_gives_only_the_linked_persons_marks()
    {
        await Add(Anna, "Anna's wish");

        Assert.That(Status(await Marks(BosMcp).TakeNext()), Is.EqualTo(204));
        NextMarkResponse next = Value<NextMarkResponse>(await Marks(AnnasMcp).TakeNext());
        Assert.That((next.From.Name, next.Mark.Wish), Is.EqualTo(("Anna", "Anna's wish")));
        Assert.That(Status(await Marks(AnnasMcp).TakeNext()), Is.EqualTo(204));
    }

    [Test]
    public async Task Next_remembers_the_session_of_the_ai_tool()
    {
        await Add(Anna);
        Guid session = Guid.NewGuid();
        McpMarksController api = Marks(AnnasMcp);
        api.Request.Headers["X-Umbrella-Session"] = session.ToString();

        Assert.That(Value<NextMarkResponse>(await api.TakeNext()).Mark.SessionId, Is.EqualTo(session));
    }

    [Test]
    public async Task Next_sends_only_the_notes_for_the_marked_section_types()
    {
        _rules.Save(new MarkingRules("Our colours.", new Dictionary<string, string> { ["hero"] = "Keep the picture.", ["quote"] = "Short." }, []));
        await Add(Anna);

        NextMarkResponse next = Value<NextMarkResponse>(await Marks(AnnasMcp).TakeNext());

        Assert.That(next.HouseRules, Is.EqualTo("Our colours."));
        Assert.That(next.SectionNotes.Keys, Is.EqualTo(new[] { "hero" }));
    }

    [Test]
    public async Task The_site_fills_in_which_document_holds_the_section()
    {
        // The request has no field for it, so a browser can't say otherwise.
        await Add(Anna);

        MarkBlock block = _queue.GetAll(Anna).Single().Places.Single().Block!;

        Assert.That((block.DocumentKey, block.PropertyAlias), Is.EqualTo(((Guid?)Page, "main")));
        Assert.That(typeof(MarkBlockRequest).GetProperties().Select(p => p.Name), Is.EquivalentTo(new[] { "Key", "TypeAlias" }));
    }

    [Test]
    public async Task Another_persons_mark_and_picture_are_not_found()
    {
        Guid id = Value<MarkResponse>(await Marks(Anna).AddMark(Wish() with { Pictures = [new("sketch.png", Png)] })).Id;
        Guid picture = _queue.GetAll(Anna).Single().Pictures.Single().Id;

        Assert.That(Status(await Marks(Bo).RemoveMark(id)), Is.EqualTo(404));
        Assert.That(Status(await Marks(BosMcp).GetPicture(id, picture)), Is.EqualTo(404));
        Assert.That(Status(await Marks(BosMcp).Answer(id, new MarkAnswerRequest("done", "Done"))), Is.EqualTo(404));
        Assert.That(((MarkPictureResponse)((OkObjectResult)await Marks(AnnasMcp).GetPicture(id, picture)).Value!).Data, Is.EqualTo(Png));
    }

    [Test]
    public async Task The_picture_type_is_read_from_the_bytes()
    {
        byte[] svg = "<svg onload='x'/>"u8.ToArray();

        Assert.That(Status(await Marks(Anna).AddMark(Wish() with { Pictures = [new("photo.png", svg)] })), Is.EqualTo(400));
        Assert.That(Status(await Marks(Anna).AddMark(Wish() with { Pictures = [new("photo.png", null)] })), Is.EqualTo(400));
        MarkResponse added = Value<MarkResponse>(await Marks(Anna).AddMark(Wish() with { Pictures = [new("photo.svg", Png)] }));
        Assert.That(added.Pictures.Single().ContentType, Is.EqualTo("image/png"));
    }

    [TestCase("/news?page=2", 201)]
    [TestCase("//evil.example/", 400)]
    [TestCase("https://evil.example/", 400)]
    [TestCase("/\\evil.example", 400)]
    [TestCase(null, 400)]
    public async Task A_mark_is_on_a_page_of_this_site(string? url, int expected) =>
        Assert.That(Status(await Marks(Anna).AddMark(Wish(url: url))), Is.EqualTo(expected));

    [Test]
    public async Task A_mark_over_a_limit_is_refused()
    {
        MarkPlaceRequest place = Wish().Places!.Single();
        MarkRequest[] tooMuch =
        [
            Wish() with { Wish = " " },
            Wish() with { Wish = new string('a', 2001) },
            Wish() with { Places = [] },
            Wish() with { Places = Enumerable.Range(1, 6).Select(n => place with { Number = n }).ToList() },
            Wish() with { Places = [place, place] },
            Wish() with { Places = [place with { Contains = Enumerable.Repeat(new MarkBlockRequest(Hero), 21).ToList() }] },
            Wish() with { Places = [place with { Element = new MarkElementRequest("p", Text: new string('a', 201)) }] },
            Wish() with { Pictures = Enumerable.Repeat(new MarkPictureRequest("a.png", Png), 4).ToList() },
            Wish() with { Pictures = [new("a.png", [.. Png, .. new byte[3 * 1024 * 1024]])] },
        ];

        foreach (MarkRequest request in tooMuch)
        {
            Assert.That(Status(await Marks(Anna).AddMark(request)), Is.EqualTo(400));
        }

        Assert.That(_queue.GetAll(Anna), Is.Empty);
    }

    // JSON can hold null where the types say it can't.
    [Test]
    public async Task Empty_entries_in_a_list_are_refused()
    {
        MarkPlaceRequest place = Wish().Places!.Single();
        MarkRequest[] marks =
        [
            Wish() with { Places = [null!] },
            Wish() with { Places = [place with { Contains = [null!] }] },
            Wish() with { Places = [place with { Element = new MarkElementRequest("p", Styles: new Dictionary<string, string> { ["color"] = null! }) }] },
            Wish() with { Pictures = [null!] },
        ];
        foreach (MarkRequest mark in marks)
        {
            Assert.That(Status(await Marks(Anna).AddMark(mark)), Is.EqualTo(400));
        }

        Guid id = await Add(Anna);
        await Marks(AnnasMcp).TakeNext();
        MarkControlRequest choice = new("look", "Look", "choice", "a", Choices: [null!]);
        MarkOptionRequest[] options = [null!, new("A", Css: "&{}", Controls: [null!]), new("A", Css: "&{}", Controls: [choice])];
        foreach (MarkOptionRequest option in options)
        {
            Assert.That(Status(await Marks(AnnasMcp).ShowOptions(id, new MarkOptionsRequest([option]))), Is.EqualTo(400));
        }

        Assert.That(Status(await Marks(Anna).SaveShortcuts(new MarkShortcutsRequest([null!]))), Is.EqualTo(400));
        MarkingRules rules = MarkingRules.Starters with { SectionNotes = new Dictionary<string, string> { ["hero"] = null! } };
        Assert.That(Status(Setup().SaveRules(rules)), Is.EqualTo(400));
    }

    [Test]
    public async Task A_full_list_is_a_conflict()
    {
        for (var i = 0; i < 50; i++)
        {
            await Add(Anna);
        }

        Assert.That(Status(await Marks(Anna).AddMark(Wish())), Is.EqualTo(409));
    }

    [Test]
    public async Task An_option_goes_from_the_ai_tool_to_the_person_and_back()
    {
        Guid id = await Add(Anna);
        await Marks(AnnasMcp).TakeNext();
        Assert.That(Status(await Marks(AnnasMcp).ShowOptions(id, Options("Bold", "Calm"))), Is.EqualTo(204));

        Assert.That(Status(await Marks(Anna).Keep(id, new MarkKeepRequest("Unknown"))), Is.EqualTo(404));
        Assert.That(
            Status(await Marks(Anna).Keep(id, new MarkKeepRequest("Calm", new Dictionary<string, string> { ["other"] = "1" }))),
            Is.EqualTo(400));
        Assert.That(
            Status(await Marks(Anna).Keep(id, new MarkKeepRequest("Calm", new Dictionary<string, string> { ["size"] = "60" }))),
            Is.EqualTo(204));

        MarkKept kept = Value<NextMarkResponse>(await Marks(AnnasMcp).TakeNext()).Mark.Kept!;
        Assert.That((kept.Name, kept.Values["size"], kept.Values["color"]), Is.EqualTo(("Calm", "60", "#ff0000")));
    }

    [Test]
    public async Task None_of_these_and_again_send_the_mark_back()
    {
        Guid id = await Add(Anna);
        await Marks(AnnasMcp).TakeNext();
        await Marks(AnnasMcp).ShowOptions(id, Options("Bold"));
        Assert.That(Status(await Marks(Anna).NoneOfThese(id, new MarkCommentRequest(new string('a', 2001)))), Is.EqualTo(400));
        Assert.That(Status(await Marks(Anna).NoneOfThese(id, new MarkCommentRequest("Calmer"))), Is.EqualTo(204));

        Assert.That(Value<NextMarkResponse>(await Marks(AnnasMcp).TakeNext()).Mark.Wish, Does.Contain("Calmer"));
        Assert.That(Status(await Marks(Anna).SendAgain(id)), Is.EqualTo(404));
        Assert.That(Status(await Marks(AnnasMcp).Answer(id, new MarkAnswerRequest("failed", "No stylesheet"))), Is.EqualTo(204));
        Assert.That(Status(await Marks(Anna).SendAgain(id)), Is.EqualTo(204));
    }

    [Test]
    public async Task An_answer_needs_a_known_status_and_a_message()
    {
        Guid id = await Add(Anna);
        await Marks(AnnasMcp).TakeNext();

        Assert.That(Status(await Marks(AnnasMcp).Answer(id, new MarkAnswerRequest("noAnswer", "x"))), Is.EqualTo(400));
        Assert.That(Status(await Marks(AnnasMcp).Answer(id, new MarkAnswerRequest("done", " "))), Is.EqualTo(400));
        Assert.That(Status(await Marks(AnnasMcp).Answer(id, new MarkAnswerRequest("working", "Adding the form"))), Is.EqualTo(204));
        Assert.That(Value<MarksResponse>(await Marks(Anna).GetMarks()).Marks.Single().Message, Is.EqualTo("Adding the form"));
    }

    [Test]
    public async Task Options_that_cannot_work_are_refused()
    {
        Guid id = await Add(Anna);
        await Marks(AnnasMcp).TakeNext();
        MarkControlRequest range = new("size", "Size", "range", "40", 60, 20);
        MarkOptionRequest[][] broken =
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

        foreach (MarkOptionRequest[] options in broken)
        {
            Assert.That(Status(await Marks(AnnasMcp).ShowOptions(id, new MarkOptionsRequest(options))), Is.EqualTo(400));
        }
    }

    [Test]
    public async Task Own_shortcuts_are_saved_and_checked()
    {
        MarkShortcut own = new(Guid.NewGuid(), "Bolder", "wish", "Make this bolder.", "any", []);
        Assert.That(Status(await Marks(Anna).SaveShortcuts(new MarkShortcutsRequest([own]))), Is.EqualTo(204));
        Assert.That(Status(await Marks(Anna).SaveShortcuts(new MarkShortcutsRequest([own with { Name = "" }]))), Is.EqualTo(400));

        MarksResponse marks = Value<MarksResponse>(await Marks(Anna).GetMarks());
        Assert.That(marks.OwnShortcuts.Single().Name, Is.EqualTo("Bolder"));
        Assert.That(marks.Shortcuts, Has.Count.EqualTo(7));
        Assert.That(Value<MarksResponse>(await Marks(Bo).GetMarks()).OwnShortcuts, Is.Empty);
    }

    [Test]
    public async Task Pictures_are_never_in_the_list_and_words_are_camel_case()
    {
        await Marks(Anna).AddMark(Wish() with { Pictures = [new("sketch.png", Png)] });

        string json = JsonSerializer.Serialize(Value<MarksResponse>(await Marks(Anna).GetMarks()), JsonSerializerOptions.Web);

        Assert.That(json, Does.Contain("\"state\":\"ready\"").And.Contain("\"status\":\"waiting\"").And.Contain("\"kind\":\"element\""));
        Assert.That(json, Does.Not.Contain(Convert.ToBase64String(Png)));
    }

    // Setting up.

    [Test]
    public async Task Setup_lists_the_people()
    {
        McpMarkingResponse setup = Value<McpMarkingResponse>(await Setup().GetMarking());

        Assert.That(setup.People.Select(p => p.Name), Is.EqualTo(new[] { "Anna", "Bo" }));
        Assert.That(setup.Rules!.Shortcuts, Has.Count.EqualTo(7));
    }

    [Test]
    public async Task An_admin_switches_a_link_off_and_on_but_makes_none()
    {
        _links.Remove(Bo);

        Assert.That(Status(await Setup().SavePerson(Bo, new MarkingPersonRequest(true))), Is.EqualTo(404));
        Assert.That(Status(await Setup().SavePerson(Anna, new MarkingPersonRequest(false))), Is.EqualTo(204));
        Assert.That(_links.Get(Anna), Is.EqualTo(new MarkingPerson(Anna, AnnasMcp, false)));
        Assert.That(Status(await Setup().SavePerson(Anna, new MarkingPersonRequest(true))), Is.EqualTo(204));
        Assert.That(_links.Get(Anna), Is.EqualTo(new MarkingPerson(Anna, AnnasMcp, true)));
        Assert.That(_links.Get(Bo), Is.Null);
    }

    [Test]
    public async Task Removing_a_link_twice_finds_nothing()
    {
        Assert.That(Status(await Setup().RemovePerson(Anna)), Is.EqualTo(204));
        Assert.That(Status(await Setup().RemovePerson(Anna)), Is.EqualTo(404));
    }

    [Test]
    public async Task Switching_off_or_unlinking_clears_the_persons_marks()
    {
        await Add(Anna);
        await Add(Bo);

        await Setup().SavePerson(Anna, new MarkingPersonRequest(false));
        await Setup().RemovePerson(Bo);

        Assert.That(_queue.GetAll(Anna), Is.Empty);
        Assert.That(_queue.GetAll(Bo), Is.Empty);
    }

    [Test]
    public async Task Switching_on_what_is_on_keeps_the_marks()
    {
        await Add(Anna);

        await Setup().SavePerson(Anna, new MarkingPersonRequest(true));

        Assert.That(_queue.GetAll(Anna), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task The_chat_knows_what_it_is_connected_to()
    {
        Assert.That(Value<MarksResponse>(await Marks(Anna).GetMarks()).Connection?.ApiUserName, Is.EqualTo("Anna's MCP"));

        _links.Remove(Anna);
        Assert.That(Value<MarksResponse>(await Marks(Anna).GetMarks()).Connection, Is.Null);
    }

    [Test]
    public void Rules_are_saved_and_checked()
    {
        Assert.That(Status(Setup().SaveRules(MarkingRules.Starters with { HouseRules = "Our colours." })), Is.EqualTo(204));
        Assert.That(Status(Setup().SaveRules(MarkingRules.Starters with { HouseRules = new string('a', 4001) })), Is.EqualTo(400));
        Assert.That(_rules.Get().HouseRules, Is.EqualTo("Our colours."));
    }

    [Test]
    public async Task A_finished_mark_is_listed_in_the_session()
    {
        Guid id = await Add(Anna, "Make this\n  bolder");
        await Marks(AnnasMcp).TakeNext();
        await Marks(AnnasMcp).Answer(id, new MarkAnswerRequest("working", "Making it bold"));
        Assert.That(_sessions.Changes, Is.Empty);

        await Marks(AnnasMcp).Answer(id, new MarkAnswerRequest("done", "Changed home.cshtml"));

        RewindChange change = _sessions.Changes.Values.Single();
        Assert.That(
            (change.ItemType, change.ItemKey, change.Name, change.What),
            Is.EqualTo((RewindItemType.Mark, id, "Make this bolder", RewindWhat.None)));
        Assert.That(RewindMarkDetail.FromJson(change.Detail), Is.EqualTo(new RewindMarkDetail("/", "Changed home.cshtml")));
    }

    [Test]
    public async Task A_long_wish_is_cut()
    {
        Guid id = await Add(Anna, new string('a', 300));
        await Marks(AnnasMcp).TakeNext();
        await Marks(AnnasMcp).Answer(id, new MarkAnswerRequest("done", "Done"));

        Assert.That(_sessions.Changes.Values.Single().Name, Is.EqualTo(new string('a', 100) + "…"));
    }

    [TestCase("failed")]
    [TestCase("question")]
    public async Task A_mark_that_changed_nothing_is_not_listed(string status)
    {
        Guid id = await Add(Anna);
        await Marks(AnnasMcp).TakeNext();
        await Marks(AnnasMcp).Answer(id, new MarkAnswerRequest(status, "Which one?"));

        Assert.That(_sessions.Changes, Is.Empty);
    }

    private readonly FakeRewindRepository _sessions = new();

    private RewindRecorder Recorder() => new(
        _sessions, new FakeRewindContentAccess(), new FakeRewindScope(),
        new FakeRewindCallerProvider { Caller = new RewindCaller(AnnasMcp, 1, Guid.NewGuid(), "claude-code") },
        Microsoft.Extensions.Options.Options.Create(new RewindOptions()), TimeProvider.System, NullLogger<RewindRecorder>.Instance);

    private McpMarksController Marks(Guid caller) =>
        new(_people, _queue, _rules, new FakeOwners(), _access, new FakeBackOfficeSecurityAccessor(_users.Single(u => u.Key == caller)), Recorder(), _codes, TimeProvider.System)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

    private McpMarkingController Setup() => new(_gate, _people, _queue, _rules, NullLogger<McpMarkingController>.Instance);

    private async Task<Guid> Add(Guid person, string wish = "Make this bolder") =>
        Value<MarkResponse>(await Marks(person).AddMark(Wish() with { Wish = wish })).Id;

    private static MarkRequest Wish(string? url = "/") => new(
        "Make this bolder",
        [new MarkPlaceRequest(1, MarkKind.Element, "Heading", url, Page, "en-US", new MarkBlockRequest(Hero, "hero"))]);

    private static MarkOptionsRequest Options(params string[] names) => new(names
        .Select(name => new MarkOptionRequest(name, Css: "&{font-size:var(--um-size)}", Controls:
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

    private sealed class FakeAccess : IMarkingAccess
    {
        public HashSet<Guid> Closed { get; } = [];

        public Task<bool> MayOpenAsync(ClaimsPrincipal person, Guid documentKey) => Task.FromResult(!Closed.Contains(documentKey));
    }

    private sealed class FakeOwners : IMarkOwnerFinder
    {
        public (Guid DocumentKey, string PropertyAlias)? Find(Guid blockKey, Guid pageKey) =>
            blockKey == Hero ? (pageKey, "main") : null;
    }
}

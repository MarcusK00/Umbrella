using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Web.Common.Authorization;
using Umbraco.Mcp.Api;
using Umbraco.Mcp.ApiUser;
using Umbraco.Mcp.Detection.Detectors;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public class McpSessionsControllerTests
{
    private const RewindItemType Document = RewindItemType.Document;
    private const string Secret = "the-snapshot-only-value";

    private static readonly DateTime Start = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);
    private const int ClaudeId = 42;

    private static readonly McpApiUserInfo Claude =
        new(Guid.NewGuid(), "Claude", UserState.Active, ["claude-mcp"], Id: ClaudeId);

    private sealed class FakeUndo : IRewindUndoService
    {
        public IReadOnlyList<RewindStatus>? Statuses { get; set; }

        public RewindUndoResult? Result { get; set; }

        public List<(Guid Session, IReadOnlyCollection<Guid>? ChangeIds, bool Force, ClaimsPrincipal Principal, IUser Admin)>
            Undos { get; } = [];

        public List<string?> StateHashes { get; } = [];

        public Task<IReadOnlyList<RewindStatus>?> GetStatusAsync(Guid sessionId) => Task.FromResult(Statuses);

        public Task<RewindUndoResult?> UndoAsync(
            ClaimsPrincipal principal,
            IUser admin,
            Guid sessionId,
            IReadOnlyCollection<Guid>? changeIds,
            bool force,
            string? stateHash = null)
        {
            StateHashes.Add(stateHash);
            Undos.Add((sessionId, changeIds, force, principal, admin));
            return Task.FromResult(Result);
        }
    }

    private FakeRewindRepository _repository = null!;
    private FakeRewindContentAccess _content = null!;
    private FakeRewindPermissions _permissions = null!;
    private FakeUndo _undo = null!;
    private RewindOptions _options = null!;
    private Guid _session;

    [SetUp]
    public void SetUp()
    {
        _repository = new FakeRewindRepository();
        _content = new FakeRewindContentAccess();
        _permissions = new FakeRewindPermissions();
        _undo = new FakeUndo { Statuses = [], Result = new RewindUndoResult([], [], []) };
        _options = new RewindOptions();
        _session = Session(Claude.Key, Start);
    }

    private static IUser User(UserKind kind = UserKind.Default) => Stub.Create<IUser>(new Dictionary<string, object?>
    {
        [nameof(IUser.Key)] = Guid.NewGuid(),
        [nameof(IUser.Kind)] = kind,
        [nameof(IUser.Name)] = "Admin",
    });

    private McpSessionsController Controller(IUser? user)
    {
        var controller = new McpSessionsController(
            _repository,
            _undo,
            new RewindComparer(_content, _permissions, new FakeRewindNames(), NullLogger<RewindComparer>.Instance),
            new FakeApiUserDirectory(Claude),
            new FakeBackOfficeSecurityAccessor(user),
            _permissions,
            Options.Create(_options),
            [new FormsDetector(new FakeAssemblies(), new FakeApis())])
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        return controller;
    }

    private McpSessionsController Controller() => Controller(User());

    private Guid Session(Guid userKey, DateTime last, bool incomplete = false)
    {
        var id = Guid.NewGuid();
        _repository.Sessions[id] = new RewindSession(
            id, userKey, Guid.NewGuid(), "claude-code", last.AddMinutes(-5), last, Closed: false, incomplete);
        return id;
    }

    private static RewindState State(string title) =>
        new(
            "Page",
            new Dictionary<string, string>(),
            false,
            null,
            new Dictionary<string, string>(),
            false,
            null,
            null,
            false,
            [new RewindValue("title", null, null, "string", title, null)]);

    private RewindChange Change(
        RewindItemType type = Document,
        string? snapshot = null,
        RewindWhat what = RewindWhat.Edited,
        Guid? session = null,
        DateTime? undoneAt = null)
    {
        var change = new RewindChange(
            Guid.NewGuid(), session ?? _session, type, Guid.NewGuid(), "Page", what, null, snapshot, false, "print",
            Start, Start.AddMinutes(1), undoneAt, undoneAt is null ? null : "Admin");
        _repository.Changes[change.Id] = change;
        return change;
    }

    private void Stored(string name, RewindWhat what, Guid? session = null, bool undone = false, int minute = 1)
    {
        RewindChange change = Change(what: what, session: session, undoneAt: undone ? Start : null);
        _repository.Changes[change.Id] = change with { Name = name, LastAt = Start.AddMinutes(minute) };
    }

    private void Named(string name, int minute, Guid? session = null)
    {
        RewindChange change = Change(session: session);
        _repository.Changes[change.Id] = change with { Name = name, FirstAt = Start.AddMinutes(minute) };
    }

    // An edited page: the snapshot has the old title, the item the new one.
    private RewindChange Edited(string from = Secret, string to = "new")
    {
        RewindChange change = Change(snapshot: State(from).ToJson());
        _content.Items[(Document, change.ItemKey)] = new RewindCurrent(State(to), "Page now", 1, "Claude", 1);
        return change;
    }

    private static int? Status(IActionResult result) => (result as IStatusCodeActionResult)?.StatusCode;

    private static T Value<T>(IActionResult result) => (T)((OkObjectResult)result).Value!;

    private async Task<McpSessionList> List(
        int skip = 0, int take = 20, Guid? userKey = null, string? search = null, string? kind = null, string? status = null) =>
        Value<McpSessionList>(await Controller().GetSessions(skip, take, userKey, search, kind: kind, status: status));

    private async Task<IActionResult[]> All(McpSessionsController controller, Guid session, Guid change) =>
    [
        await controller.GetSessions(),
        await controller.GetSummary(),
        await controller.GetSession(session),
        await controller.Compare(session, change),
        await controller.Undo(session, new McpUndoRequest()),
    ];

    [Test]
    public void Controller_requires_back_office_access_and_settings_for_every_endpoint()
    {
        Assert.That(
            typeof(McpSessionsController).GetCustomAttribute<AuthorizeAttribute>(inherit: false)!.Policy,
            Is.EqualTo(AuthorizationPolicies.BackOfficeAccess));
        MethodInfo[] actions = typeof(McpSessionsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        Assert.That(actions, Has.Length.EqualTo(5));
        Assert.That(
            actions.Select(action => action.GetCustomAttribute<AuthorizeAttribute>()?.Policy),
            Is.All.EqualTo(AuthorizationPolicies.SectionAccessSettings));
    }

    [Test]
    public async Task An_API_user_gets_403_on_every_endpoint()
    {
        RewindChange change = Edited();

        IActionResult[] results = await All(Controller(User(UserKind.Api)), _session, change.Id);

        Assert.That(results.Select(Status), Is.All.EqualTo(403));
        Assert.That(_content.Reads, Is.Zero);
    }

    [Test]
    public async Task Without_a_current_user_every_endpoint_gives_403()
    {
        RewindChange change = Edited();

        IActionResult[] results = await All(Controller(null), _session, change.Id);

        Assert.That(results.Select(Status), Is.All.EqualTo(403));
    }

    [Test]
    public async Task Undo_is_refused_for_an_API_user()
    {
        IActionResult result = await Controller(User(UserKind.Api)).Undo(_session, new McpUndoRequest());

        Assert.That(Status(result), Is.EqualTo(403));
        Assert.That(_undo.Undos, Is.Empty);
    }

    [Test]
    public async Task Not_ready_returns_an_empty_list_with_ready_false()
    {
        _repository.IsReady = false;

        McpSessionList list = await List();

        Assert.That((list.Ready, list.Enabled, list.RetentionDays, list.Total), Is.EqualTo((false, true, 14, 0)));
        Assert.That(list.Items, Is.Empty);
    }

    [Test]
    public async Task Not_ready_gives_404_on_the_other_endpoints()
    {
        RewindChange change = Edited();
        _repository.IsReady = false;
        _undo.Statuses = null;
        _undo.Result = null;

        IActionResult[] results = await All(Controller(), _session, change.Id);

        Assert.That(results.Skip(2).Select(Status), Is.All.EqualTo(404));
    }

    [Test]
    public async Task The_list_gives_each_session_with_its_user_and_number_of_changes()
    {
        Change();
        Change();

        McpSessionList list = await List();

        McpSessionSummary item = list.Items.Single();
        Assert.That((list.Ready, list.Enabled, list.RetentionDays, list.Total), Is.EqualTo((true, true, 14, 1)));
        Assert.That(
            (item.Id, item.UserKey, item.UserName, item.ClientName, item.Changes, item.Incomplete),
            Is.EqualTo((_session, Claude.Key, "Claude", "claude-code", 2, false)));
        Assert.That((item.FirstChange, item.LastChange), Is.EqualTo((Start.AddMinutes(-5), Start)));
        Assert.That(item.LastChange.Kind, Is.EqualTo(DateTimeKind.Utc));
    }

    [Test]
    public async Task The_list_names_up_to_three_items_first_changed_first_and_counts_them_all()
    {
        // Stored in another order than they were changed in.
        Named("Autumn campaign", minute: 3);
        Named("Winter opening hours", minute: 0);
        Named("", minute: 1);
        Named("Gift card offer", minute: 2);
        Named("Open day", minute: 4);

        McpSessionSummary item = (await List()).Items.Single();

        Assert.That(item.Names, Is.EqualTo(new[] { "Winter opening hours", "Gift card offer", "Autumn campaign" }));
        Assert.That((item.Items, item.Changes), Is.EqualTo((5, 5)));
        Assert.That(_repository.ChangeLists, Is.Zero, "the names come with the page, not one query per session");
    }

    [Test]
    public async Task A_session_without_any_name_lists_no_names()
    {
        Named("", minute: 0);
        Named("  ", minute: 1);

        McpSessionSummary item = (await List()).Items.Single();

        Assert.That(item.Names, Is.Empty);
        Assert.That(item.Items, Is.EqualTo(2));
    }

    [Test]
    public async Task Each_session_on_a_page_gets_its_own_names()
    {
        Guid later = Session(Claude.Key, Start.AddHours(1));
        Named("Old page", minute: 0);
        Named("New page", minute: 0, session: later);

        McpSessionList list = await List();

        Assert.That(
            list.Items.Select(item => string.Join(",", item.Names)),
            Is.EqualTo(new[] { "New page", "Old page" }));
    }

    [Test]
    public async Task The_query_becomes_the_filter_with_times_in_UTC()
    {
        await Controller().GetSessions(
            userKey: Claude.Key,
            search: "  Home ",
            kind: "moved",
            status: "partlyUndone",
            from: new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.FromHours(1)),
            to: new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.FromHours(1)));

        Assert.That(
            _repository.Filter,
            Is.EqualTo(new RewindSessionFilter(
                Claude.Key,
                "Home",
                RewindKind.Moved,
                RewindUndoState.PartlyUndone,
                new DateTime(2026, 12, 22, 23, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 12, 23, 23, 0, 0, DateTimeKind.Utc))));
        Assert.That(_repository.Filter!.From!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
    }

    [Test]
    public async Task Blank_search_and_status_all_filter_nothing()
    {
        await Controller().GetSessions(search: "  ", status: "all");

        Assert.That(_repository.Filter, Is.EqualTo(new RewindSessionFilter()));
    }

    [TestCase("removed", null)]
    [TestCase("3", null)]
    [TestCase(null, "gone")]
    [TestCase(null, "1")]
    public async Task An_unknown_kind_or_status_is_refused(string? kind, string? status)
    {
        Assert.That(Status(await Controller().GetSessions(kind: kind, status: status)), Is.EqualTo(400));
        Assert.That(_repository.Filter, Is.Null);
    }

    [Test]
    public async Task A_search_longer_than_100_characters_is_refused()
    {
        Assert.That(Status(await Controller().GetSessions(search: new string('a', 101))), Is.EqualTo(400));
        Assert.That(Status(await Controller().GetSessions(search: new string('a', 100))), Is.EqualTo(200));
    }

    [Test]
    public async Task One_change_has_to_match_all_the_change_filters_at_once()
    {
        // Created, but not called Home; called Home, but only edited.
        Guid apart = Session(Claude.Key, Start.AddHours(1));
        Stored("News", RewindWhat.Created, session: apart);
        Stored("Home", RewindWhat.Edited, session: apart);
        Stored("Home page", RewindWhat.Created | RewindWhat.Published);

        Assert.That((await List(search: "home", kind: "created")).Items.Select(item => item.Id), Is.EqualTo(new[] { _session }));
        Assert.That((await List(search: "home")).Total, Is.EqualTo(2));
    }

    [Test]
    public async Task Filters_combine_and_the_total_and_the_pages_are_of_the_matches()
    {
        for (var i = 1; i <= 5; i++)
        {
            Stored($"Page {i}", RewindWhat.Trashed, session: Session(Claude.Key, Start.AddMinutes(i)), undone: i <= 3);
        }

        Stored("Page 6", RewindWhat.Trashed, session: Session(Guid.NewGuid(), Start.AddMinutes(6)), undone: true);

        McpSessionList list = await List(skip: 2, take: 2, userKey: Claude.Key, kind: "moved", status: "undone");

        Assert.That(list.Total, Is.EqualTo(3));
        Assert.That(list.Items.Select(item => item.Names.Single()), Is.EqualTo(new[] { "Page 1" }));
    }

    [Test]
    public async Task Somebody_elses_API_user_is_not_in_a_filtered_list()
    {
        Stored("Mine", RewindWhat.Edited);
        Stored("Theirs", RewindWhat.Edited, session: Session(Guid.NewGuid(), Start.AddHours(1)));

        McpSessionList list = await List(userKey: Claude.Key, kind: "edited");

        Assert.That((list.Total, list.Items.Single().Names.Single()), Is.EqualTo((1, "Mine")));
    }

    [Test]
    public async Task A_row_counts_its_changes_by_kind_and_how_many_are_undone()
    {
        Stored("A", RewindWhat.Created | RewindWhat.Published);
        Stored("B", RewindWhat.Edited, undone: true);
        Stored("C", RewindWhat.Moved);

        McpSessionSummary item = (await List()).Items.Single();

        Assert.That((item.Kinds, item.Undone), Is.EqualTo((new RewindKinds(1, 1, 1, 1), 1)));
    }

    [Test]
    public async Task The_summary_sums_up_what_is_stored()
    {
        Stored("A", RewindWhat.Created | RewindWhat.Published, minute: 1);
        Stored("B", RewindWhat.Trashed, minute: 61);
        var gone = Guid.NewGuid();
        Guid other = Session(gone, Start.AddHours(3));
        Stored("C", RewindWhat.Edited, session: other, minute: 62);

        McpSessionActivity summary = Value<McpSessionActivity>(await Controller().GetSummary());

        Assert.That((summary.Ready, summary.Enabled, summary.RetentionDays), Is.EqualTo((true, true, 14)));
        Assert.That((summary.Sessions, summary.Changes), Is.EqualTo((2, 3)));
        Assert.That(summary.Kinds, Is.EqualTo(new RewindKinds(1, 1, 1, 1)));
        Assert.That(
            summary.Users,
            Is.EqualTo(new[] { new McpSessionUser(Claude.Key, "Claude"), new McpSessionUser(gone, "Deleted user") }));
        Assert.That(summary.Latest, Is.EqualTo(new McpLatestSession("Deleted user", "claude-code", Start.AddHours(3))));
        Assert.That(summary.Hours.Select(hour => (hour.Hour, hour.Changes, hour.Sessions.Count)), Is.EqualTo(new[]
        {
            (Start, 1, 1),
            (Start.AddHours(1), 2, 2),
        }));
        Assert.That(JsonSerializer.Serialize(summary), Does.Not.Contain("\"A\""));
    }

    [Test]
    public async Task The_summary_lists_an_API_user_without_sessions()
    {
        _repository.Sessions.Clear();

        McpSessionActivity summary = Value<McpSessionActivity>(await Controller().GetSummary());

        Assert.That(summary.Users, Is.EqualTo(new[] { new McpSessionUser(Claude.Key, "Claude") }));
    }

    [Test]
    public async Task The_summary_is_empty_while_the_tables_are_not_there()
    {
        Stored("A", RewindWhat.Edited);
        _repository.IsReady = false;

        McpSessionActivity summary = Value<McpSessionActivity>(await Controller().GetSummary());

        Assert.That((summary.Ready, summary.Sessions, summary.Changes, summary.Latest), Is.EqualTo((false, 0, 0, (McpLatestSession?)null)));
    }

    [Test]
    public async Task An_API_user_cannot_read_the_summary()
    {
        Assert.That(Status(await Controller(User(UserKind.Api)).GetSummary()), Is.EqualTo(403));
    }

    [Test]
    public async Task A_deleted_API_users_name_is_Deleted_user()
    {
        Session(Guid.NewGuid(), Start.AddHours(1));

        McpSessionList list = await List();

        Assert.That(list.Items.Select(item => item.UserName), Is.EqualTo(new[] { "Deleted user", "Claude" }));
    }

    [TestCase(0, 1)]
    [TestCase(-3, 1)]
    [TestCase(1000, 100)]
    [TestCase(7, 7)]
    public async Task Take_is_brought_into_1_to_100(int take, int expected)
    {
        for (var i = 1; i <= 110; i++)
        {
            Session(Claude.Key, Start.AddSeconds(i));
        }

        Assert.That((await List(take: take)).Items, Has.Count.EqualTo(expected));
    }

    [Test]
    public async Task A_negative_skip_starts_at_the_newest_and_the_user_filter_is_passed_on()
    {
        var other = Guid.NewGuid();
        Guid newest = Session(other, Start.AddHours(1));

        Assert.That((await List(skip: -5)).Items.First().Id, Is.EqualTo(newest));
        McpSessionList filtered = await List(userKey: other);
        Assert.That((filtered.Total, filtered.Items.Single().Id), Is.EqualTo((1, newest)));
    }

    [Test]
    public async Task With_recording_off_sessions_are_still_listed()
    {
        _options.Enabled = false;
        _options.RetentionDays = 30;

        McpSessionList list = await List();

        Assert.That((list.Ready, list.Enabled, list.RetentionDays, list.Total), Is.EqualTo((true, false, 30, 1)));
    }

    [Test]
    public async Task An_unknown_session_gives_404()
    {
        _undo.Statuses = null;

        Assert.That(Status(await Controller().GetSession(Guid.NewGuid())), Is.EqualTo(404));
    }

    [Test]
    public async Task Session_details_say_what_each_change_did_and_what_stands_in_the_way()
    {
        RewindChange change = Change(what: RewindWhat.Created | RewindWhat.Published);
        _undo.Statuses = [new RewindStatus(change, RewindBlock.EditedSince, "Anna", RewindLive.GoesOffline)];

        McpSessionDetails details = Value<McpSessionDetails>(await Controller().GetSession(_session));

        Assert.That((details.Id, details.UserName, details.Incomplete), Is.EqualTo((_session, "Claude", false)));
        McpSessionChange item = details.Changes.Single();
        Assert.That(
            (item.Id, item.ItemType, item.ItemKey, item.Name),
            Is.EqualTo((change.Id, "document", change.ItemKey, "Page")));
        Assert.That(item.What, Is.EqualTo(new[] { "created", "published" }));
        Assert.That(
            (item.At, item.Block, item.CanForce, item.By, item.ByIsSession),
            Is.EqualTo((Start.AddMinutes(1), "editedSince", true, "Anna", false)));
        Assert.That(item.Live, Is.EqualTo(new[] { "goesOffline" }));
        Assert.That((item.UndoneAt, item.UndoneBy, item.Error), Is.EqualTo(((DateTime?)null, (string?)null, (string?)null)));
    }

    [Test]
    public async Task Session_details_name_the_item_type_block_and_live_in_camel_case()
    {
        RewindChange change = Change(RewindItemType.DictionaryItem, undoneAt: Start.AddHours(1));
        _undo.Statuses =
        [
            new RewindStatus(change, RewindBlock.HoldsOthersItems, null, RewindLive.None, "The item could not be read."),
        ];

        McpSessionChange item = Value<McpSessionDetails>(await Controller().GetSession(_session)).Changes.Single();

        Assert.That(
            (item.ItemType, item.Block, item.CanForce),
            Is.EqualTo(("dictionaryItem", "holdsOthersItems", false)));
        Assert.That(item.Live, Is.Empty);
        Assert.That(
            (item.UndoneAt, item.UndoneBy, item.Error),
            Is.EqualTo(((DateTime?)Start.AddHours(1), "Admin", "The item could not be read.")));
    }

    // The writer's id decides where the status has one; only a name is stored for who edited in between.
    [TestCase(RewindBlock.EditedSince, "Claude", ClaudeId, true)]
    [TestCase(RewindBlock.EditedSince, "Claude", 7, false)]
    [TestCase(RewindBlock.EditedSince, "Claude renamed", ClaudeId, true)]
    [TestCase(RewindBlock.HoldsOthersItems, "Claude", ClaudeId, true)]
    [TestCase(RewindBlock.HoldsOthersItems, "Claude", 7, false)]
    [TestCase(RewindBlock.HoldsOthersItems, "Claude", null, true)]
    [TestCase(RewindBlock.HoldsOthersItems, "Anna", null, false)]
    [TestCase(RewindBlock.EditedInBetween, "Claude", null, true)]
    [TestCase(RewindBlock.EditedInBetween, "Anna", null, false)]
    [TestCase(RewindBlock.AlreadyUndone, "Claude", null, false)]
    [TestCase(RewindBlock.None, null, null, false)]
    public async Task Session_details_mark_a_by_that_is_the_sessions_own_API_user(
        RewindBlock block,
        string? by,
        int? byUserId,
        bool expected)
    {
        _undo.Statuses = [new RewindStatus(Change(), block, by, RewindLive.None, ByUserId: byUserId)];

        McpSessionDetails details = Value<McpSessionDetails>(await Controller().GetSession(_session));

        Assert.That(details.Changes.Single().ByIsSession, Is.EqualTo(expected));
    }

    [Test]
    public async Task Compare_asks_for_the_one_change()
    {
        RewindChange change = Edited();

        Assert.That(Status(await Controller().Compare(_session, change.Id)), Is.EqualTo(200));
        Assert.That(_repository.ChangeLists, Is.Zero);
    }

    [Test]
    public async Task Session_details_never_contain_a_snapshot()
    {
        RewindChange change = Edited();
        _undo.Statuses = [new RewindStatus(change, RewindBlock.None, null, RewindLive.None)];

        var list = JsonSerializer.Serialize(await List());
        var details = JsonSerializer.Serialize(Value<McpSessionDetails>(await Controller().GetSession(_session)));

        Assert.That(change.Snapshot, Does.Contain(Secret));
        Assert.That(list + details, Does.Not.Contain(Secret).And.Not.Contain("print"));
    }

    [Test]
    public async Task Compare_gives_only_the_changed_fields()
    {
        RewindChange change = Edited("old", "new");

        McpComparison comparison = Value<McpComparison>(await Controller().Compare(_session, change.Id));

        Assert.That(comparison.Name, Is.EqualTo("Page now"));
        Assert.That(
            comparison.Differences,
            Is.EqualTo(new[] { new RewindDifference("draft", "title", true, null, null, "old", "new", false) }));
    }

    [Test]
    public async Task Compare_without_permission_gives_403_and_nothing_about_the_item()
    {
        RewindChange change = Edited();
        _permissions.Unreadable.Add(change.ItemKey);

        IActionResult result = await Controller().Compare(_session, change.Id);

        Assert.That(result, Is.InstanceOf<StatusCodeResult>());
        Assert.That(Status(result), Is.EqualTo(403));
    }

    [Test]
    public async Task Compare_asks_for_permission_before_it_reads_the_snapshot()
    {
        RewindChange change = Change(snapshot: "not json");
        _content.Items[(Document, change.ItemKey)] = new RewindCurrent(State("new"), "Page", 1, "Claude", 1);

        Assert.That(Status(await Controller().Compare(_session, change.Id)), Is.EqualTo(404));
        _permissions.Unreadable.Add(change.ItemKey);
        Assert.That(Status(await Controller().Compare(_session, change.Id)), Is.EqualTo(403));
    }

    [Test]
    public async Task Compare_gives_404_for_what_is_not_there()
    {
        RewindChange noSnapshot = Change(what: RewindWhat.Created);
        _content.Items[(Document, noSnapshot.ItemKey)] = new RewindCurrent(State("new"), "Page", 1, "Claude", 1);
        RewindChange gone = Change(snapshot: State("old").ToJson());
        RewindChange unreadable = Edited();
        _content.Unreadable.Add(unreadable.ItemKey);
        RewindChange listedOnly = Change(RewindItemType.DataType);
        Guid other = Session(Claude.Key, Start);
        McpSessionsController controller = Controller();

        Assert.Multiple(async () =>
        {
            Assert.That(Status(await controller.Compare(Guid.NewGuid(), noSnapshot.Id)), Is.EqualTo(404), "session");
            Assert.That(Status(await controller.Compare(_session, Guid.NewGuid())), Is.EqualTo(404), "change");
            Assert.That(Status(await controller.Compare(other, noSnapshot.Id)), Is.EqualTo(404), "another session's");
            Assert.That(Status(await controller.Compare(_session, noSnapshot.Id)), Is.EqualTo(404), "no snapshot");
            Assert.That(Status(await controller.Compare(_session, gone.Id)), Is.EqualTo(404), "gone");
            Assert.That(Status(await controller.Compare(_session, unreadable.Id)), Is.EqualTo(404), "unreadable");
            Assert.That(Status(await controller.Compare(_session, listedOnly.Id)), Is.EqualTo(404), "listed only");
        });
    }

    [Test]
    public async Task Session_details_pass_on_the_hash_of_a_forceable_change()
    {
        _undo.Statuses = [new RewindStatus(Change(), RewindBlock.EditedSince, "Anna", RewindLive.None, StateHash: "AB12")];

        McpSessionDetails details = Value<McpSessionDetails>(await Controller().GetSession(_session));

        Assert.That(details.Changes.Single().StateHash, Is.EqualTo("AB12"));
    }

    [Test]
    public async Task The_hash_sent_with_a_forced_undo_reaches_the_service()
    {
        await Controller().Undo(_session, new McpUndoRequest([Guid.NewGuid()], Force: true, StateHash: "AB12"));

        Assert.That(_undo.StateHashes.Single(), Is.EqualTo("AB12"));
    }

    // The same rule as in the details, so a result never shows the API user as a person.
    [TestCase(RewindBlock.EditedSince, "Claude", ClaudeId, true)]
    [TestCase(RewindBlock.EditedSince, "Claude", 7, false)]
    [TestCase(RewindBlock.EditedInBetween, "Claude", null, true)]
    [TestCase(RewindBlock.EditedInBetween, "Anna", null, false)]
    [TestCase(RewindBlock.AlreadyUndone, "Claude", null, false)]
    public async Task An_undo_outcome_marks_a_by_that_is_the_sessions_own_API_user(
        RewindBlock block,
        string by,
        int? byUserId,
        bool expected)
    {
        _undo.Result = new RewindUndoResult(
            [], [new RewindOutcome(Guid.NewGuid(), "Home", block, by, null, [], byUserId)], []);

        McpUndoResult body = Value<McpUndoResult>(await Controller().Undo(_session, new McpUndoRequest()));

        Assert.That(body.Skipped.Single().ByIsSession, Is.EqualTo(expected));
    }

    [Test]
    public async Task Everything_an_undo_does_to_the_site_is_listed()
    {
        _undo.Statuses =
        [
            new RewindStatus(
                Change(), RewindBlock.None, null,
                RewindLive.GoesLive | RewindLive.GoesOffline | RewindLive.ChangesPublished),
        ];

        McpSessionDetails details = Value<McpSessionDetails>(await Controller().GetSession(_session));

        Assert.That(details.Changes.Single().Live, Is.EqualTo(new[] { "goesLive", "goesOffline", "changesPublished" }));
    }

    [TestCase("Claude", ClaudeId, true)]
    [TestCase("Claude", 7, false)]
    [TestCase("Bob", 7, false)]
    [TestCase(null, null, false)]
    public async Task The_later_writer_is_passed_on_and_marked_when_it_is_the_sessions_own_API_user(
        string? laterBy,
        int? laterByUserId,
        bool isSession)
    {
        _undo.Statuses =
        [
            new RewindStatus(
                Change(), RewindBlock.EditedInBetween, "Anna", RewindLive.None,
                LaterBy: laterBy, LaterByUserId: laterByUserId),
        ];
        _undo.Result = new RewindUndoResult(
            [],
            [
                new RewindOutcome(
                    Guid.NewGuid(), "Home", RewindBlock.EditedInBetween, "Anna", null, [],
                    LaterBy: laterBy, LaterByUserId: laterByUserId),
            ],
            []);

        McpSessionChange change = Value<McpSessionDetails>(await Controller().GetSession(_session)).Changes.Single();
        McpUndoOutcome outcome =
            Value<McpUndoResult>(await Controller().Undo(_session, new McpUndoRequest())).Skipped.Single();

        Assert.Multiple(() =>
        {
            Assert.That((change.LaterBy, change.LaterByIsSession), Is.EqualTo((laterBy, isSession)));
            Assert.That((outcome.LaterBy, outcome.LaterByIsSession), Is.EqualTo((laterBy, isSession)));
        });
    }

    // The hash is made of the item's content, so somebody who may not read that could test guesses against it.
    [Test]
    public async Task The_hash_is_only_given_to_somebody_who_may_read_the_item()
    {
        RewindChange readable = Change();
        RewindChange hidden = Change();
        RewindChange untouched = Change();
        _permissions.Unreadable.Add(hidden.ItemKey);
        _undo.Statuses =
        [
            new RewindStatus(readable, RewindBlock.EditedSince, "Anna", RewindLive.None, StateHash: "AB12"),
            new RewindStatus(hidden, RewindBlock.EditedSince, "Anna", RewindLive.None, StateHash: "CD34"),
            new RewindStatus(untouched, RewindBlock.None, null, RewindLive.None),
        ];

        McpSessionDetails details = Value<McpSessionDetails>(await Controller().GetSession(_session));

        Assert.That(details.Changes.Select(change => change.StateHash), Is.EqualTo(new[] { "AB12", null, null }));
        // Only a change that has a hash costs a permission check.
        Assert.That(_permissions.ReadAsked, Is.EqualTo(new[] { readable.ItemKey, hidden.ItemKey }));
    }

    [TestCase(0)]
    [TestCase(2)]
    [TestCase(-1)]
    public async Task Force_without_exactly_one_change_id_gives_400(int ids)
    {
        Guid[]? changeIds = ids < 0 ? null : Enumerable.Range(0, ids).Select(_ => Guid.NewGuid()).ToArray();

        IActionResult result = await Controller().Undo(_session, new McpUndoRequest(changeIds, Force: true));

        Assert.That(Status(result), Is.EqualTo(400));
        Assert.That(_undo.Undos, Is.Empty);
    }

    [Test]
    public async Task Undo_runs_as_the_signed_in_user_and_gives_the_result()
    {
        var change = Guid.NewGuid();
        _undo.Result = new RewindUndoResult(
            [new RewindOutcome(change, "Home", RewindBlock.None, null, null, ["gone"])],
            [new RewindOutcome(change, "About", RewindBlock.EditedInBetween, "Anna", null, [])],
            [new RewindOutcome(change, "News", RewindBlock.None, null, "Publishing was refused", [])]);
        IUser admin = User();
        McpSessionsController controller = Controller(admin);

        IActionResult result = await controller.Undo(_session, new McpUndoRequest([change], Force: true));

        var call = _undo.Undos.Single();
        Assert.That((call.Session, call.ChangeIds!.Single(), call.Force), Is.EqualTo((_session, change, true)));
        Assert.That(call.Admin, Is.SameAs(admin));
        Assert.That(call.Principal, Is.SameAs(controller.User));
        McpUndoResult body = Value<McpUndoResult>(result);
        Assert.That((body.Undone.Single().Name, body.Undone.Single().Block), Is.EqualTo(("Home", "none")));
        Assert.That(body.Undone.Single().SkippedProperties, Is.EqualTo(new[] { "gone" }));
        Assert.That(
            (body.Skipped.Single().Block, body.Skipped.Single().By),
            Is.EqualTo(("editedInBetween", "Anna")));
        Assert.That(body.Failed.Single().Error, Is.EqualTo("Publishing was refused"));
    }

    [Test]
    public async Task Undoing_the_whole_session_passes_no_change_ids()
    {
        await Controller().Undo(_session, new McpUndoRequest());

        Assert.That((_undo.Undos.Single().ChangeIds, _undo.Undos.Single().Force), Is.EqualTo(((IReadOnlyCollection<Guid>?)null, false)));
    }

    [Test]
    public async Task Undoing_an_unknown_session_gives_404()
    {
        _undo.Result = null;

        Assert.That(Status(await Controller().Undo(Guid.NewGuid(), new McpUndoRequest())), Is.EqualTo(404));
    }

    [Test]
    public async Task A_tool_change_says_the_product_and_the_tools_and_a_mark_the_page_and_the_answer()
    {
        RewindChange tool = Change(RewindItemType.Tool) with { Detail = new RewindToolDetail("forms", ["create-form", "move-form"]).ToJson() };
        RewindChange gone = Change(RewindItemType.Tool) with { Detail = new RewindToolDetail("shop", ["x"]).ToJson() };
        RewindChange mark = Change(RewindItemType.Mark) with { Detail = new RewindMarkDetail("/about", "Made it bold").ToJson() };
        _undo.Statuses = new[] { tool, gone, mark }
            .Select(change => new RewindStatus(change, RewindBlock.NotSupported, null, RewindLive.None)).ToList();

        var details = (McpSessionDetails)((OkObjectResult)await Controller().GetSession(_session)).Value!;

        Assert.That((details.Changes[0].ItemType, details.Changes[0].Product), Is.EqualTo(("tool", "Umbraco Forms")));
        Assert.That(details.Changes[0].Tools, Is.EqualTo(new[] { "create-form", "move-form" }));
        Assert.That(details.Changes[1].Product, Is.EqualTo("shop"));
        Assert.That((details.Changes[2].ItemType, details.Changes[2].Page, details.Changes[2].Answer), Is.EqualTo(("mark", "/about", "Made it bold")));
    }
}

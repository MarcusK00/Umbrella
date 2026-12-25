using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

/// <summary>An exception's message can quote content, so none of it goes into an answer or into Rewind's log lines.</summary>
public class RewindLoggingTests
{
    private const RewindItemType Document = RewindItemType.Document;
    private const string Marker = "SECRET-VALUE-9f2c";

    private FakeRewindRepository _repository = null!;
    private FakeRewindContentAccess _content = null!;
    private FakeClock _clock = null!;
    private Guid _session;
    private RewindChange _change = null!;

    private static Exception Quoting() =>
        new InvalidOperationException($"Truncated value: '{Marker}'.", new FormatException($"'{Marker}' is not a number."));

    [SetUp]
    public void SetUp()
    {
        _repository = new FakeRewindRepository();
        _content = new FakeRewindContentAccess();
        _clock = new FakeClock();
        DateTime now = _clock.Now.UtcDateTime;
        _session = Guid.NewGuid();
        _repository.Sessions[_session] =
            new RewindSession(_session, Guid.NewGuid(), null, null, now, now, Closed: false, Incomplete: false);
        var key = Guid.NewGuid();
        _content.Items[(Document, key)] = new RewindCurrent(State("new"), "Page", 1, "Claude", 1);
        _change = new RewindChange(
            Guid.NewGuid(), _session, Document, key, "Page", RewindWhat.Edited, null, State("old").ToJson(), false,
            State("new").Fingerprint(), now, now, null, null);
        _repository.Changes[_change.Id] = _change;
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

    // As Microsoft.Data.SqlClient's, which the add-on doesn't reference: the number says what went wrong.
    private sealed class SqlException(int number) : Exception($"'{Marker}'")
    {
        public int Number { get; } = number;
    }

    [Test]
    public void A_database_error_is_told_apart_by_its_number_and_result()
    {
        var text = RewindLog.Describe(new InvalidOperationException(Marker, new SqlException(1205)));

        Assert.That(
            text,
            Does.Contain("SqlException (HResult 0x80131500, number 1205)")
                .And.Contain("System.InvalidOperationException (HResult 0x80131509)")
                .And.Not.Contain(Marker));
    }

    private RewindRecorder Recorder(CapturingLogger<RewindRecorder> log, FakeRewindScope? scope = null) =>
        new(
            _repository,
            _content,
            scope ?? new FakeRewindScope(),
            new FakeRewindCallerProvider { Caller = new RewindCaller(Guid.NewGuid(), 1, Guid.NewGuid(), null) },
            Options.Create(new RewindOptions()),
            _clock,
            log);

    private RewindUndoService Service(CapturingLogger<RewindUndoService> log) => new(
        _repository,
        _content,
        new FakeRewindPermissions(),
        Recorder(new CapturingLogger<RewindRecorder>()),
        log);

    private static IUser Admin() => Stub.Create<IUser>(new Dictionary<string, object?> { ["Name"] = "Admin" });

    private static void AssertHidden(string answer, string log)
    {
        Assert.That(answer + log, Does.Not.Contain(Marker));
        // Still enough to find the failure by.
        Assert.That(log, Does.Contain("System.InvalidOperationException").And.Contain("System.FormatException"));
        Assert.That(log, Does.Contain("   at "));
    }

    [Test]
    public void A_description_names_every_exception_type_and_where_it_was_thrown_but_no_message()
    {
        Exception caught;
        try
        {
            try
            {
                throw new FormatException(Marker);
            }
            catch (Exception inner)
            {
                throw new AggregateException(Marker, inner, new ArgumentException(Marker));
            }
        }
        catch (Exception ex)
        {
            caught = ex;
        }

        var text = RewindLog.Describe(caught);

        Assert.That(text, Does.Not.Contain(Marker));
        Assert.That(
            text,
            Does.Contain("System.AggregateException")
                .And.Contain("System.FormatException")
                .And.Contain("System.ArgumentException")
                .And.Contain(nameof(A_description_names_every_exception_type_and_where_it_was_thrown_but_no_message)));
    }

    [Test]
    public async Task A_read_that_fails_shows_no_message()
    {
        var log = new CapturingLogger<RewindUndoService>();
        RewindUndoService service = Service(log);
        _content.Throws = Quoting();

        var statuses = await service.GetStatusAsync(_session);
        var result = await service.UndoAsync(new ClaimsPrincipal(), Admin(), _session, null, false);

        Assert.That(statuses!.Single().Error, Is.EqualTo("The item could not be read (InvalidOperationException)."));
        Assert.That(result!.Failed.Single().Error, Is.EqualTo("The item could not be read (InvalidOperationException)."));
        AssertHidden(JsonSerializer.Serialize(statuses) + JsonSerializer.Serialize(result), log.All);
    }

    [Test]
    public async Task A_restore_that_fails_shows_no_message()
    {
        var log = new CapturingLogger<RewindUndoService>();
        _content.OnWrite = _ => throw Quoting();

        var result = await Service(log).UndoAsync(new ClaimsPrincipal(), Admin(), _session, null, false);

        Assert.That(result!.Failed.Single().Error, Is.EqualTo("The item could not be undone (InvalidOperationException)."));
        AssertHidden(JsonSerializer.Serialize(result), log.All);
    }

    [Test]
    public async Task A_read_that_fails_while_comparing_shows_no_message()
    {
        var log = new CapturingLogger<RewindComparer>();
        _content.Throws = Quoting();

        RewindComparison comparison = await new RewindComparer(_content, new FakeRewindPermissions(), new FakeRewindNames(), log)
            .CompareAsync(new ClaimsPrincipal(), _change);

        Assert.That(comparison.Status, Is.EqualTo(RewindCompareStatus.NotFound));
        AssertHidden(JsonSerializer.Serialize(comparison), log.All);
    }

    [Test]
    public void A_failure_while_recording_shows_no_message()
    {
        var log = new CapturingLogger<RewindRecorder>();
        var scope = new FakeRewindScope();
        RewindRecorder recorder = Recorder(log, scope);
        _content.Throws = Quoting();

        recorder.Touching(Document, [_change.ItemKey], []);
        scope.Commit();

        Assert.That(log.Lines, Is.Not.Empty);
        AssertHidden(string.Empty, log.All);
    }

    [Test]
    public void A_change_that_cant_be_stored_shows_no_message()
    {
        var log = new CapturingLogger<RewindRecorder>();
        _repository.FailChange = _ => throw Quoting();

        Recorder(log).Listed(RewindItemType.Template, Guid.NewGuid(), "Template", RewindWhat.Edited);

        AssertHidden(string.Empty, log.All);
    }
}

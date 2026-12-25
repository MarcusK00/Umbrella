using NUnit.Framework;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

[TestFixture]
public class RewindCleanupJobTests
{
    private readonly FakeRewindRepository _repository = new();

    private Guid AddSession(TimeSpan age)
    {
        var at = DateTime.UtcNow - age;
        var session = new RewindSession(Guid.NewGuid(), Guid.NewGuid(), null, null, at, at, Closed: false, Incomplete: false);
        _repository.Sessions[session.Id] = session;
        return session.Id;
    }

    private Task Run(RewindOptions? options = null) =>
        new RewindCleanupJob(_repository, Options.Create(options ?? new RewindOptions()), NullLogger<RewindCleanupJob>.Instance)
            .ExecuteAsync();

    [SetUp]
    public void SetUp()
    {
        _repository.Sessions.Clear();
        _repository.IsReady = true;
    }

    [Test]
    public async Task Removes_sessions_older_than_the_retention_period()
    {
        AddSession(TimeSpan.FromDays(15));
        var recent = AddSession(TimeSpan.FromDays(13));

        await Run();

        Assert.That(_repository.Sessions.Keys, Is.EqualTo(new[] { recent }));
    }

    [Test]
    public async Task Does_nothing_before_the_tables_exist()
    {
        var old = AddSession(TimeSpan.FromDays(15));
        _repository.IsReady = false;

        await Run();

        Assert.That(_repository.Sessions.Keys, Is.EqualTo(new[] { old }));
    }

    [TestCase(0)]
    [TestCase(-3)]
    public async Task Zero_or_negative_days_counts_as_one(int days)
    {
        AddSession(TimeSpan.FromDays(2));
        var recent = AddSession(TimeSpan.FromHours(1));

        await Run(new RewindOptions { RetentionDays = days });

        Assert.That(_repository.Sessions.Keys, Is.EqualTo(new[] { recent }));
    }

    [Test]
    public async Task Runs_when_recording_is_switched_off()
    {
        AddSession(TimeSpan.FromDays(15));

        await Run(new RewindOptions { Enabled = false });

        Assert.That(_repository.Sessions, Is.Empty);
    }
}

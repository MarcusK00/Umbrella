using NUnit.Framework;
using Umbraco.Mcp.UsageSignal;

namespace Umbraco.Mcp.Tests;

[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class UsageSignalStoreTests
{
    private static readonly Guid Anna = Guid.Parse("6f1c3b0e-8a2d-4e57-9b14-2c7d5a9e0f31");
    private static readonly DateTimeOffset At = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeKeyValueService _rows = new();
    private readonly KeyValueUsageSignalStore _store;

    public UsageSignalStoreTests() => _store = new KeyValueUsageSignalStore(_rows);

    private static DateOnly December(int day) => new(2026, 12, day);

    [Test]
    public void Nobody_has_answered_at_first()
    {
        Assert.That(_store.GetAnswer(), Is.Null);
        Assert.That(_store.GetWeekSent(), Is.Null);
        Assert.That(_store.GetDays(), Is.Empty);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void An_answer_is_read_back(bool share)
    {
        _store.SaveAnswer(new UsageAnswer(share, At, Anna));

        Assert.That(_store.GetAnswer(), Is.EqualTo(new UsageAnswer(share, At, Anna)));
    }

    [TestCase("{")]
    [TestCase("{}")]
    [TestCase("null")]
    public void An_unreadable_answer_counts_as_none(string row)
    {
        _rows.Values[KeyValueUsageSignalStore.AnswerKey] = row;

        Assert.That(_store.GetAnswer(), Is.Null);
    }

    [Test]
    public void Unreadable_days_are_left_out()
    {
        _rows.Values[KeyValueUsageSignalStore.DaysKey] = "2026-12-21,nonsense,,21-12-2026";
        _rows.Values[KeyValueUsageSignalStore.WeekSentKey] = "nonsense";

        Assert.That(_store.GetDays(), Is.EqualTo(new[] { December(21) }));
        Assert.That(_store.GetWeekSent(), Is.Null);
    }

    [Test]
    public void A_day_is_kept_once()
    {
        _store.AddDay(December(21));
        // Would be seen in the row if it were written again.
        _rows.Values[KeyValueUsageSignalStore.DaysKey] = "2026-12-21,";
        _store.AddDay(December(21));

        Assert.That(_store.GetDays(), Is.EqualTo(new[] { December(21) }));
        Assert.That(_rows.Values[KeyValueUsageSignalStore.DaysKey], Is.EqualTo("2026-12-21,"));
    }

    [Test]
    public void Days_older_than_two_weeks_go()
    {
        _store.AddDay(December(1));
        _store.AddDay(December(10));

        _store.AddDay(December(20));

        Assert.That(_store.GetDays(), Is.EqualTo(new[] { December(10), December(20) }));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Any_answer_clears_the_days(bool share)
    {
        _store.AddDay(December(21));

        _store.SaveAnswer(new UsageAnswer(share, At, Anna));

        Assert.That(_store.GetDays(), Is.Empty);
    }

    [Test]
    public void The_week_sent_leaves_the_answer_alone()
    {
        _store.SaveAnswer(new UsageAnswer(true, At, Anna));
        _store.SaveAnswer(new UsageAnswer(false, At, Anna));

        _store.SaveWeekSent(December(14));

        Assert.That(_store.GetAnswer()!.Share, Is.False);
        Assert.That(_store.GetWeekSent(), Is.EqualTo(December(14)));
    }
}

using NUnit.Framework;
using Umbraco.Mcp.UsageSignal;

namespace Umbraco.Mcp.Tests;

public class UsageWeekTests
{
    [TestCase("2026-12-21", "2026-12-21")] // Monday
    [TestCase("2026-12-27", "2026-12-21")] // Sunday
    [TestCase("2027-01-01", "2026-12-28")] // over New Year
    public void Monday_starts_the_week(string day, string monday) =>
        Assert.That(UsageWeek.MondayOf(DateOnly.Parse(day)), Is.EqualTo(DateOnly.Parse(monday)));

    [TestCase(0, null)]
    [TestCase(1, "1")]
    [TestCase(2, "2-4")]
    [TestCase(4, "2-4")]
    [TestCase(5, "5-7")]
    [TestCase(7, "5-7")]
    public void Days_are_sent_as_a_range(int days, string? label) =>
        Assert.That(UsageWeek.Label(days), Is.EqualTo(label));
}

using Microsoft.Extensions.Logging;
using Umbraco.Cms.Infrastructure.BackgroundJobs;

namespace Umbraco.Mcp.UsageSignal;

/// <summary>
/// Sends last week's signal once, when the site was used that week. It runs daily, so a failed week is tried again until
/// the next one is over. It also forgets days older than two weeks. A distributed job, so one server does it in a load balanced setup.
/// </summary>
public sealed class UsageSignalJob(
    IUsageSignalGate gate,
    IUsageSignalStore store,
    IUsageSignalSender sender,
    TimeProvider clock,
    ILogger<UsageSignalJob> logger) : IDistributedBackgroundJob
{
    public string Name => "UmbrellaUsageSignal";

    public TimeSpan Period => TimeSpan.FromDays(1);

    public async Task ExecuteAsync()
    {
        try
        {
            // Also while it is off, as nothing else removes the last days of a site that isn't used any more.
            DateOnly today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            store.ForgetDaysBefore(today.AddDays(-KeyValueUsageSignalStore.DaysKept));
            if (!gate.IsOn)
            {
                return;
            }

            DateOnly thisWeek = UsageWeek.MondayOf(today);
            DateOnly lastWeek = thisWeek.AddDays(-7);
            if (store.GetWeekSent() >= lastWeek
                || UsageWeek.Label(store.GetDays().Count(day => day >= lastWeek && day < thisWeek)) is not { } days)
            {
                return;
            }

            if (await sender.SendAsync(new WeeklySignal(WeeklySignal.Major, days)))
            {
                store.SaveWeekSent(lastWeek);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug("Could not send the weekly usage signal ({Error}).", ex.GetType().Name);
        }
    }
}

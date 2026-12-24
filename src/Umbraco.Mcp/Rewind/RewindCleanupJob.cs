using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Infrastructure.BackgroundJobs;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// Removes sessions once they are older than the retention period, with the copies of content they hold. It is a
/// distributed job, so one server does it in a load balanced setup, and it runs while recording is switched off too, so
/// old copies still expire.
/// </summary>
public sealed class RewindCleanupJob(
    IRewindRepository repository,
    IOptions<RewindOptions> options,
    ILogger<RewindCleanupJob> logger) : IDistributedBackgroundJob
{
    public string Name => "UmbrellaRewindCleanup";

    public TimeSpan Period => TimeSpan.FromDays(1);

    public Task ExecuteAsync()
    {
        if (!repository.IsReady)
        {
            return Task.CompletedTask;
        }

        // Zero or less would delete sessions that are still being written.
        int days = Math.Max(1, options.Value.RetentionDays);
        int removed = repository.DeleteOlderThan(DateTime.UtcNow.AddDays(-days));
        if (removed > 0)
        {
            logger.LogInformation("Rewind removed {Count} sessions older than {Days} days.", removed, days);
        }

        return Task.CompletedTask;
    }
}

using Microsoft.Extensions.Logging;

namespace Umbraco.Mcp.UsageSignal;

/// <summary>
/// Notes that the site was used today. It looks at the settings and the database at most every ten minutes, as it is
/// called for every request of an AI tool, and at once on a new day.
/// </summary>
public sealed class UsageNotes(IUsageSignalGate gate, IUsageSignalStore store, TimeProvider clock, ILogger<UsageNotes> logger)
{
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(10);

    private readonly Lock _lock = new();
    private DateTimeOffset? _lastLook;

    /// <summary>Never throws.</summary>
    public void Note()
    {
        DateTimeOffset now = clock.GetUtcNow();
        lock (_lock)
        {
            if (_lastLook is { } last && last.UtcDateTime.Date == now.UtcDateTime.Date && now - last < Pause)
            {
                return;
            }

            _lastLook = now;
        }

        try
        {
            if (!gate.IsOn)
            {
                return;
            }

            store.AddDay(DateOnly.FromDateTime(now.UtcDateTime));
            // Somebody may have turned it off meanwhile; then this just wrote back the days their no had removed.
            if (!gate.IsOn)
            {
                store.ForgetDays();
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug("Could not note that the site was used today ({Error}).", ex.GetType().Name);
        }
    }
}

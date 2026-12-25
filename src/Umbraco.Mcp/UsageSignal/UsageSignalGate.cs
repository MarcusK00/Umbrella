using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;

namespace Umbraco.Mcp.UsageSignal;

/// <summary>Why the site is never counted, whatever a person answers. The dashboard knows these names.</summary>
internal static class UsageBlock
{
    public const string Setting = "setting";
    public const string NoAddress = "noAddress";
    public const string UmbracoTelemetry = "umbracoTelemetry";
}

public interface IUsageSignalGate
{
    /// <summary>One of <see cref="UsageBlock"/>, or null when it is up to the answer.</summary>
    string? BlockedBy { get; }

    /// <summary>Whether use may be noted and sent: somebody said yes, and nothing blocks it.</summary>
    bool IsOn { get; }
}

/// <summary>Whatever can't be read counts as a no.</summary>
public sealed class UsageSignalGate(
    IUsageSignalStore store,
    IMetricsConsentService consent,
    IOptionsMonitor<UsageSignalOptions> options) : IUsageSignalGate
{
    public string? BlockedBy
    {
        get
        {
            UsageSignalOptions current = options.CurrentValue;
            if (!current.Enabled)
            {
                return UsageBlock.Setting;
            }

            if (UsageSignalAddress.Of(current) is null)
            {
                return UsageBlock.NoAddress;
            }

            return UmbracoAllowsIt() ? null : UsageBlock.UmbracoTelemetry;
        }
    }

    public bool IsOn
    {
        get
        {
            if (BlockedBy is not null)
            {
                return false;
            }

            try
            {
                return store.GetAnswer() is { Share: true };
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    private bool UmbracoAllowsIt()
    {
        try
        {
            return consent.GetConsentLevel() != TelemetryLevel.Minimal;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

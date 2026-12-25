using Umbraco.Mcp.UsageSignal;

namespace Umbraco.Mcp.Tests;

/// <summary>A store whose database is gone. The message stands for something that must not be logged.</summary>
internal sealed class BrokenStore : IUsageSignalStore
{
    public const string Message = "server=secret-server";

    public UsageAnswer? GetAnswer() => throw new InvalidOperationException(Message);

    public void SaveAnswer(UsageAnswer answer) => throw new InvalidOperationException(Message);

    public IReadOnlyCollection<DateOnly> GetDays() => throw new InvalidOperationException(Message);

    public void AddDay(DateOnly day) => throw new InvalidOperationException(Message);

    public void ForgetDaysBefore(DateOnly day) => throw new InvalidOperationException(Message);

    public void ForgetDays() => throw new InvalidOperationException(Message);

    public DateOnly? GetWeekSent() => throw new InvalidOperationException(Message);

    public void SaveWeekSent(DateOnly monday) => throw new InvalidOperationException(Message);
}

internal sealed class FakeUsageGate : IUsageSignalGate
{
    private bool _isOn = true;

    /// <summary>How often somebody looked.</summary>
    public int Looks { get; private set; }

    public string? BlockedBy { get; set; }

    public bool IsOn
    {
        get
        {
            Looks++;
            return _isOn;
        }
        set => _isOn = value;
    }
}

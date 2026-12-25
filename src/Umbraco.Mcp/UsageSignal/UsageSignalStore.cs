using System.Globalization;
using System.Text.Json;
using Umbraco.Cms.Core.Services;

namespace Umbraco.Mcp.UsageSignal;

/// <summary>What a person answered for the site, when, and who it was. It never leaves the site.</summary>
public sealed record UsageAnswer(bool Share, DateTimeOffset At, Guid By);

public interface IUsageSignalStore
{
    /// <summary>Null until somebody has answered.</summary>
    UsageAnswer? GetAnswer();

    /// <summary>Also forgets the days noted so far, so nothing from before the answer is ever sent.</summary>
    void SaveAnswer(UsageAnswer answer);

    IReadOnlyCollection<DateOnly> GetDays();

    /// <summary>Notes a day of use, and forgets those more than two weeks older.</summary>
    void AddDay(DateOnly day);

    /// <summary>Forgets the days before this one.</summary>
    void ForgetDaysBefore(DateOnly day);

    void ForgetDays();

    /// <summary>The Monday of the last week that was sent.</summary>
    DateOnly? GetWeekSent();

    void SaveWeekSent(DateOnly monday);
}

/// <summary>
/// Keeps it in Umbraco's key/value table (<c>umbracoKeyValue</c>). The answer has a row of its own, so a job that is
/// just sending can't write an old yes over a new no. What can't be read counts as absent.
/// </summary>
public sealed class KeyValueUsageSignalStore(IKeyValueService keyValues) : IUsageSignalStore
{
    internal const string AnswerKey = "Umbraco.Mcp.UsageSignal";
    internal const string DaysKey = "Umbraco.Mcp.UsageDays";
    internal const string WeekSentKey = "Umbraco.Mcp.UsageWeekSent";

    internal const int DaysKept = 14;
    private const string DateFormat = "yyyy-MM-dd";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public UsageAnswer? GetAnswer()
    {
        string? value = keyValues.GetValue(AnswerKey);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<UsageAnswer>(value, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void SaveAnswer(UsageAnswer answer)
    {
        // A no is stored first and a yes last, so when a write fails, no earlier day can ever be sent.
        if (answer.Share)
        {
            ForgetDays();
        }

        keyValues.SetValue(AnswerKey, JsonSerializer.Serialize(answer, Json));
        if (!answer.Share)
        {
            ForgetDays();
        }
    }

    public IReadOnlyCollection<DateOnly> GetDays() =>
        (keyValues.GetValue(DaysKey) ?? string.Empty).Split(',').Select(Parse).OfType<DateOnly>().ToArray();

    public void AddDay(DateOnly day)
    {
        IReadOnlyCollection<DateOnly> days = GetDays();
        if (!days.Contains(day))
        {
            SaveDays(days.Where(d => d >= day.AddDays(-DaysKept)).Append(day));
        }
    }

    public void ForgetDaysBefore(DateOnly day)
    {
        IReadOnlyCollection<DateOnly> days = GetDays();
        if (days.Any(d => d < day))
        {
            SaveDays(days.Where(d => d >= day));
        }
    }

    // There is no delete.
    public void ForgetDays() => keyValues.SetValue(DaysKey, string.Empty);

    public DateOnly? GetWeekSent() => Parse(keyValues.GetValue(WeekSentKey));

    public void SaveWeekSent(DateOnly monday) => keyValues.SetValue(WeekSentKey, Format(monday));

    private void SaveDays(IEnumerable<DateOnly> days) =>
        keyValues.SetValue(DaysKey, string.Join(',', days.Order().Select(Format)));

    private static string Format(DateOnly day) => day.ToString(DateFormat, CultureInfo.InvariantCulture);

    private static DateOnly? Parse(string? text) =>
        DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day : null;
}

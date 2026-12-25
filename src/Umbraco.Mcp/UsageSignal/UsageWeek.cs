namespace Umbraco.Mcp.UsageSignal;

/// <summary>Weeks run from Monday to Sunday, in UTC.</summary>
internal static class UsageWeek
{
    public static DateOnly MondayOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>On how many days of a week the site was used, as it is sent. Null when it wasn't.</summary>
    public static string? Label(int days) => days switch
    {
        <= 0 => null,
        1 => "1",
        <= 4 => "2-4",
        _ => "5-7",
    };
}

namespace TheGrassIsGreener.Services;

/// <summary>
/// Company business time is Central Time (Fargo-Moorhead). Used to display deadlines and timestamps to staff.
/// </summary>
public static class BusinessTime
{
    public static readonly TimeZoneInfo Central = Resolve();

    public static DateTimeOffset ToCentral(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, Central);

    /// <summary>e.g. "Dec 15, 2:30 PM"</summary>
    public static string FormatDateTime(DateTimeOffset value) => ToCentral(value).ToString("MMM d, h:mm tt");

    /// <summary>e.g. "2:30 PM"</summary>
    public static string FormatTime(DateTimeOffset value) => ToCentral(value).ToString("h:mm tt");

    private static TimeZoneInfo Resolve()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Chicago"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("Central Standard Time"); }
    }
}

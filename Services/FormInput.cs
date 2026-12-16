using System.Globalization;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Formatting and parsing for browser date/time inputs. Pages use these with a plain <c>value</c> attribute and
/// an <c>@onchange</c> handler instead of <c>@bind</c>, so a value the browser sends in an unexpected shape
/// (for example "09:30:00") never causes the input to snap back to its previous value.
/// </summary>
public static class FormInput
{
    public static string TimeText(TimeOnly? value) =>
        value?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;

    public static string DateText(DateOnly? value) =>
        value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;

    /// <summary>Empty input clears the value; text that cannot be read keeps the current value.</summary>
    public static TimeOnly? ParseTime(object? raw, TimeOnly? current)
    {
        var text = raw?.ToString();
        if (string.IsNullOrWhiteSpace(text))
            return null;

        return TimeOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : current;
    }

    /// <summary>Empty input clears the value; text that cannot be read keeps the current value.</summary>
    public static DateOnly? ParseDate(object? raw, DateOnly? current)
    {
        var text = raw?.ToString();
        if (string.IsNullOrWhiteSpace(text))
            return null;

        return DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : current;
    }
}

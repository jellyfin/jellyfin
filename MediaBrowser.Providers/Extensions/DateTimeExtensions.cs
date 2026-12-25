using System;

namespace MediaBrowser.Providers.Extensions;

/// <summary>
/// Extensions for normalizing dates returned by metadata providers.
/// </summary>
internal static class DateTimeExtensions
{
    /// <summary>
    /// Anchors a date-only metadata value to midnight UTC.
    /// </summary>
    /// <param name="value">The date reported by the provider.</param>
    /// <returns>Midnight UTC on the reported calendar date.</returns>
    public static DateTime AsCalendarDate(this DateTime value)
    {
        // Parsing a value that carries an offset converts it to server-local time, which can be another day.
        var date = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
        return DateTime.SpecifyKind(date.Date, DateTimeKind.Utc);
    }

    /// <summary>
    /// Anchors an optional date-only metadata value to midnight UTC.
    /// </summary>
    /// <param name="value">The date reported by the provider, if any.</param>
    /// <returns>Midnight UTC on the reported calendar date, or <c>null</c>.</returns>
    public static DateTime? AsCalendarDate(this DateTime? value)
    {
        return value.HasValue ? value.Value.AsCalendarDate() : null;
    }
}

using System;
using MediaBrowser.Providers.Extensions;
using Xunit;

namespace Jellyfin.Providers.Tests.Extensions;

public static class DateTimeExtensionsTests
{
    private static readonly DateTime _expected = new(2009, 7, 14, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Utc)]
    public static void AsCalendarDate_DateWithoutOffset_KeepsTheDay(DateTimeKind kind)
    {
        AssertCalendarDate(new DateTime(2009, 7, 14, 0, 0, 0, kind).AsCalendarDate());
        AssertCalendarDate(new DateTime(2009, 7, 14, 23, 30, 0, kind).AsCalendarDate());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(23)]
    public static void AsCalendarDate_DateParsedFromAnOffset_DoesNotDependOnTheServerTimeZone(int utcHour)
    {
        // iTunes writes "2009-07-14T07:00:00Z", which the tag reader hands over in server-local time.
        var value = new DateTime(2009, 7, 14, utcHour, 0, 0, DateTimeKind.Utc).ToLocalTime();

        AssertCalendarDate(value.AsCalendarDate());
    }

    [Fact]
    public static void AsCalendarDate_NoDate_ReturnsNull()
    {
        Assert.Null(((DateTime?)null).AsCalendarDate());
    }

    private static void AssertCalendarDate(DateTime actual)
    {
        // Comparing two dates ignores their kind.
        Assert.Equal(DateTimeKind.Utc, actual.Kind);
        Assert.Equal(_expected, actual);
    }
}

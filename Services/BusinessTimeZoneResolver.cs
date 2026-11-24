using System.Runtime.InteropServices;

namespace Clienta.Api.Services;

public static class BusinessTimeZoneResolver
{
    private static readonly Lazy<TimeZoneInfo> BusinessTimeZone = new(FindBusinessTimeZone);

    public static TimeZoneInfo Resolve() => BusinessTimeZone.Value;

    public static (DateTime FromUtc, DateTime ToUtc) GetBusinessDayUtcRange(DateTime utcInstant)
    {
        var timeZone = Resolve();
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(utcInstant, DateTimeKind.Utc),
            timeZone);
        var localStart = new DateTime(localNow.Year, localNow.Month, localNow.Day, 0, 0, 0, DateTimeKind.Unspecified);
        return (
            TimeZoneInfo.ConvertTimeToUtc(localStart, timeZone),
            TimeZoneInfo.ConvertTimeToUtc(localStart.AddDays(1), timeZone));
    }

    private static TimeZoneInfo FindBusinessTimeZone()
    {
        var primaryId = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? "Israel Standard Time"
            : "Asia/Jerusalem";
        var fallbackId = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? "Asia/Jerusalem"
            : "Israel Standard Time";

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(primaryId);
        }
        catch (TimeZoneNotFoundException)
        {
            return FindFallback(fallbackId);
        }
        catch (InvalidTimeZoneException)
        {
            return FindFallback(fallbackId);
        }
    }

    public static DateOnly ToLocalDate(DateTime utcInstant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(utcInstant, DateTimeKind.Utc),
            Resolve()));

    public static IReadOnlyCollection<DateOnly> GetWorkDates(
        DateTime startUtc,
        DateTime endUtc,
        DateTime rangeStartUtc,
        DateTime rangeEndUtc)
    {
        var start = startUtc > rangeStartUtc ? startUtc : rangeStartUtc;
        var end = endUtc < rangeEndUtc ? endUtc : rangeEndUtc;
        if (start >= end)
            return Array.Empty<DateOnly>();

        var timeZone = Resolve();
        var firstDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(start, DateTimeKind.Utc),
            timeZone));
        var lastDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(end.AddTicks(-1), DateTimeKind.Utc),
            timeZone));
        var dates = new List<DateOnly>();
        for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
            dates.Add(date);
        return dates;
    }

    private static TimeZoneInfo FindFallback(string fallbackId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(fallbackId);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }
}

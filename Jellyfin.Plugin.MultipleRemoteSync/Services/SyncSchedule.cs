using System.Globalization;

namespace Jellyfin.Plugin.MultipleRemoteSync.Services;

/// <summary>
/// Weekly schedule helpers (server local time). A window whose end is not after its start
/// crosses midnight and belongs to the day it starts on.
/// </summary>
public static class SyncSchedule
{
    public static TimeSpan ParseTime(string? value, string fieldName)
    {
        if (TimeSpan.TryParseExact(value?.Trim(), [@"hh\:mm", @"h\:mm"], CultureInfo.InvariantCulture, out var time)
            && time >= TimeSpan.Zero && time < TimeSpan.FromDays(1))
        {
            return time;
        }

        throw new ArgumentException($"Invalid {fieldName} '{value}', expected HH:mm");
    }

    public static bool IsWindowOpen(IReadOnlyCollection<DayOfWeek> days, string start, string end, DateTime now)
    {
        if (days.Count == 0)
        {
            return false;
        }

        var (startTime, length) = GetWindow(start, end);
        foreach (var day in new[] { now.Date, now.Date.AddDays(-1) })
        {
            var windowStart = day + startTime;
            if (days.Contains(day.DayOfWeek) && now >= windowStart && now < windowStart + length)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Next start of the window (or the current one if it is open now).</summary>
    public static DateTime? NextWindow(IReadOnlyCollection<DayOfWeek> days, string start, string end, DateTime now)
    {
        if (IsWindowOpen(days, start, end, now))
        {
            return now;
        }

        return NextOccurrence(days, start, now);
    }

    /// <summary>Next scheduled time strictly after <paramref name="now"/>.</summary>
    public static DateTime? NextOccurrence(IReadOnlyCollection<DayOfWeek> days, string time, DateTime now)
    {
        var t = ParseTime(time, "time");
        for (var i = 0; i <= 7; i++)
        {
            var candidate = now.Date.AddDays(i) + t;
            if (candidate > now && days.Contains(candidate.DayOfWeek))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Most recent scheduled time at or before <paramref name="now"/>.</summary>
    public static DateTime? LastOccurrence(IReadOnlyCollection<DayOfWeek> days, string time, DateTime now)
    {
        var t = ParseTime(time, "time");
        for (var i = 0; i <= 7; i++)
        {
            var candidate = now.Date.AddDays(-i) + t;
            if (candidate <= now && days.Contains(candidate.DayOfWeek))
            {
                return candidate;
            }
        }

        return null;
    }

    private static (TimeSpan Start, TimeSpan Length) GetWindow(string start, string end)
    {
        var startTime = ParseTime(start, "window start");
        var endTime = ParseTime(end, "window end");
        var length = endTime > startTime ? endTime - startTime : endTime + TimeSpan.FromDays(1) - startTime;
        return (startTime, length);
    }
}

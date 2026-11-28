using System.Globalization;
using CIS.Jobs;
using CIS.Management.Wire;

namespace CIS.Management.Service.Scheduler;

internal sealed record ManagementSchedulerCalendarBatch(IReadOnlyList<DateTimeOffset> Instants,
    DateTimeOffset? NextUtc, bool MoreDue, long? SkippedCount = 0);

/// <summary>One bounded, side-effect-free calendar interpretation shared by preview and production.</summary>
internal static class ManagementSchedulerCalendarEvaluator
{
    // Five-second wakeups and at most 1,024 configured triggers give a nominal full
    // 100-source sweep of 55 seconds. This tolerance identifies an observed scan gap,
    // never process death or an execution/lease permit.
    internal static readonly TimeSpan MaximumHealthyScanGap = TimeSpan.FromMinutes(2);

    internal static bool HasProductionGap(DateTimeOffset previousDatabaseScan, DateTimeOffset databaseNow)
        => databaseNow - previousDatabaseScan > MaximumHealthyScanGap;

    internal static JobScheduleDescriptor Validate(ManagementSchedulerCalendar calendar)
    {
        ManagementSchedulerWire.EncodeRequest(calendar);
        if (calendar.Form == "fixedDelay")
        {
            return JobScheduleDescriptor.FixedDelay(Milliseconds(calendar.DelayMs!), JobMissedRunPolicy.Skip);
        }
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(calendar.TimeZoneId!);
        if (!zone.HasIanaId)
        {
            throw new ArgumentException("Calendar activation requires an available IANA time zone.", nameof(calendar));
        }
        TimeOnly local = TimeOnly.ParseExact(calendar.LocalTime!, "HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
        JobMissedRunPolicy policy = calendar.MissedRunPolicy switch
        {
            "skip" => JobMissedRunPolicy.Skip,
            "runLatestOnce" => JobMissedRunPolicy.RunLatestOnce,
            "catchUpBounded" => JobMissedRunPolicy.CatchUpBounded,
            _ => throw new ArgumentException("Select a supported missed-occurrence policy.", nameof(calendar))
        };
        TimeSpan? window = calendar.CatchUpWindowMs is null ? null : Milliseconds(calendar.CatchUpWindowMs);
        return calendar.Form == "daily"
            ? JobScheduleDescriptor.Daily(local, calendar.TimeZoneId!, policy, calendar.MaximumCatchUp, window)
            : JobScheduleDescriptor.Weekly(calendar.Weekdays!.Select(day => (DayOfWeek)day), local,
                calendar.TimeZoneId!, policy, calendar.MaximumCatchUp, window);
    }

    internal static IReadOnlyList<DateTimeOffset> Preview(ManagementSchedulerCalendar calendar, DateTimeOffset fromUtc, int count)
    {
        _ = Validate(calendar);
        if (count is < 1 or > ManagementSchedulerLimits.DefaultCatchUpCount)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }
        var result = new List<DateTimeOffset>();
        if (calendar.Form == "fixedDelay")
        {
            DateTimeOffset? first = Add(fromUtc, calendar.RunImmediately ? TimeSpan.Zero
                : Milliseconds(calendar.InitialDelayMs ?? calendar.DelayMs!));
            if (first is { } instant)
            {
                result.Add(instant);
            }
            // Later fixed-delay instants depend on actual predecessor completion, never a period.
            return result.AsReadOnly();
        }
        DateTimeOffset after = fromUtc.ToUniversalTime();
        for (int index = 0; index < count; index++)
        {
            if (NextAfter(calendar, after) is not { } next)
            {
                break;
            }
            result.Add(next);
            after = next;
        }
        return result.AsReadOnly();
    }

    internal static DateTimeOffset? NextAfter(ManagementSchedulerCalendar calendar, DateTimeOffset afterUtc)
    {
        JobScheduleDescriptor schedule = Validate(calendar);
        if (schedule.Form == JobScheduleForm.FixedDelay)
        {
            throw new ArgumentException("FixedDelay requires its established predecessor or initial boundary.", nameof(calendar));
        }
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZoneId!);
        DateTime date = TimeZoneInfo.ConvertTime(afterUtc, zone).Date;
        // One weekly candidate can be skipped by a DST gap. No unbounded scan is required.
        for (int index = 0; index < 16; index++)
        {
            if ((schedule.Form == JobScheduleForm.Daily || schedule.Weekdays.Contains(date.DayOfWeek))
                && Instant(date, schedule.LocalTime!.Value, zone) is { } candidate && candidate > afterUtc)
            {
                return candidate;
            }
            if (date == DateTime.MaxValue.Date)
            {
                break;
            }
            date = date.AddDays(1);
        }
        return null;
    }

    internal static ManagementSchedulerCalendarBatch EvaluateDue(ManagementSchedulerCalendar calendar,
        DateTimeOffset afterUtc, DateTimeOffset nowUtc, bool resumed, int maximum = 100)
    {
        JobScheduleDescriptor schedule = Validate(calendar);
        if (schedule.Form == JobScheduleForm.FixedDelay || maximum is < 1 or > 100)
        {
            throw new ArgumentException("Evaluate Daily/Weekly due work with one bounded batch.", nameof(calendar));
        }
        DateTimeOffset? first = NextAfter(calendar, afterUtc);
        if (first is null || first > nowUtc)
        {
            return new([], first, false);
        }
        DateTimeOffset? second = NextAfter(calendar, first.Value);
        bool backlog = resumed || second <= nowUtc;
        if (backlog && schedule.MissedRunPolicy == JobMissedRunPolicy.Skip)
        {
            return new([], NextAfter(calendar, nowUtc), false, CountThrough(calendar, first.Value, nowUtc));
        }
        if (backlog && schedule.MissedRunPolicy == JobMissedRunPolicy.RunLatestOnce)
        {
            DateTimeOffset? latest = LatestAtOrBefore(calendar, nowUtc);
            return latest is null || latest < first ? new([], first, false)
                : new([latest.Value], NextAfter(calendar, latest.Value), false,
                    CountThrough(calendar, first.Value, latest.Value) is { } count ? Math.Max(0, count - 1) : null);
        }
        long? skipped = 0;
        DateTimeOffset? selected = first.Value;
        if (schedule.MissedRunPolicy == JobMissedRunPolicy.CatchUpBounded)
        {
            maximum = Math.Min(maximum, schedule.MaximumCatchUp!.Value);
            DateTimeOffset window = Add(nowUtc, -schedule.CatchUpWindow!.Value) ?? DateTimeOffset.MinValue;
            if (selected is { } oldest && oldest < window)
            {
                skipped = CountThrough(calendar, oldest, window.AddTicks(-1));
                selected = NextAfter(calendar, window == DateTimeOffset.MinValue ? window : window.AddTicks(-1));
            }
        }
        var instants = new List<DateTimeOffset>();
        DateTimeOffset? next = selected;
        while (instants.Count < maximum && next is { } instant && instant <= nowUtc)
        {
            instants.Add(instant);
            next = NextAfter(calendar, instant);
        }
        return new(instants.AsReadOnly(), next, next <= nowUtc, skipped);
    }

    internal static DateTimeOffset? FixedDelayNext(ManagementSchedulerCalendar calendar, DateTimeOffset boundaryUtc,
        DateTimeOffset? establishedCompletionUtc, bool knownTerminalFailure, bool unresolvedPredecessor, bool explicitResume)
    {
        JobScheduleDescriptor schedule = Validate(calendar);
        if (schedule.Form != JobScheduleForm.FixedDelay)
        {
            throw new ArgumentException("Select FixedDelay.", nameof(calendar));
        }
        if (unresolvedPredecessor)
        {
            return null;
        }
        if (explicitResume)
        {
            return Add(boundaryUtc, schedule.Delay!.Value);
        }
        if (knownTerminalFailure && calendar.FailurePolicy != "continue")
        {
            return null;
        }
        return establishedCompletionUtc is { } completed ? Add(completed, schedule.Delay!.Value)
            : Add(boundaryUtc, calendar.RunImmediately ? TimeSpan.Zero : Milliseconds(calendar.InitialDelayMs ?? calendar.DelayMs!));
    }

    internal static TimeSpan Milliseconds(string value)
        => TimeSpan.FromTicks(checked((long)(decimal.Parse(value, CultureInfo.InvariantCulture) * TimeSpan.TicksPerMillisecond)));

    private static DateTimeOffset? Instant(DateTime date, TimeOnly localTime, TimeZoneInfo zone)
    {
        DateTime local = DateTime.SpecifyKind(date + localTime.ToTimeSpan(), DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            return null;
        }
        try
        {
            TimeSpan offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
            return new DateTimeOffset(local, offset).ToUniversalTime();
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static DateTimeOffset? LatestAtOrBefore(ManagementSchedulerCalendar calendar, DateTimeOffset nowUtc)
    {
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(calendar.TimeZoneId!);
        DateTime date = TimeZoneInfo.ConvertTime(nowUtc, zone).Date;
        TimeOnly localTime = TimeOnly.ParseExact(calendar.LocalTime!, "HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
        for (int index = 0; index < 16; index++)
        {
            if ((calendar.Form == "daily" || calendar.Weekdays!.Contains((int)date.DayOfWeek))
                && Instant(date, localTime, zone) is { } candidate && candidate <= nowUtc)
            {
                return candidate;
            }
            if (date == DateTime.MinValue.Date)
            {
                break;
            }
            date = date.AddDays(-1);
        }
        return null;
    }

    private static long? CountThrough(ManagementSchedulerCalendar calendar, DateTimeOffset first, DateTimeOffset through)
    {
        long count = 0;
        DateTimeOffset? next = first;
        while (next is { } instant && instant <= through && count <= 100)
        {
            count++;
            next = NextAfter(calendar, instant);
        }
        return count > 100 ? null : count;
    }

    private static DateTimeOffset? Add(DateTimeOffset instant, TimeSpan delay)
    {
        try
        {
            return instant.ToUniversalTime().Add(delay);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}

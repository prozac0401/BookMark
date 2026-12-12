namespace WorkBookmark.Core;

public enum ReminderFrequency { Once, Daily, Weekly }

/// <summary>Date is the first eligible local date and determines the weekday of a weekly reminder.</summary>
public sealed record ReminderSchedule(ReminderFrequency Frequency, DateOnly Date, TimeOnly Time,
    int IntervalMinutes = 10, int MaxAlerts = 3)
{
    public void Validate()
    {
        if (!Enum.IsDefined(Frequency)) throw new ArgumentOutOfRangeException(nameof(Frequency));
        if (Time.Ticks % TimeSpan.TicksPerMinute != 0) throw new ArgumentException("분 단위로 시간을 설정해 주세요.", nameof(Time));
        if (IntervalMinutes is < 1 or > 120) throw new ArgumentOutOfRangeException(nameof(IntervalMinutes));
        if (MaxAlerts is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(MaxAlerts));
    }
}

/// <summary>Shown includes the initial alert for OccurrenceUtc. NextUtc is a retry or the next cycle.</summary>
public sealed record BookmarkReminder(Guid BookmarkId, ReminderSchedule Schedule, DateTimeOffset OccurrenceUtc,
    DateTimeOffset NextUtc, int Shown, Guid Revision)
{
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Schedule);
        Schedule.Validate();
        if (BookmarkId == Guid.Empty) throw new ArgumentException(nameof(BookmarkId));
        if (Revision == Guid.Empty) throw new ArgumentException(nameof(Revision));
        if (Shown < 0 || Shown > Schedule.MaxAlerts) throw new ArgumentOutOfRangeException(nameof(Shown));
        if (OccurrenceUtc.Offset != TimeSpan.Zero || NextUtc.Offset != TimeSpan.Zero ||
            NextUtc < OccurrenceUtc || (Shown == 0) != (NextUtc == OccurrenceUtc) ||
            (NextUtc == DateTimeOffset.MaxValue) != (Schedule.Frequency == ReminderFrequency.Once && Shown == Schedule.MaxAlerts))
            throw new ArgumentException(nameof(NextUtc));
    }
}

public static class ReminderPolicy
{
    public static DateTimeOffset GetFirstOccurrence(ReminderSchedule schedule, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        schedule.Validate();
        if (schedule.Frequency == ReminderFrequency.Once)
        {
            var once = At(schedule.Date, schedule.Time, zone);
            if (once < now) throw new ArgumentException("지나지 않은 시각을 선택해 주세요.", nameof(schedule));
            return once;
        }
        var (latest, next) = Cycle(schedule, now, zone);
        return latest is { } current && current == now ? current : next;
    }

    public static BookmarkReminder Create(Guid id, ReminderSchedule schedule, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (id == Guid.Empty) throw new ArgumentException(nameof(id));
        var due = GetFirstOccurrence(schedule, now, zone);
        return new(id, schedule, due, due, 0, Guid.NewGuid());
    }

    /// <summary>Claim at most one alert per check. A long sleep collapses missed cycles to the latest due one.</summary>
    public static BookmarkReminder? Alert(BookmarkReminder value, DateTimeOffset now, TimeZoneInfo zone)
    {
        value.Validate();
        if (value.NextUtc > now || value.NextUtc == DateTimeOffset.MaxValue) return null;

        var (latest, nextCycle) = Cycle(value.Schedule, now, zone);
        var occurrence = value.OccurrenceUtc;
        if (value.Shown == value.Schedule.MaxAlerts) occurrence = value.NextUtc;
        if (latest is { } due && due > occurrence) occurrence = due;
        int shown = occurrence == value.OccurrenceUtc ? value.Shown + 1 : 1;
        var next = nextCycle;
        if (shown < value.Schedule.MaxAlerts)
        {
            // Space retries from the actual alert, even when the scheduled time was missed.
            var retry = now.ToUniversalTime().AddMinutes(value.Schedule.IntervalMinutes);
            if (retry < nextCycle) next = retry;
        }
        return value with { OccurrenceUtc = occurrence, NextUtc = next, Shown = shown, Revision = Guid.NewGuid() };
    }

    public static BookmarkReminder? Complete(BookmarkReminder value, DateTimeOffset now, TimeZoneInfo zone)
    {
        value.Validate();
        if (value.Schedule.Frequency == ReminderFrequency.Once) return null;
        // Only the displayed occurrence is acknowledged. A newer cycle may be due
        // before the next timer tick, or several cycles may have elapsed during sleep.
        var (latest, next) = Cycle(value.Schedule, now < value.OccurrenceUtc ? value.OccurrenceUtc : now, zone);
        if (latest is { } due && due > value.OccurrenceUtc) next = due;
        return value with { OccurrenceUtc = next, NextUtc = next, Shown = 0, Revision = Guid.NewGuid() };
    }

    public static BookmarkReminder? Snooze(BookmarkReminder value, DateTimeOffset now, TimeZoneInfo zone)
    {
        value.Validate();
        if (value.Shown == 0 || value.Shown >= value.Schedule.MaxAlerts || now < value.OccurrenceUtc) return null;
        var retry = now.ToUniversalTime().AddMinutes(value.Schedule.IntervalMinutes);
        if (retry >= Cycle(value.Schedule, value.OccurrenceUtc, zone).Next) return null;
        return value with { NextUtc = retry, Revision = Guid.NewGuid() };
    }

    // Anchor calendar recurrences to local dates, never to a fixed 24/168-hour UTC duration.
    private static (DateTimeOffset? Latest, DateTimeOffset Next) Cycle(ReminderSchedule schedule,
        DateTimeOffset now, TimeZoneInfo zone)
    {
        if (schedule.Frequency == ReminderFrequency.Once) return (null, DateTimeOffset.MaxValue);
        int period = schedule.Frequency == ReminderFrequency.Weekly ? 7 : 1;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        int elapsed = Math.Max(0, today.DayNumber - schedule.Date.DayNumber);
        var date = schedule.Date.AddDays(elapsed / period * period);
        var instant = At(date, schedule.Time, zone);
        if (instant <= now) return (instant, At(date.AddDays(period), schedule.Time, zone));
        return (date == schedule.Date ? null : At(date.AddDays(-period), schedule.Time, zone), instant);
    }

    private static DateTimeOffset At(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        // Advance through a spring gap. On a repeated fall hour, alert at its first occurrence only.
        DateTime local = date.ToDateTime(time, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}

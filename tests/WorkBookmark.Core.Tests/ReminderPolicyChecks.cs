using WorkBookmark.Core;

internal static class ReminderPolicyChecks
{
    internal static int Run()
    {
        int passed = 0, failed = 0;
        var id = Guid.NewGuid();
        var zone = TimeZoneInfo.CreateCustomTimeZone("Local +09", TimeSpan.FromHours(9), "Local +09", "Local +09");
        var monday = new DateOnly(2026, 12, 14);
        var daily = new ReminderSchedule(ReminderFrequency.Daily, monday, new TimeOnly(9, 0));
        var once = daily with { Frequency = ReminderFrequency.Once };
        var weekly = daily with { Frequency = ReminderFrequency.Weekly };
        var due = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        BookmarkReminder Start(ReminderSchedule schedule) => ReminderPolicy.Create(id, schedule, due.AddHours(-1), zone);

        Test("RM01 Local registration respects the first eligible day and rejects past one-time alerts", () =>
        {
            var value = Start(once);
            value.Validate();
            Check(value.OccurrenceUtc == due && value.NextUtc == due && value.Shown == 0);
            Check(ReminderPolicy.Alert(value, due.AddTicks(-1), zone) is null);
            Check(ReminderPolicy.GetFirstOccurrence(daily, due, zone) == due);
            Check(ReminderPolicy.GetFirstOccurrence(daily, due.AddTicks(1), zone) == due.AddDays(1));
            Check(ReminderPolicy.GetFirstOccurrence(weekly, due.AddDays(1), zone) == due.AddDays(7));
            Check(ReminderPolicy.GetFirstOccurrence(weekly with { Date = monday.AddDays(14) }, due, zone) == due.AddDays(14));
            Reject(() => ReminderPolicy.Create(id, once, due.AddTicks(1), zone));
        });
        Test("RM02 The default limit is three total alerts ten minutes apart, including the initial alert", () =>
        {
            var value = Start(once);
            for (int i = 1; i <= 3; i++)
            {
                var now = due.AddMinutes(10 * (i - 1));
                var previous = value;
                value = ReminderPolicy.Alert(value, now, zone)!;
                value.Validate();
                Check(value.Shown == i && value.Revision != previous.Revision && value.OccurrenceUtc == due);
                Check(ReminderPolicy.Alert(value, now.AddMinutes(10).AddTicks(-1), zone) is null);
            }
            Check(value.NextUtc == DateTimeOffset.MaxValue && ReminderPolicy.Alert(value, due.AddYears(5), zone) is null);
            Check(ReminderPolicy.Snooze(value, due.AddHours(1), zone) is null);
            Check(ReminderPolicy.Complete(value, due.AddHours(1), zone) is null);
        });
        Test("RM03 A daily limit resets at the scheduled local time and completion skips remaining retries", () =>
        {
            var first = ReminderPolicy.Alert(Start(daily with { MaxAlerts = 1 }), due, zone)!;
            Check(first.NextUtc == due.AddDays(1) && ReminderPolicy.Snooze(first, due, zone) is null);
            var tomorrow = ReminderPolicy.Alert(first, due.AddDays(1), zone)!;
            Check(tomorrow.Shown == 1 && tomorrow.OccurrenceUtc == due.AddDays(1) && tomorrow.NextUtc == due.AddDays(2));
            var shown = ReminderPolicy.Alert(Start(daily), due, zone)!;
            var done = ReminderPolicy.Complete(shown, due.AddMinutes(1), zone)!;
            done.Validate();
            Check(done.Shown == 0 && done.NextUtc == due.AddDays(1) && done.Revision != shown.Revision);
            Check(ReminderPolicy.Alert(done, shown.NextUtc, zone) is null);
        });
        Test("RM04 Multiple missed weeks collapse into one alert on the most recent eligible Monday", () =>
        {
            var missed = due.AddDays(24).AddHours(1);
            var value = ReminderPolicy.Alert(Start(weekly), missed, zone)!;
            Check(value.OccurrenceUtc == due.AddDays(21) && value.Shown == 1 && value.NextUtc == missed.AddMinutes(10));
            Check(ReminderPolicy.Alert(value, missed, zone) is null);
            Check(ReminderPolicy.Complete(value, missed, zone)!.NextUtc == due.AddDays(28));
        });
        Test("RM05 Snoozing uses the action time and retries may cross midnight without resetting the count", () =>
        {
            var schedule = daily with { Time = new TimeOnly(23, 58), IntervalMinutes = 5, MaxAlerts = 2 };
            var start = Start(schedule);
            var night = due.AddHours(14).AddMinutes(58);
            var first = ReminderPolicy.Alert(start, night, zone)!;
            var snoozed = ReminderPolicy.Snooze(first, night.AddMinutes(2), zone)!;
            Check(snoozed.Shown == 1 && snoozed.NextUtc == night.AddMinutes(7) && snoozed.Revision != first.Revision);
            Check(ReminderPolicy.Alert(snoozed, first.NextUtc, zone) is null);
            var last = ReminderPolicy.Alert(snoozed, snoozed.NextUtc, zone)!;
            Check(last.OccurrenceUtc == night && last.Shown == 2 && last.NextUtc == night.AddDays(1));
        });
        Test("RM06 A missed retry cannot displace the next daily cycle", () =>
        {
            var late = due.AddDays(1).AddMinutes(-5);
            var first = ReminderPolicy.Alert(Start(daily), late, zone)!;
            Check(first.NextUtc == due.AddDays(1) && ReminderPolicy.Snooze(first, late, zone) is null);
            var second = ReminderPolicy.Alert(first, first.NextUtc, zone)!;
            Check(second.Shown == 1 && second.OccurrenceUtc == due.AddDays(1));
        });
        Test("RM07 A spring gap advances to the first valid minute and returns to the selected time tomorrow", () =>
        {
            var dst = DstZone();
            var schedule = new ReminderSchedule(ReminderFrequency.Daily, new(2026, 3, 8), new(2, 30), MaxAlerts: 1);
            var day = new DateTimeOffset(2026, 3, 8, 0, 0, 0, TimeSpan.Zero);
            var value = ReminderPolicy.Create(id, schedule, day, dst);
            Check(value.NextUtc == day.AddHours(7));
            Check(ReminderPolicy.Alert(value, value.NextUtc, dst)!.NextUtc == day.AddDays(1).AddHours(6.5));
        });
        Test("RM08 The repeated fall hour yields a single alert at its first occurrence", () =>
        {
            var dst = DstZone();
            var schedule = new ReminderSchedule(ReminderFrequency.Weekly, new(2026, 11, 1), new(1, 30), MaxAlerts: 1);
            var day = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
            var value = ReminderPolicy.Create(id, schedule, day, dst);
            Check(value.NextUtc == day.AddHours(5.5));
            var shown = ReminderPolicy.Alert(value, value.NextUtc, dst)!;
            Check(ReminderPolicy.Alert(shown, day.AddHours(6.5), dst) is null);
            Check(shown.NextUtc == day.AddDays(7).AddHours(6.5));
        });
        Test("RM09 Invalid schedules and persisted alert states are rejected", () =>
        {
            (daily with { IntervalMinutes = 1, MaxAlerts = 5 }).Validate();
            (daily with { IntervalMinutes = 120, MaxAlerts = 1 }).Validate();
            foreach (var bad in new[] { daily with { Frequency = (ReminderFrequency)99 }, daily with { Time = new(1, 2, 3) },
                daily with { IntervalMinutes = 0 }, daily with { IntervalMinutes = 121 }, daily with { MaxAlerts = 0 }, daily with { MaxAlerts = 6 } })
                Reject(bad.Validate);
            var value = Start(daily);
            foreach (var bad in new[] { value with { BookmarkId = Guid.Empty }, value with { Revision = Guid.Empty },
                value with { Shown = -1 }, value with { Shown = 4 }, value with { NextUtc = due.AddMinutes(-1) },
                value with { OccurrenceUtc = due.ToOffset(TimeSpan.FromHours(9)) }, value with { Shown = 1, NextUtc = DateTimeOffset.MaxValue } })
                Reject(bad.Validate);
        });

        Test("RM10 Acknowledging yesterday's alert around the daily boundary preserves today's first alert", () =>
            CheckBoundary(daily, due.AddDays(1)));
        Test("RM11 Acknowledging last week's alert around the weekly boundary preserves this week's first alert", () =>
            CheckBoundary(weekly, due.AddDays(7)));
        Test("RM12 Completing a stale alert after sleep keeps just the latest due cycle, never a one-time retry", () =>
        {
            var wake = due.AddDays(24).AddMinutes(5);
            var old = ReminderPolicy.Alert(Start(weekly), due, zone)!;
            var pending = ReminderPolicy.Complete(old, wake, zone)!;
            Check(pending.NextUtc == due.AddDays(21) && pending.Shown == 0);
            var latest = ReminderPolicy.Alert(pending, wake, zone)!;
            Check(latest.OccurrenceUtc == pending.NextUtc && latest.Shown == 1 && latest.NextUtc == wake.AddMinutes(10));
            Check(ReminderPolicy.Alert(latest, wake, zone) is null);
            var single = ReminderPolicy.Alert(Start(once), due, zone)!;
            Check(ReminderPolicy.Complete(single, wake, zone) is null);
        });

        Console.WriteLine($"REMINDER POLICY RESULT: {passed} passed; {failed} failed.");
        return failed == 0 ? 0 : 1;

        void CheckBoundary(ReminderSchedule schedule, DateTimeOffset boundary)
        {
            var shown = ReminderPolicy.Alert(Start(schedule with { MaxAlerts = 1 }), due, zone)!;
            foreach (int seconds in new[] { -1, 0, 1 })
            {
                var pending = ReminderPolicy.Complete(shown, boundary.AddSeconds(seconds), zone)!;
                pending.Validate();
                Check(pending.OccurrenceUtc == boundary && pending.NextUtc == boundary && pending.Shown == 0);
                Check(pending.Revision != shown.Revision);
                var poll = boundary.AddSeconds(8);
                var fresh = ReminderPolicy.Alert(pending, poll, zone)!;
                Check(fresh.Shown == 1 && fresh.OccurrenceUtc == boundary && fresh.NextUtc > poll);
                Check(ReminderPolicy.Alert(fresh, poll, zone) is null);
            }
        }

        void Test(string name, Action action)
        {
            try { action(); passed++; Console.WriteLine("PASS " + name); }
            catch (Exception error) { failed++; Console.WriteLine("FAIL " + name + ": " + error); }
        }
    }

    private static TimeZoneInfo DstZone()
    {
        var time = new DateTime(1, 1, 1, 2, 0, 0);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2020, 1, 1), new DateTime(2030, 12, 31),
            TimeSpan.FromHours(1), TimeZoneInfo.TransitionTime.CreateFixedDateRule(time, 3, 8),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(time, 11, 1));
        return TimeZoneInfo.CreateCustomTimeZone("Test DST", TimeSpan.FromHours(-5), "Test", "Standard", "Summer", [rule]);
    }

    private static void Check(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? message = null)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Expected invalid reminder data to be rejected.");
    }
}

using WorkBookmark.Core;

namespace WorkBookmark.Storage;

public sealed partial class SqliteBookmarkRepository
{
    // Local calendar fields define recurrence. UTC ticks preserve the exact pending
    // occurrence and retry across restart, including the exhausted one-time sentinel.
    // Soft deletion can also happen when undoing a restore or recapture.
    private const string ReminderSchemaSql = """
        CREATE TABLE bookmark_reminders (
            bookmark_id TEXT PRIMARY KEY NOT NULL REFERENCES bookmarks(id) ON DELETE CASCADE,
            frequency INTEGER NOT NULL CHECK(frequency BETWEEN 0 AND 2),
            local_day INTEGER NOT NULL CHECK(local_day BETWEEN 0 AND 3652058),
            local_minute INTEGER NOT NULL CHECK(local_minute BETWEEN 0 AND 1439),
            interval_minutes INTEGER NOT NULL CHECK(interval_minutes BETWEEN 1 AND 120),
            max_alerts INTEGER NOT NULL CHECK(max_alerts BETWEEN 1 AND 5),
            occurrence_utc_ticks INTEGER NOT NULL CHECK(occurrence_utc_ticks >= 0),
            next_utc_ticks INTEGER NOT NULL CHECK(next_utc_ticks BETWEEN occurrence_utc_ticks AND 3155378975999999999),
            shown INTEGER NOT NULL CHECK(shown BETWEEN 0 AND max_alerts),
            revision TEXT NOT NULL CHECK(length(revision)=36)
        ) WITHOUT ROWID;
        CREATE TRIGGER remove_deleted_reminder AFTER UPDATE OF deleted_at_utc ON bookmarks
        WHEN NEW.deleted_at_utc IS NOT NULL
        BEGIN
            DELETE FROM bookmark_reminders WHERE bookmark_id=NEW.id;
        END;
        """;

    private const string ReminderSelect = """
        SELECT r.bookmark_id, r.frequency, r.local_day, r.local_minute, r.interval_minutes, r.max_alerts,
               r.occurrence_utc_ticks, r.next_utc_ticks, r.shown, r.revision
        FROM bookmark_reminders r JOIN bookmarks b ON b.id=r.bookmark_id
        WHERE b.deleted_at_utc IS NULL AND b.kind<>9
        ORDER BY r.next_utc_ticks, r.bookmark_id
        """;

    public IReadOnlyList<BookmarkReminder> ListReminders() => Read(db =>
    {
        using var command = Command(db, null, ReminderSelect);
        using var reader = command.ExecuteReader();
        var reminders = new List<BookmarkReminder>();
        while (reader.Read())
        {
            var schedule = new ReminderSchedule((ReminderFrequency)reader.GetInt32(1), DateOnly.FromDayNumber(reader.GetInt32(2)),
                new TimeOnly(reader.GetInt64(3) * TimeSpan.TicksPerMinute), reader.GetInt32(4), reader.GetInt32(5));
            var reminder = new BookmarkReminder(Guid.Parse(reader.GetString(0)), schedule,
                new DateTimeOffset(reader.GetInt64(6), TimeSpan.Zero), new DateTimeOffset(reader.GetInt64(7), TimeSpan.Zero),
                reader.GetInt32(8), Guid.Parse(reader.GetString(9)));
            reminder.Validate();
            reminders.Add(reminder);
        }
        return reminders;
    });

    public bool TrySetReminder(Guid bookmarkId, Guid? expectedRevision, BookmarkReminder? value)
    {
        if (value is not null)
        {
            if (value.BookmarkId != bookmarkId || value.Revision == expectedRevision)
                throw new BookmarkException(ResultCode.InvalidRequest);
            try { value.Validate(); }
            catch (ArgumentException) { throw new BookmarkException(ResultCode.InvalidRequest); }
        }
        return Write("reminder", (db, tx) =>
        {
            // One write transaction covers target validity, the expected revision and the change.
            // A late notification action must not replace a newer edit or recreate a deleted reminder.
            string id = bookmarkId.ToString();
            using var current = Command(db, tx, """
                SELECT r.revision FROM bookmarks b LEFT JOIN bookmark_reminders r ON r.bookmark_id=b.id
                WHERE b.id=$id AND b.deleted_at_utc IS NULL AND b.kind<>9
                """, ("$id", id));
            object? revision = current.ExecuteScalar();
            if (revision is null || (revision as string) != expectedRevision?.ToString()) return false;
            if (value is null)
            {
                using var clear = Command(db, tx, "DELETE FROM bookmark_reminders WHERE bookmark_id=$id", ("$id", id));
                clear.ExecuteNonQuery();
                return true;
            }
            var schedule = value.Schedule;
            using var save = Command(db, tx, """
                INSERT INTO bookmark_reminders
                    (bookmark_id,frequency,local_day,local_minute,interval_minutes,max_alerts,occurrence_utc_ticks,next_utc_ticks,shown,revision)
                VALUES ($id,$frequency,$day,$minute,$interval,$max,$occurrence,$next,$shown,$revision)
                ON CONFLICT(bookmark_id) DO UPDATE SET
                    frequency=excluded.frequency,local_day=excluded.local_day,local_minute=excluded.local_minute,
                    interval_minutes=excluded.interval_minutes,max_alerts=excluded.max_alerts,
                    occurrence_utc_ticks=excluded.occurrence_utc_ticks,next_utc_ticks=excluded.next_utc_ticks,
                    shown=excluded.shown,revision=excluded.revision
                """,
                ("$id", id), ("$frequency", (int)schedule.Frequency), ("$day", schedule.Date.DayNumber),
                ("$minute", schedule.Time.Ticks / TimeSpan.TicksPerMinute), ("$interval", schedule.IntervalMinutes),
                ("$max", schedule.MaxAlerts), ("$occurrence", value.OccurrenceUtc.UtcTicks), ("$next", value.NextUtc.UtcTicks),
                ("$shown", value.Shown), ("$revision", value.Revision.ToString()));
            return save.ExecuteNonQuery() == 1;
        });
    }
}

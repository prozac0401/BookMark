using WorkBookmark.Core;
using WorkBookmark.Storage;

internal sealed partial class PolicyStorageSuite
{
    private static BookmarkReminder Reminder(Guid id, ReminderFrequency frequency = ReminderFrequency.Daily, int max = 3) =>
        ReminderPolicy.Create(id, new(frequency, new(2032, 3, 8), new(9, 45), 15, max),
            new DateTimeOffset(2032, 3, 8, 9, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc);

    private void ReminderMigration()
    {
        string path = Db();
        Bookmark[] before;
        StickerLayout layout;
        using (var setup = new SqliteBookmarkRepository(path))
        {
            var item = setup.UpsertCapture(FileTarget()).Bookmark;
            var folder = setup.CreateFolder("기존 폴더");
            setup.SetParent(item.Id, folder.Id);
            setup.UpdateNote(item.Id, "이어 할 일");
            setup.RecordResume(item.Id, ResultCode.PositionRestored);
            layout = new(item.Id, "monitor", 27, 38, 470, 200, ParentId: folder.Id);
            setup.SaveStickerLayout(layout);
            before = setup.ListActive().ToArray();
        }
        using (var db = OpenSqlite(path))
        {
            using var downgrade = db.CreateCommand();
            downgrade.CommandText = "DROP TRIGGER remove_deleted_reminder; DROP TABLE bookmark_reminders; PRAGMA user_version=9;";
            downgrade.ExecuteNonQuery();
        }
        static void VerifyOld(string database)
        {
            using var db = OpenSqlite(database);
            using var check = db.CreateCommand();
            check.CommandText = "PRAGMA user_version";
            Check(Convert.ToInt32(check.ExecuteScalar()) == 9, "Version 9 is intact.");
            check.CommandText = "SELECT count(*) FROM sqlite_master WHERE name IN ('remove_deleted_reminder','bookmark_reminders')";
            Check(Convert.ToInt32(check.ExecuteScalar()) == 0, "No partial reminder schema was published.");
        }
        Fails(() =>
        {
            using var ignored = new SqliteBookmarkRepository(path, op => { if (op == "migration") throw new IOException(); });
        }, ResultCode.PersistenceFailed);
        VerifyOld(path);
        VerifyOld(Directory.GetFiles(_root, Path.GetFileName(path) + ".pre-migration-*.bak").Single());
        using (var upgraded = new SqliteBookmarkRepository(path))
        {
            Check(upgraded.ListActive().SequenceEqual(before) && upgraded.GetStickerLayouts().Single() == layout &&
                upgraded.ListReminders().Count == 0 && !upgraded.CanUndo, "Retry preserves metadata, order, notes and layout.");
        }
        using (var db = OpenSqlite(path))
        {
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA user_version";
            Check(Convert.ToInt32(command.ExecuteScalar()) == 10, "Migration advances to version 10.");
            command.CommandText = "DROP TRIGGER remove_deleted_reminder";
            command.ExecuteNonQuery();
        }
        Fails(() => { using var ignored = new SqliteBookmarkRepository(path); }, ResultCode.PersistenceFailed);
    }

    private void ReminderPersistence()
    {
        string path = Db();
        BookmarkReminder weekly, exhausted;
        using (var repo = new SqliteBookmarkRepository(path))
        {
            var first = repo.UpsertCapture(FileTarget("first")).Bookmark;
            var second = repo.UpsertCapture(FileTarget("second")).Bookmark;
            var initial = Reminder(first.Id, ReminderFrequency.Weekly);
            weekly = ReminderPolicy.Alert(initial, initial.NextUtc.AddTicks(3), TimeZoneInfo.Utc)!;
            var once = Reminder(second.Id, ReminderFrequency.Once, 1);
            exhausted = ReminderPolicy.Alert(once, once.NextUtc, TimeZoneInfo.Utc)!;
            Check(repo.TrySetReminder(first.Id, null, initial) && repo.TrySetReminder(first.Id, initial.Revision, weekly) &&
                repo.TrySetReminder(second.Id, null, exhausted), "Recording an alert is a durable state transition.");
        }
        using (var repo = new SqliteBookmarkRepository(path))
        {
            Check(repo.ListReminders().SequenceEqual([weekly, exhausted]), "Exact retry ticks and exhausted one-time state persist.");
            var next = ReminderPolicy.Complete(weekly, weekly.NextUtc, TimeZoneInfo.Utc)!;
            Check(repo.TrySetReminder(weekly.BookmarkId, weekly.Revision, next) &&
                repo.TrySetReminder(exhausted.BookmarkId, exhausted.Revision, null) && !repo.CanUndo,
                "Completing or cancelling reminders never displaces bookmark undo history.");
        }
        using var reopened = new SqliteBookmarkRepository(path);
        var saved = reopened.ListReminders().Single();
        Check(saved.Shown == 0 && saved.NextUtc == weekly.OccurrenceUtc.AddDays(7) && saved.Schedule == weekly.Schedule,
            "Only the next weekly occurrence remains.");
    }

    private void ReminderConcurrency()
    {
        string path = Db();
        using var left = new SqliteBookmarkRepository(path);
        using var right = new SqliteBookmarkRepository(path);
        Guid id = left.UpsertCapture(FileTarget()).Bookmark.Id;
        var initial = Reminder(id);
        Check(left.TrySetReminder(id, null, initial) && !right.TrySetReminder(id, null, Reminder(id)), "One schedule per bookmark.");
        var a = ReminderPolicy.Alert(initial, initial.NextUtc, TimeZoneInfo.Utc)!;
        var b = ReminderPolicy.Alert(initial, initial.NextUtc, TimeZoneInfo.Utc)!;
        bool wonA = false, wonB = false;
        Parallel.Invoke(() => wonA = left.TrySetReminder(id, initial.Revision, a), () => wonB = right.TrySetReminder(id, initial.Revision, b));
        Check(wonA != wonB && !left.TrySetReminder(id, initial.Revision, null) && right.ListReminders().Single() == (wonA ? a : b),
            "A single alert wins, and a stale dismissal cannot cancel the winner.");
    }

    private void ReminderValidation()
    {
        string? fail = null;
        using var repo = new SqliteBookmarkRepository(Db(), op => { if (op == fail) throw new IOException(); });
        Guid id = repo.UpsertCapture(FileTarget()).Bookmark.Id;
        Guid folder = repo.CreateFolder("폴더").Id;
        Guid missing = Guid.NewGuid();
        var original = Reminder(id);
        Check(!repo.TrySetReminder(folder, null, Reminder(folder)) && !repo.TrySetReminder(missing, null, Reminder(missing)) &&
            repo.GetSummary(missing) is null && repo.TrySetReminder(id, null, original), "Only existing, active leaf bookmarks are eligible.");
        var edited = Reminder(id, ReminderFrequency.Weekly);
        foreach (var invalid in new[] { original, Reminder(missing), edited with { Shown = 6 },
            edited with { Schedule = edited.Schedule with { IntervalMinutes = 0 } }, edited with { NextUtc = edited.OccurrenceUtc.AddTicks(-1) } })
            Fails(() => repo.TrySetReminder(id, original.Revision, invalid), ResultCode.InvalidRequest);
        fail = "reminder";
        Fails(() => repo.TrySetReminder(id, original.Revision, edited), ResultCode.PersistenceFailed);
        Fails(() => repo.TrySetReminder(id, original.Revision, null), ResultCode.PersistenceFailed);
        fail = "delete";
        Fails(() => repo.SoftDelete(id), ResultCode.PersistenceFailed);
        Check(repo.ListReminders().Single() == original && repo.Get(id)!.DeletedAtUtc is null, "Failures roll back both reminder and bookmark.");
    }

    private void ReminderDeletion()
    {
        using var repo = new SqliteBookmarkRepository(Db());
        Guid id = repo.UpsertCapture(FileTarget()).Bookmark.Id;
        Check(repo.TrySetReminder(id, null, Reminder(id)), "Initial schedule created.");
        repo.SoftDelete(id);
        Check(repo.ListReminders().Count == 0 && !repo.TrySetReminder(id, null, Reminder(id)), "A deleted row cannot trigger or accept a new reminder.");
        repo.Undo();
        Check(repo.Get(id)!.DeletedAtUtc is null && repo.ListReminders().Count == 0, "Undoing a deletion does not revive its notifications.");
        repo.SoftDelete(id);
        repo.Restore(id);
        Check(repo.TrySetReminder(id, null, Reminder(id)), "Restore accepts a new schedule.");
        repo.Undo();
        repo.UpsertCapture(FileTarget());
        Check(repo.ListReminders().Count == 0, "Undoing restore also removes the reminder before recapture.");
        Guid added = repo.UpsertCapture(FileTarget("new")).Bookmark.Id;
        Check(repo.TrySetReminder(added, null, Reminder(added)), "New bookmark accepts a schedule.");
        repo.Undo();
        Check(repo.Get(added) is null && repo.ListReminders().Count == 0, "Undoing capture removes the reminder by foreign key.");
    }
}

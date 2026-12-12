using System.Diagnostics;
using System.Reflection;
using WorkBookmark.App;
using WorkBookmark.Core;
using WorkBookmark.Storage;

namespace WorkBookmark.Desktop.Tests;

internal static class ReminderRuntimeChecks
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, Private)!.GetValue(instance)!;
    private static Task Invoke(BookmarkApplicationContext context, string method, params object[] args) =>
        (Task)typeof(BookmarkApplicationContext).GetMethod(method, Private)!.Invoke(context, args)!;
    private static void Until(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(20)) { Application.DoEvents(); Thread.Sleep(5); }
        if (!condition()) throw new TimeoutException("Reminder action timed out.");
    }
    private static void Pump(Task task)
    {
        Until(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }
    private static Form? Popup(BookmarkApplicationContext context) => Field<Form?>(context, "_reminderPopup");
    private static void Idle(BookmarkApplicationContext context) =>
        Until(() => Field<SemaphoreSlim>(context, "_reminderGate").CurrentCount == 1);

    private static bool MatchesBothViews(BookmarkApplicationContext context, Guid id, string? expected)
    {
        var recent = Field<Form>(context, "_recent");
        var hint = (Func<Guid, string?>)recent.GetType().GetProperty("ReminderHint", Private)!.GetValue(recent)!;
        var manager = Field<object>(context, "_stickers");
        var forms = (IEnumerable<Form>)manager.GetType().GetProperty("Forms", Private)!.GetValue(manager)!;
        var sticker = forms.Single(form => ((Bookmark)form.GetType().GetProperty("Bookmark")!.GetValue(form)!).Id == id);
        var bell = Field<Control>(sticker, "_reminderBell");
        return hint(id) == expected && bell.Visible == (expected is not null) &&
            Field<ToolTip>(sticker, "_tooltip").GetToolTip(bell) == (expected ?? "");
    }

    private static string NextTime(BookmarkReminder value)
    {
        var local = value.NextUtc.ToLocalTime();
        return $"다음 알림 · {local.Year}. {local.Month}. {local.Day}. ({"일월화수목금토"[(int)local.DayOfWeek]}) {local.Hour:00}:{local.Minute:00}";
    }

    internal static void Run(Action<bool, string> assert)
    {
        var folder = Directory.CreateTempSubdirectory("WorkBookmark-Reminders-");
        try { Check(folder.FullName, assert); }
        finally { folder.Delete(recursive: true); }
    }

    private static void Check(string directory, Action<bool, string> assert)
    {
        (UserSettings.Default with
        {
            DisplayMode = BookmarkDisplayMode.Stickers, IntroShown = true,
            StickerPresentationVersion = UserSettings.CurrentStickerPresentationVersion,
            CaptureHotkey = new Hotkey(7, (int)Keys.F15), RecentHotkey = new Hotkey(7, (int)Keys.F16)
        }).Save(directory);
        string db = Path.Combine(directory, "bookmarks.db");
        string release = Path.Combine(directory, "release-worker");
        File.WriteAllText(release, "ready");
        var now = DateTimeOffset.UtcNow;
        var yesterday = DateOnly.FromDateTime(now.LocalDateTime).AddDays(-1);
        var once = new ReminderSchedule(ReminderFrequency.Once, yesterday, new TimeOnly(9, 0), 10, 2);
        // The project test executable's child exchanges frames only. Never open a real document.
        Bookmark first, second;
        bool failNextAlert = false;
        using (var repo = new SqliteBookmarkRepository(db, operation =>
        {
            if (!failNextAlert || operation != "reminder") return;
            failNextAlert = false;
            throw new IOException("Synthetic failure claiming one reminder");
        }))
        using (var worker = new WorkerClient(Environment.ProcessPath!, ["--sticker-worker", release]))
        {
            first = repo.UpsertCapture(new CapturedTarget(TargetKind.File, Path.Combine(directory, "정산.xlsx"))).Bookmark;
            second = repo.UpsertCapture(NotepadSnapshotPolicy.Create("회의록", "private body", 1, 3, true)).Bookmark;
            repo.UpdateNote(second.Id, "private note");
            repo.TrySetReminder(first.Id, null, ReminderPolicy.Create(first.Id, once, now.AddDays(-3), TimeZoneInfo.Local));
            var local = now.LocalDateTime.AddHours(-4);
            var daily = once with { Frequency = ReminderFrequency.Daily, Time = new TimeOnly(local.Hour, local.Minute) };
            repo.TrySetReminder(second.Id, null, ReminderPolicy.Create(second.Id, daily, now.AddDays(-3), TimeZoneInfo.Local));
            failNextAlert = true;
            using var context = new BookmarkApplicationContext(repo, worker, directory);
            Until(() => Popup(context)?.Visible == true);
            Field<System.Windows.Forms.Timer>(context, "_reminderTimer").Stop();
            var popup = Popup(context)!;
            var list = Field<ListBox>(popup, "_items");
            assert(list.Items.Count == 1 && repo.ListReminders().Count(row => row.Shown == 0) == 1,
                "RA12 a failed claim stays due for retry without suppressing other alerts or consuming a count");
            Pump(Invoke(context, "CheckRemindersAsync", DateTimeOffset.UtcNow));
            var titles = list.Items.Cast<object>().Select(list.GetItemText).ToArray();
            assert(list.Items.Count == 2 && list.ClientSize.Height >= 2 * list.ItemHeight &&
                titles.ToHashSet().SetEquals([first.DisplayName, second.DisplayName]) &&
                repo.ListReminders().All(row => row.Shown == 1),
                "RA01 startup combines overdue alerts in one title-only window and persists one claim per item");
            var snapshot = repo.ListReminders();
            Pump(Invoke(context, "CheckRemindersAsync", DateTimeOffset.UtcNow));
            assert(snapshot.SequenceEqual(repo.ListReminders()), "RA02 an immediate timer tick cannot claim the same alert again");
            var automatic = snapshot.Single(row => row.BookmarkId == second.Id);
            string? preview = null;
            Edit(context, second, editor =>
            {
                preview = Field<Label>(editor, "_preview").Text;
                Field<Button>(editor, "_save").PerformClick();
            });
            assert(preview == NextTime(automatic) && snapshot.SequenceEqual(repo.ListReminders()) &&
                Popup(context) == popup && list.Items.Count == 2 && MatchesBothViews(context, second.Id, preview),
                "RA20 saving an unchanged daily reminder keeps the actual retry, claim, revision, popup and bells");
            list.SelectedIndex = Array.IndexOf(titles, second.DisplayName);
            Field<Button>(popup, "_later").PerformClick();
            Idle(context);
            var snoozed = repo.ListReminders().Single(row => row.BookmarkId == second.Id);
            Edit(context, second, editor =>
            {
                preview = Field<Label>(editor, "_preview").Text;
                Field<Button>(editor, "_save").PerformClick();
            });
            var tray = Field<ToolStripMenuItem>(context, "_pendingAlerts");
            assert(snoozed.Shown == 1 && snoozed.Revision != automatic.Revision && preview == NextTime(snoozed) &&
                repo.ListReminders().Single(row => row.BookmarkId == second.Id) == snoozed &&
                MatchesBothViews(context, second.Id, preview) && tray.Available && list.Items.Count == 1,
                "RA21 saving after snooze retains the same pending daily attempt without reopening the popup");
            tray.PerformClick();
            list.SelectedIndex = list.FindStringExact(second.DisplayName);
            Field<Button>(popup, "_done").PerformClick();
            Idle(context);
            var completed = repo.ListReminders().Single(row => row.BookmarkId == second.Id);
            assert(completed.Shown == 0 && completed.NextUtc > now && list.Items.Count == 1 &&
                list.GetItemText(list.SelectedItem) == first.DisplayName,
                "RA03 completing a daily occurrence advances only that bookmark and retains the other alert");
            assert(MatchesBothViews(context, second.Id, NextTime(completed)),
                "RA13 completing a daily reminder updates both bells to the next local occurrence");
            var before = DateTimeOffset.UtcNow;
            Field<Button>(popup, "_later").PerformClick();
            Idle(context);
            var later = repo.ListReminders().Single(row => row.BookmarkId == first.Id);
            assert(Popup(context) is null && later.Shown == 1 && later.NextUtc >= before.AddMinutes(10),
                "RA04 snooze closes this popup and persists a retry without charging an extra attempt");
            assert(MatchesBothViews(context, first.Id, NextTime(later)),
                "RA14 snoozing updates the sticker and list to the actual retry rather than the original time");
        }

        using var reopened = new SqliteBookmarkRepository(db);
        using var nextWorker = new WorkerClient(Environment.ProcessPath!, ["--sticker-worker", release]);
        using var next = new BookmarkApplicationContext(reopened, nextWorker, directory);
        Pump(Invoke(next, "CheckRemindersAsync", DateTimeOffset.UtcNow));
        Field<System.Windows.Forms.Timer>(next, "_reminderTimer").Stop();
        var pending = Field<ToolStripMenuItem>(next, "_pendingAlerts");
        assert(Popup(next) is null && pending.Available, "RA05 restart restores unconfirmed items to the tray without duplicating alerts");
        pending.PerformClick();
        assert(Popup(next) is { Visible: true } trayPopup && Field<ListBox>(trayPopup, "_items").Focused,
            "RA06 the tray reopens an outstanding alert and focuses the reminder list on demand");
        Popup(next)!.Close();
        var retry = reopened.ListReminders().Single(row => row.BookmarkId == first.Id);
        var manager = Field<object>(next, "_stickers");
        Until(() => ((IEnumerable<Form>)manager.GetType().GetProperty("Forms", Private)!.GetValue(manager)!).Count(form => form.Visible) == 2);
        assert(MatchesBothViews(next, first.Id, NextTime(retry)), "RA15 a persisted retry has the same bell hint after restart");
        string? beforeClaim = null, afterClaim = null;
        Edit(next, first, editor =>
        {
            var preview = Field<Label>(editor, "_preview");
            beforeClaim = preview.Text;
            Pump(Invoke(next, "CheckRemindersAsync", retry.NextUtc));
            afterClaim = preview.Text;
            Field<Button>(editor, "_save").PerformClick();
        });
        assert(beforeClaim == NextTime(retry) && afterClaim == "다음 알림 없음 · 마지막 알림 미확인" && pending.Available,
            "RA22 an alert firing while the editor is open updates its preview and survives an unchanged save");
        var last = Popup(next)!;
        var items = Field<ListBox>(last, "_items");
        items.SelectedIndex = items.FindStringExact(first.DisplayName);
        assert(!Field<Button>(last, "_later").Visible &&
            reopened.ListReminders().Single(row => row.BookmarkId == first.Id) is { Shown: 2, NextUtc: var deadline } &&
            deadline == DateTimeOffset.MaxValue, "RA07 the final one-time alert has no snooze or future automatic retry");
        assert(MatchesBothViews(next, first.Id, "다음 알림 없음 · 마지막 알림 미확인"),
            "RA16 the last unconfirmed alert never formats a sentinel as a real alarm time");
        Field<Button>(last, "_open").PerformClick();
        Until(() => reopened.Get(first.Id)?.LastResumeResult == ResultCode.PositionRestored);
        Until(() => !Field<bool>(next, "_operationInFlight"));
        assert(reopened.ListReminders().All(row => row.BookmarkId != first.Id),
            "RA08 opening acknowledges a one-time alert and routes through the normal resume worker");
        assert(MatchesBothViews(next, first.Id, null), "RA17 acknowledging a one-time alert clears both bells");

        Edit(next, first, editor =>
        {
            Field<RadioButton>(editor, "_weekly").Checked = true;
            Field<ComboBox>(editor, "_weekday").SelectedIndex = 2;
            Field<Button>(editor, "_save").PerformClick();
        });
        var weekly = reopened.ListReminders().Single(row => row.BookmarkId == first.Id);
        assert(weekly.Schedule is { Frequency: ReminderFrequency.Weekly, Date.DayOfWeek: DayOfWeek.Wednesday,
                IntervalMinutes: 10, MaxAlerts: 3 } && weekly.Shown == 0,
            "RA09 the actual editor saves a weekly schedule with the recommended defaults");
        assert(MatchesBothViews(next, first.Id, NextTime(weekly)), "RA18 a newly saved weekly schedule immediately appears in both views");
        var replacement = ReminderPolicy.Create(first.Id, weekly.Schedule with { IntervalMinutes = 25 },
            DateTimeOffset.UtcNow, TimeZoneInfo.Local);
        Edit(next, first, editor =>
        {
            reopened.TrySetReminder(first.Id, weekly.Revision, replacement);
            Field<NumericUpDown>(editor, "_interval").Value = 35;
            Field<Button>(editor, "_save").PerformClick();
        });
        assert(reopened.ListReminders().Single(row => row.BookmarkId == first.Id) == replacement &&
            MatchesBothViews(next, first.Id, NextTime(replacement)),
            "RA23 a stale editor changing the retry interval cannot overwrite a newer schedule");
        Edit(next, first, editor => Field<Button>(editor, "_remove").PerformClick());
        assert(!reopened.ListReminders().Any(row => row.BookmarkId == first.Id),
            "RA10 removing a schedule from the editor clears the persisted reminder");
        assert(MatchesBothViews(next, first.Id, null), "RA19 removing a schedule clears both bells without a reload");
        var old = reopened.ListReminders().Single();
        reopened.SoftDelete(second.Id);
        Pump(Invoke(next, "CheckRemindersAsync", old.NextUtc));
        assert(Popup(next) is null && !pending.Available && reopened.ListReminders().Count == 0,
            "RA11 a deleted target cannot raise another alert from a stale in-memory schedule");
    }

    private static void Edit(BookmarkApplicationContext context, Bookmark item, Action<Form> action)
    {
        using var timer = new System.Windows.Forms.Timer { Interval = 40 };
        timer.Tick += (_, _) =>
        {
            var editor = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.GetType().Name == "ReminderEditorForm");
            if (editor is null) return;
            timer.Stop();
            action(editor);
            if (editor.DialogResult == DialogResult.None) editor.Close();
        };
        timer.Start();
        Pump(Invoke(context, "EditReminderAsync", item));
    }
}

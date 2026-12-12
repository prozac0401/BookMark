using System.ComponentModel;
using System.Reflection;
using WorkBookmark.App;
using WorkBookmark.Core;

namespace WorkBookmark.Desktop.Tests;

internal static class ReminderEditorChecks
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly Assembly App = typeof(BookmarkApplicationContext).Assembly;
    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Instance)!.GetValue(owner)!;
    private static ReminderSchedule? Result(Form form) => (ReminderSchedule?)form.GetType().GetProperty("Schedule", Instance)!.GetValue(form);

    private static Form Editor(BookmarkReminder? existing = null)
    {
        var form = (Form)Activator.CreateInstance(App.GetType("WorkBookmark.App.UI.ReminderEditorForm")!,
            Instance, null, ["보고서 & 검토", existing], null)!;
        form.Show();
        Application.DoEvents();
        return form;
    }

    internal static void Run(Action<bool, string> assert)
    {
        using (var daily = Editor())
        {
            assert(daily.AcceptButton == Field<Button>(daily, "_save") && daily.CancelButton == Field<Button>(daily, "_cancel") &&
                Field<RadioButton>(daily, "_daily").Checked && !Field<Panel>(daily, "_details").Visible &&
                !Field<Button>(daily, "_remove").Visible && Field<Label>(daily, "_preview").Text.Contains("09:00"),
                "RE01 a new reminder opens with a compact daily preview and no removal action");
            Field<Button>(daily, "_save").PerformClick();
            assert(daily.DialogResult == DialogResult.OK && Result(daily) is
                { Frequency: ReminderFrequency.Daily, Time: { Hour: 9, Minute: 0 }, IntervalMinutes: 10, MaxAlerts: 3 },
                "RE02 saving the defaults schedules 09:00 daily, 10 minutes apart, three alerts including the first");
        }
        using (var weekly = Editor())
        {
            Field<RadioButton>(weekly, "_weekly").Checked = true;
            var weekday = Field<ComboBox>(weekly, "_weekday");
            assert(weekday.Visible && weekday.Text == "월요일" && !Field<DateTimePicker>(weekly, "_date").Visible,
                "RE03 weekly shows only the day selector and time, with Monday first");
            weekday.SelectedIndex = 6;
            Field<DateTimePicker>(weekly, "_time").Value = DateTime.Today.AddHours(15).AddMinutes(45);
            var details = Field<Panel>(weekly, "_details");
            var toggle = Field<Button>(weekly, "_toggle");
            var gap = Field<NumericUpDown>(weekly, "_interval");
            var total = Field<NumericUpDown>(weekly, "_limit");
            var save = Field<Button>(weekly, "_save");
            toggle.PerformClick();
            assert(details.Visible && details.Bottom <= save.Top && save.Bottom <= weekly.ClientSize.Height &&
                gap.Minimum == 1 && gap.Maximum == 120 && total.Minimum == 1 && total.Maximum == 5,
                "RE04 expanded retry controls stay above the buttons and constrain the interval and total");
            total.Value = 1;
            assert(!gap.Enabled, "RE05 one alert disables its unused retry interval");
            total.Value = 5;
            gap.Value = 30;
            toggle.PerformClick();
            save.PerformClick();
            assert(!details.Visible && Result(weekly) is { Frequency: ReminderFrequency.Weekly, Date.DayOfWeek: DayOfWeek.Sunday,
                Time: { Hour: 15, Minute: 45 }, IntervalMinutes: 30, MaxAlerts: 5 },
                "RE06 Sunday, 24-hour time and custom retry settings survive collapsing the controls");
        }
        var once = new ReminderSchedule(ReminderFrequency.Once, DateOnly.FromDateTime(DateTime.Today.AddDays(2)), new TimeOnly(16, 20), 17, 4);
        var reminder = ReminderPolicy.Create(Guid.NewGuid(), once, DateTimeOffset.UtcNow, TimeZoneInfo.Local);
        using (var edit = Editor(reminder))
        {
            var date = Field<DateTimePicker>(edit, "_date");
            var save = Field<Button>(edit, "_save");
            date.Value = DateTime.Today.AddDays(-1);
            save.PerformClick();
            assert(date.Visible && !save.Enabled && edit.DialogResult == DialogResult.None,
                "RE07 a past one-time reminder cannot be saved");
            date.Value = once.Date.ToDateTime(TimeOnly.MinValue);
            save.PerformClick();
            assert(Result(edit) == once, "RE08 editing a one-time schedule retains the date, time and hidden retry values");
        }
        using (var edit = Editor(reminder))
        {
            Field<Button>(edit, "_remove").PerformClick();
            assert(edit.DialogResult == DialogResult.OK && Result(edit) is null, "RE09 removal explicitly applies an empty schedule");
        }
        using (var edit = Editor(reminder))
        {
            Field<Button>(edit, "_cancel").PerformClick();
            assert(edit.DialogResult == DialogResult.Cancel, "RE10 cancelling does not apply a schedule or removal");
        }
        MenuChecks(assert);
        PendingChecks(assert);
    }

    private static void PendingChecks(Action<bool, string> assert)
    {
        var zone = TimeZoneInfo.Local;
        var now = DateTimeOffset.UtcNow;
        var weekly = new ReminderSchedule(ReminderFrequency.Weekly,
            DateOnly.FromDateTime(now.LocalDateTime).AddDays(-21), new TimeOnly(9, 0));
        var initial = ReminderPolicy.Create(Guid.NewGuid(), weekly, now.AddDays(-24), zone);
        var first = ReminderPolicy.Alert(initial, initial.NextUtc, zone)!;
        var later = ReminderPolicy.Snooze(first, initial.NextUtc.AddMinutes(2), zone)!;
        using (var edit = Editor(later))
        {
            var day = Field<ComboBox>(edit, "_weekday");
            int weekday = day.SelectedIndex;
            var preview = Field<Label>(edit, "_preview");
            string original = preview.Text;
            var local = later.NextUtc.ToLocalTime();
            assert(original.Contains($"{local.Year}. {local.Month}. {local.Day}.") && original.EndsWith($"{local:HH:mm}"),
                "RE15 a weekly reminder previews the stored snooze with its original calendar anchor");
            day.SelectedIndex = (weekday + 1) % 7;
            assert(preview.Text != original, "RE16 changing only the weekday previews a new occurrence");
            day.SelectedIndex = weekday;
            var gap = Field<NumericUpDown>(edit, "_interval");
            gap.Value++;
            assert(preview.Text != original, "RE17 a retry interval edit is a real schedule change");
            gap.Value--;
            Field<Button>(edit, "_save").PerformClick();
            assert(preview.Text == original && Result(edit) == weekly,
                "RE18 reverting all weekly edits recovers the retry and keeps the original start date");
        }
        var expired = initial with { Schedule = weekly with { Frequency = ReminderFrequency.Once, MaxAlerts = 1 } };
        using (var edit = Editor(ReminderPolicy.Alert(expired, expired.NextUtc, zone)))
        {
            var preview = Field<Label>(edit, "_preview");
            var save = Field<Button>(edit, "_save");
            assert(save.Enabled && preview.Text == "다음 알림 없음 · 마지막 알림 미확인",
                "RE19 an unconfirmed final one-time alert has no invented next date in the editor");
            Field<NumericUpDown>(edit, "_limit").Value = 2;
            assert(!save.Enabled, "RE20 modifying an expired one-time alert still requires a new future time");
        }
    }

    private static void MenuChecks(Action<bool, string> assert)
    {
        var now = DateTimeOffset.UtcNow;
        var target = new CapturedTarget(TargetKind.File, @"C:\synthetic\report.txt");
        var file = new Bookmark(Guid.NewGuid(), target, target.Path, "보고서", "", now, now, 2, null, null, null, null);
        var folder = file with { Id = Guid.NewGuid(), Target = new(TargetKind.BookmarkFolder, ""), DisplayName = "분류", CaptureSequence = 1 };
        Bookmark[] records = [file, folder];
        var requests = new List<Guid>();
        string? summary = "매일 09:00";
        void Wire(object owner)
        {
            owner.GetType().GetProperty("ReminderSummary", Instance)!.SetValue(owner, (Func<Guid, string?>)(id => id == file.Id ? summary : null));
            owner.GetType().GetEvent("ReminderRequested", Instance)!.GetAddMethod(true)!.Invoke(owner, [(Action<Bookmark>)(value => requests.Add(value.Id))]);
        }
        static ToolStripMenuItem Reminder(Form owner)
        {
            var menu = Field<ContextMenuStrip>(owner, "_menu");
            typeof(ToolStripDropDown).GetMethod("OnOpening", Instance)!.Invoke(menu, [new CancelEventArgs()]);
            return menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "업무 알림…");
        }
        Func<string, Task<SearchResults>> load = _ => Task.FromResult(new SearchResults(records, false));
        using var recent = (Form)Activator.CreateInstance(App.GetType("WorkBookmark.App.UI.RecentForm")!, load)!;
        Wire(recent);
        ((Task)recent.GetType().GetMethod("OpenAsync")!.Invoke(recent, null)!).GetAwaiter().GetResult();
        var list = Field<ListBox>(recent, "_items");
        list.SelectedItem = file;
        var action = Reminder(recent);
        action.PerformClick();
        assert(action.Available && action.ShortcutKeyDisplayString == summary && action.AccessibleDescription?.Contains("매일 09:00") == true &&
            requests.SequenceEqual([file.Id]),
            "RE11 the recent menu shows the current schedule and targets exactly the selected bookmark");
        list.SelectedItem = folder;
        assert(!Reminder(recent).Available, "RE12 virtual folders have no recent-list reminder action");

        Func<Task<(IReadOnlyList<Bookmark>, IReadOnlyList<StickerLayout>)>> stickers =
            () => Task.FromResult<(IReadOnlyList<Bookmark>, IReadOnlyList<StickerLayout>)>((records, []));
        var type = App.GetType("WorkBookmark.App.StickerManager")!;
        using var manager = (IDisposable)Activator.CreateInstance(type, Instance, null,
            [stickers, (Action<IReadOnlyList<StickerLayout>>)(_ => { }), (Action<string>)(_ => { })], null)!;
        ((Task)type.GetMethod("SetEnabledAsync", Instance)!.Invoke(manager, [true, false])!).GetAwaiter().GetResult();
        Wire(manager);
        var forms = ((IEnumerable<Form>)type.GetProperty("Forms", Instance)!.GetValue(manager)!).ToArray();
        Form View(Bookmark item) => forms.Single(form => ((Bookmark)form.GetType().GetProperty("Bookmark")!.GetValue(form)!).Id == item.Id);
        var sticker = View(file);
        var command = Reminder(sticker);
        command.PerformClick();
        assert(command.Available && command.ShortcutKeyDisplayString == summary && requests.SequenceEqual([file.Id, file.Id]) &&
            !Reminder(View(folder)).Available, "RE13 sticker menus route the same bookmark identity and exclude virtual folders");
        summary = null;
        sticker.GetType().GetMethod("SetBusy", Instance)!.Invoke(sticker, [true]);
        command = Reminder(sticker);
        command.PerformClick();
        assert(!command.Enabled && string.IsNullOrEmpty(command.ShortcutKeyDisplayString) && requests.Count == 2,
            "RE14 reopening a busy sticker menu clears a removed schedule and cannot start editing");
    }
}

using System.Globalization;
using WorkBookmark.Core;

namespace WorkBookmark.App.UI;

internal sealed class ReminderEditorForm : Form
{
    private static readonly CultureInfo Korean = CultureInfo.GetCultureInfo("ko-KR");
    private readonly RadioButton _daily = FrequencyButton("매일");
    private readonly RadioButton _weekly = FrequencyButton("매주");
    private readonly RadioButton _once = FrequencyButton("한 번");
    private readonly Label _timeLabel = new() { Text = "알림 시각 (24시간)", TextAlign = ContentAlignment.MiddleLeft };
    private readonly ComboBox _weekday = new() { AccessibleName = "알림 요일", DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly DateTimePicker _date = new() { AccessibleName = "알림 날짜", Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy. MM. dd." };
    private readonly DateTimePicker _time = new() { AccessibleName = "알림 시각 (24시간)", Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true };
    private readonly Label _preview = new() { TextAlign = ContentAlignment.MiddleLeft, AccessibleRole = AccessibleRole.StatusBar };
    private readonly Button _toggle = new() { FlatStyle = FlatStyle.Flat, ForeColor = UiStyle.Accent, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Panel _details = new() { Visible = false };
    private readonly NumericUpDown _interval = new() { AccessibleName = "다시 알림 간격 (분)", Minimum = 1, Maximum = 120 };
    private readonly NumericUpDown _limit = new() { AccessibleName = "최초 알림을 포함한 총 횟수", Minimum = 1, Maximum = 5 };
    private readonly Button _save = new() { Text = "저장", BackColor = UiStyle.Accent, ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
    private readonly Button _cancel = new() { Text = "취소", DialogResult = DialogResult.Cancel };
    private readonly Button _remove = new() { Text = "알림 해제", FlatStyle = FlatStyle.Flat, ForeColor = Color.Firebrick };
    private BookmarkReminder? _existing;
    private bool _expanded;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal ReminderSchedule? Schedule { get; private set; }

    internal static void UpdateMenu(ToolStripMenuItem menu, Bookmark? bookmark, Func<Guid, string?>? summary)
    {
        menu.Visible = bookmark is { IsFolder: false, DeletedAtUtc: null };
        string? current = menu.Available && bookmark is not null ? summary?.Invoke(bookmark.Id) : null;
        menu.ShortcutKeyDisplayString = current ?? "";
        menu.AccessibleDescription = current is null ? "새 알림 설정" : $"{current} 알림 변경 또는 해제";
    }

    internal ReminderEditorForm(string title, BookmarkReminder? reminder)
    {
        _existing = reminder;
        var existing = reminder?.Schedule;
        UiStyle.Apply(this);
        Text = "업무 알림";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        TopMost = true;
        ClientSize = new Size(384, 262);
        var heading = new Label { Text = title, UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        heading.SetBounds(18, 12, 348, 26);
        _daily.SetBounds(18, 46, 116, 34);
        _weekly.SetBounds(134, 46, 116, 34);
        _once.SetBounds(250, 46, 116, 34);
        _timeLabel.SetBounds(18, 96, 206, 28);
        _weekday.SetBounds(18, 96, 206, 28);
        _date.SetBounds(18, 96, 206, 28);
        _time.SetBounds(236, 96, 130, 28);
        _preview.SetBounds(18, 132, 348, 26);
        _toggle.SetBounds(12, 164, 354, 32);
        _details.SetBounds(18, 202, 348, 44);
        var gap = new Label { Text = "간격", TextAlign = ContentAlignment.MiddleLeft };
        var minutes = new Label { Text = "분", TextAlign = ContentAlignment.MiddleLeft };
        var total = new Label { Text = "총", TextAlign = ContentAlignment.MiddleLeft };
        var count = new Label { Text = "회 (첫 알림 포함)", TextAlign = ContentAlignment.MiddleLeft };
        gap.SetBounds(0, 0, 40, 28);
        _interval.SetBounds(42, 0, 64, 28);
        minutes.SetBounds(110, 0, 28, 28);
        total.SetBounds(148, 0, 24, 28);
        _limit.SetBounds(174, 0, 48, 28);
        count.SetBounds(228, 0, 120, 28);
        _details.Controls.AddRange([gap, _interval, minutes, total, _limit, count]);
        _remove.SetBounds(12, 210, 102, 34);
        _cancel.SetBounds(174, 210, 90, 34);
        _save.SetBounds(276, 210, 90, 34);
        _remove.Visible = existing is not null;
        _remove.FlatAppearance.BorderSize = _save.FlatAppearance.BorderSize = _toggle.FlatAppearance.BorderSize = 0;
        _save.FlatAppearance.MouseOverBackColor = _save.FlatAppearance.MouseDownBackColor = UiStyle.Accent;
        _remove.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        _cancel.Anchor = _save.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        Controls.AddRange([heading, _daily, _weekly, _once, _timeLabel, _weekday, _date, _time, _preview, _toggle, _details, _cancel, _save, _remove]);
        AcceptButton = _save;
        CancelButton = _cancel;

        var now = DateTime.Now;
        var time = existing?.Time ?? new TimeOnly(9, 0);
        _time.Value = now.Date.Add(time.ToTimeSpan());
        _date.Value = existing?.Frequency == ReminderFrequency.Once
            ? existing.Date.ToDateTime(TimeOnly.MinValue)
            : now.Date.AddDays(_time.Value <= now ? 1 : 0);
        for (int i = 1; i <= 7; i++) _weekday.Items.Add(Korean.DateTimeFormat.GetDayName((DayOfWeek)(i % 7)));
        _weekday.SelectedIndex = existing?.Frequency == ReminderFrequency.Weekly ? ((int)existing.Date.DayOfWeek + 6) % 7 : 0;
        _interval.Value = existing?.IntervalMinutes ?? 10;
        _limit.Value = existing?.MaxAlerts ?? 3;
        foreach (var button in new[] { _daily, _weekly, _once })
            button.CheckedChanged += (_, _) =>
            {
                button.ForeColor = button.Checked ? Color.White : UiStyle.Ink;
                button.BackColor = button.Checked ? UiStyle.Accent : Color.White;
                button.FlatAppearance.MouseOverBackColor = button.FlatAppearance.MouseDownBackColor =
                    button.Checked ? UiStyle.Accent : UiStyle.Surface;
                if (button.Checked) RefreshSchedule();
            };
        var selected = existing?.Frequency switch
        {
            ReminderFrequency.Once => _once,
            ReminderFrequency.Weekly => _weekly,
            _ => _daily
        };
        selected.Checked = true;
        _weekday.SelectedIndexChanged += (_, _) => RefreshSchedule();
        _date.ValueChanged += (_, _) => RefreshSchedule();
        _time.ValueChanged += (_, _) => RefreshSchedule();
        _interval.ValueChanged += (_, _) => RefreshSchedule();
        _limit.ValueChanged += (_, _) => RefreshSchedule();
        _toggle.Click += (_, _) => ToggleDetails();
        _remove.Click += (_, _) => { Schedule = null; DialogResult = DialogResult.OK; };
        _save.Click += (_, _) =>
        {
            // Recheck the clock in case the selected minute passed while the dialog was open.
            if (RefreshSchedule() is not { } schedule) return;
            Schedule = schedule;
            DialogResult = DialogResult.OK;
        };
        Shown += (_, _) => _time.Focus();
    }

    private static RadioButton FrequencyButton(string text) => new()
    {
        Text = text, Appearance = Appearance.Button, TextAlign = ContentAlignment.MiddleCenter,
        FlatStyle = FlatStyle.Flat, BackColor = Color.White,
        FlatAppearance = { BorderColor = UiStyle.Accent, CheckedBackColor = UiStyle.Accent }
    };

    internal static string NextAlertText(DateTimeOffset nextUtc) => nextUtc == DateTimeOffset.MaxValue
        ? "다음 알림 없음 · 마지막 알림 미확인"
        : "다음 알림 · " + nextUtc.ToLocalTime().ToString("yyyy. M. d. (ddd) HH:mm", Korean);

    internal void AlertClaimed(BookmarkReminder reminder)
    {
        if (_existing is null || _existing.BookmarkId != reminder.BookmarkId || _existing.Schedule != reminder.Schedule) return;
        _existing = reminder;
        RefreshSchedule();
    }

    // Daily and weekly dates anchor the recurrence. Only a one-time date or
    // the selected weekday can be changed by the user.
    private static bool SameSettings(ReminderSchedule draft, ReminderSchedule saved) =>
        (draft with { Date = saved.Date }) == saved && (draft.Frequency switch
        {
            ReminderFrequency.Daily => true,
            ReminderFrequency.Weekly => draft.Date.DayOfWeek == saved.Date.DayOfWeek,
            _ => draft.Date == saved.Date
        });

    private void ToggleDetails()
    {
        _expanded = !_expanded;
        int delta = _expanded ? _details.Height : -_details.Height;
        _details.Visible = _expanded;
        // Keep the bottom edge on the screen when expanding at the tray.
        var area = Screen.FromControl(this).WorkingArea;
        SetBounds(Left, Math.Clamp(Top - delta, area.Top, Math.Max(area.Top, area.Bottom - Height - delta)), Width, Height + delta);
        RefreshSchedule();
    }

    private ReminderSchedule? RefreshSchedule()
    {
        _timeLabel.Visible = _daily.Checked;
        _weekday.Visible = _weekly.Checked;
        _date.Visible = _once.Checked;
        _interval.Enabled = _limit.Value > 1;
        string repeat = _limit.Value == 1 ? "첫 알림만" : $"{_interval.Value}분 간격 · 총 {_limit.Value}회";
        _toggle.Text = $"다시 알림   {repeat}   {(_expanded ? "▴" : "▾")}";
        _toggle.AccessibleName = $"다시 알림 설정 {(_expanded ? "접기" : "펼치기")}, {repeat}";

        var now = DateTimeOffset.Now;
        var date = DateOnly.FromDateTime(now.Date);
        if (_once.Checked) date = DateOnly.FromDateTime(_date.Value);
        if (_weekly.Checked) date = date.AddDays((_weekday.SelectedIndex + 1 - (int)date.DayOfWeek + 7) % 7);
        var frequency = _daily.Checked ? ReminderFrequency.Daily : _weekly.Checked ? ReminderFrequency.Weekly : ReminderFrequency.Once;
        var schedule = new ReminderSchedule(frequency, date, new TimeOnly(_time.Value.Hour, _time.Value.Minute), (int)_interval.Value, (int)_limit.Value);
        try
        {
            if (_existing is { } previous && SameSettings(schedule, previous.Schedule))
            {
                schedule = previous.Schedule;
                _preview.Text = NextAlertText(previous.NextUtc);
            }
            else
            {
                _preview.Text = NextAlertText(ReminderPolicy.GetFirstOccurrence(schedule, now, TimeZoneInfo.Local));
            }
            _preview.ForeColor = UiStyle.Muted;
            _save.Enabled = true;
            return schedule;
        }
        catch (ArgumentException)
        {
            _preview.Text = "현재보다 나중인 날짜와 시각을 선택하세요.";
            _preview.ForeColor = Color.Firebrick;
            _save.Enabled = false;
            return null;
        }
    }
}

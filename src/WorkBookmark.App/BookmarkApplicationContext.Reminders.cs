using WorkBookmark.App.UI;
using WorkBookmark.Core;

namespace WorkBookmark.App;

public sealed partial class BookmarkApplicationContext
{
    private readonly System.Windows.Forms.Timer _reminderTimer = new() { Interval = 1_000 };
    private readonly ToolStripMenuItem _pendingAlerts = new() { Visible = false };
    private readonly SemaphoreSlim _reminderGate = new(1, 1);
    private readonly Dictionary<Guid, BookmarkReminder> _reminders = [];
    private readonly Dictionary<Guid, string> _alertTitles = [];
    private ReminderPopup? _reminderPopup;
    private event Action<BookmarkReminder>? ReminderClaimed;
    private bool _remindersLoaded, _reminderWriting, _reminderError;

    private void ConfigureReminders(ContextMenuStrip menu)
    {
        _recent.ReminderSummary = _stickers.ReminderSummary = ReminderSummary;
        _recent.ReminderHint = _stickers.ReminderHint = ReminderHint;
        _recent.ReminderRequested += bookmark => _ = EditReminderAsync(bookmark);
        _stickers.ReminderRequested += bookmark => _ = EditReminderAsync(bookmark);
        _pendingAlerts.Click += (_, _) => ShowReminderPopup(_alertTitles.Keys.ToArray(), null, activate: true);
        menu.Items.Add(_pendingAlerts);
        _reminderTimer.Tick += async (_, _) =>
        {
            _reminderTimer.Interval = 10_000;
            await CheckRemindersAsync(DateTimeOffset.UtcNow);
        };
    }

    private string? ReminderSummary(Guid id)
    {
        if (!_reminders.TryGetValue(id, out var reminder)) return null;
        var schedule = reminder.Schedule;
        string period = schedule.Frequency switch
        {
            ReminderFrequency.Daily => "매일",
            ReminderFrequency.Weekly => $"매주 {"일월화수목금토"[(int)schedule.Date.DayOfWeek]}요일",
            _ => $"{schedule.Date:MM/dd}"
        };
        return $"{period} {schedule.Time:HH:mm}";
    }

    private string? ReminderHint(Guid id) => _reminders.TryGetValue(id, out var reminder)
        ? ReminderEditorForm.NextAlertText(reminder.NextUtc) : null;

    private void RefreshReminderHints(Guid? id = null)
    {
        _recent.RefreshReminderHints(id);
        _stickers.RefreshReminderHints(id);
    }

    private async Task LoadRemindersAsync()
    {
        if (_remindersLoaded) return;
        var loaded = await ReadAsync(() =>
        {
            var rows = _repository.ListReminders();
            var titles = rows.Where(row => row.Shown > 0).ToDictionary(row => row.BookmarkId,
                row => _repository.GetSummary(row.BookmarkId)?.DisplayName);
            return (rows, titles);
        });
        if (_exiting) return;
        _reminders.Clear();
        _alertTitles.Clear();
        foreach (var row in loaded.rows) _reminders[row.BookmarkId] = row;
        foreach (var (id, title) in loaded.titles)
            if (title is not null) _alertTitles[id] = title;
        _remindersLoaded = true;
        RefreshReminderHints();
        RefreshReminderPopup();
    }

    private async Task EditReminderAsync(Bookmark bookmark)
    {
        if (_exiting || _exitRequested || bookmark.IsFolder || bookmark.DeletedAtUtc is not null) return;
        try
        {
            await _reminderGate.WaitAsync();
            try
            {
                if (_exiting || _exitRequested) return;
                await LoadRemindersAsync();
            }
            finally { _reminderGate.Release(); }
            if (_exiting || _exitRequested) return;
            var previous = _reminders.GetValueOrDefault(bookmark.Id);
            using var editor = new ReminderEditorForm(bookmark.DisplayName, previous);
            // An alert can fire inside the modal loop. Refresh its preview without
            // changing the revision against which an actual edit must be saved.
            ReminderClaimed += editor.AlertClaimed;
            try
            {
                if (editor.ShowDialog(_recent.Visible ? _recent : DialogOwner()) != DialogResult.OK || _exiting || _exitRequested) return;
            }
            finally { ReminderClaimed -= editor.AlertClaimed; }
            // Preserve the pending retry, attempt count, tray entry and any newer claim.
            if (editor.Schedule == previous?.Schedule) return;
            await _reminderGate.WaitAsync();
            try
            {
                if (_exiting || _exitRequested) return;
                var next = editor.Schedule is null ? null :
                    ReminderPolicy.Create(bookmark.Id, editor.Schedule, DateTimeOffset.UtcNow, TimeZoneInfo.Local);
                if (!await ChangeReminderAsync(bookmark.Id, previous, next)) return;
                Notify(next is null ? "업무 알림을 해제했습니다." :
                    $"업무 알림을 저장했습니다. 다음 알림은 {next.NextUtc.ToLocalTime():MM월 dd일 HH:mm}입니다.");
            }
            finally { _reminderGate.Release(); }
        }
        catch (ArgumentException) { Notify("예약 시각이 지났습니다. 다음 알림 시각을 다시 선택해 주세요."); }
        catch { Notify("업무 알림을 저장하지 못했습니다. 기존 예약을 확인해 주세요."); }
    }

    // Compare the revision in SQLite before acting on a window that may have
    // outlived its schedule. A deleted or replaced reminder must never be revived.
    private async Task<bool> ChangeReminderAsync(Guid id, BookmarkReminder? previous, BookmarkReminder? next)
    {
        _reminderWriting = true;
        bool saved;
        try { saved = await ReadAsync(() => _repository.TrySetReminder(id, previous?.Revision, next)); }
        finally { _reminderWriting = false; }
        if (_exiting) return false;
        if (!saved)
        {
            _remindersLoaded = false;
            await LoadRemindersAsync();
            Notify("책갈피 또는 알림이 변경되었습니다. 다시 확인해 주세요.");
            return false;
        }
        if (next is null) _reminders.Remove(id);
        else _reminders[id] = next;
        if (next is null || next.Shown == 0) _alertTitles.Remove(id);
        RefreshReminderHints(id);
        RefreshReminderPopup(exclude: id);
        return true;
    }

    // The timer runs on the UI thread. With no due entries a tick uses only
    // the in-memory schedule, including after a long sleep or a clock change.
    private async Task CheckRemindersAsync(DateTimeOffset now)
    {
        if (_exiting || _exitRequested || !_reminderGate.Wait(0)) return;
        var due = new List<Guid>();
        bool failed = false;
        try
        {
            await LoadRemindersAsync();
            foreach (var current in _reminders.Values.Where(row => row.NextUtc <= now).OrderBy(row => row.NextUtc).ToArray())
            {
                if (_exiting || _exitRequested) break;
                Guid id = current.BookmarkId;
                // Persist the claim before presenting it. No body, note or location
                // is needed for the notification, even for large text snapshots.
                _reminderWriting = true;
                string? title;
                BookmarkReminder? next;
                try
                {
                    next = ReminderPolicy.Alert(current, now, TimeZoneInfo.Local);
                    if (next is null) continue;
                    title = await ReadAsync(() =>
                    {
                        var bookmark = _repository.GetSummary(id);
                        if (bookmark is not { DeletedAtUtc: null, IsFolder: false } ||
                            !_repository.TrySetReminder(id, current.Revision, next)) return null;
                        return bookmark.DisplayName;
                    });
                }
                catch
                {
                    // Leave this entry due for retry, without blocking unrelated alarms.
                    failed = true;
                    continue;
                }
                finally { _reminderWriting = false; }
                if (_exiting) return;
                if (title is null)
                {
                    _remindersLoaded = false;
                    UpdateReminderBookmark(id, null);
                    continue;
                }
                if (_reminders.GetValueOrDefault(id)?.Revision != current.Revision) continue;
                _reminders[id] = next;
                _alertTitles[id] = title;
                due.Add(id);
                RefreshReminderHints(id);
                ReminderClaimed?.Invoke(next);
            }
        }
        catch { failed = true; }
        finally
        {
            _reminderGate.Release();
            if (!_exiting && failed && !_reminderError)
            {
                DiagnosticLog.Write("reminder_check", ResultCode.PersistenceFailed);
                Notify("일부 업무 알림을 확인하지 못했습니다. 잠시 후 다시 시도합니다.");
            }
            _reminderError = failed;
            if (!_exiting && due.Count > 0) RefreshReminderPopup(due);
        }
    }

    private void UpdateReminderBookmark(Guid id, Bookmark? bookmark)
    {
        if (bookmark is not { DeletedAtUtc: null, IsFolder: false })
        {
            if (_reminders.Remove(id)) RefreshReminderHints(id);
            if (!_alertTitles.Remove(id)) return;
        }
        else if (_alertTitles.TryGetValue(id, out var title) && title != bookmark.DisplayName)
            _alertTitles[id] = bookmark.DisplayName;
        else return;
        RefreshReminderPopup();
    }

    private void RefreshReminderPopup(List<Guid>? due = null, Guid? exclude = null)
    {
        _pendingAlerts.Text = $"미확인 업무 알림 ({_alertTitles.Count})";
        _pendingAlerts.Visible = _alertTitles.Count > 0;
        var remaining = _reminderPopup?.Ids.Where(id => id != exclude) ?? [];
        ShowReminderPopup(remaining.Concat(due ?? []).Distinct().ToArray(), due?.FirstOrDefault(), activate: false);
    }

    private void ShowReminderPopup(Guid[] ids, Guid? highlight, bool activate)
    {
        if (_exiting) return;
        var items = ids.Where(_alertTitles.ContainsKey)
            .Select(id => new ReminderAlert(_reminders[id], _alertTitles[id])).ToArray();
        if (items.Length == 0) { _reminderPopup?.Close(); return; }
        if (_reminderPopup is null)
        {
            _reminderPopup = new ReminderPopup();
            _reminderPopup.Requested += (value, action) => _ = RespondToReminderAsync(value, action);
            _reminderPopup.FormClosed += (_, _) => _reminderPopup = null;
        }
        _reminderPopup.Present(items, highlight);
        if (activate) _reminderPopup.ActivateFromTray();
    }

    private async Task RespondToReminderAsync(BookmarkReminder value, ReminderAction action)
    {
        await _reminderGate.WaitAsync();
        try
        {
            Guid id = value.BookmarkId;
            if (_exiting || _exitRequested || _reminders.GetValueOrDefault(id)?.Revision != value.Revision) return;
            bool open = action == ReminderAction.Open;
            if (open && (_operationInFlight || _worker.IsBusy)) { Notify("처리 중인 작업이 끝나면 다시 열어 주세요."); return; }
            var bookmark = open ? await ReadAsync(() => _repository.Get(id)) : null;
            if (_exiting || _exitRequested) return;
            if (open && bookmark is not { DeletedAtUtc: null, IsFolder: false })
            {
                UpdateReminderBookmark(id, null);
                Notify("이미 삭제된 책갈피입니다.");
                return;
            }
            var now = DateTimeOffset.UtcNow;
            bool later = action == ReminderAction.Snooze;
            var next = later ? ReminderPolicy.Snooze(value, now, TimeZoneInfo.Local)
                : ReminderPolicy.Complete(value, now, TimeZoneInfo.Local);
            if (later && next is null) { Notify("이번 회차에는 더 이상 미룰 수 없습니다."); return; }
            if (!await ChangeReminderAsync(id, value, next)) return;
            if (bookmark is not null) ResumeFromSticker(bookmark);
        }
        catch { Notify("업무 알림을 처리하지 못했습니다. 미확인 알림에서 다시 시도해 주세요."); }
        finally { _reminderGate.Release(); }
    }
}

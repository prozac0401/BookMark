using WorkBookmark.Core;

namespace WorkBookmark.App.UI;

internal enum ReminderAction { Open, Snooze, Complete }
internal sealed record ReminderAlert(BookmarkReminder Reminder, string Title);

// Separate from the short status toast, so a save notification cannot dismiss an alarm.
internal sealed class ReminderPopup : Form
{
    private readonly ListBox _items = new()
    {
        DisplayMember = nameof(ReminderAlert.Title), AccessibleName = "확인할 책갈피",
        BorderStyle = BorderStyle.None, IntegralHeight = false, BackColor = UiStyle.Surface,
        DrawMode = DrawMode.OwnerDrawFixed
    };
    private readonly Label _detail = new() { ForeColor = UiStyle.Muted, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _open = new() { Text = "열기", AccessibleName = "책갈피 열기" };
    private readonly Button _later = new();
    private readonly Button _done = new()
    {
        Text = "확인 완료", FlatStyle = FlatStyle.Flat, BackColor = UiStyle.Accent, ForeColor = Color.White
    };
    private readonly System.Windows.Forms.Timer _hideTimer = new() { Interval = 45_000 };
    internal event Action<BookmarkReminder, ReminderAction>? Requested;
    protected override bool ShowWithoutActivation => true;
    internal IEnumerable<Guid> Ids => _items.Items.Cast<ReminderAlert>().Select(item => item.Reminder.BookmarkId);

    internal ReminderPopup()
    {
        UiStyle.Apply(this);
        TopMost = true;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ClientSize = new Size(392, 150);
        _items.SetBounds(16, 14, 360, 40);
        _items.Font = new Font(Font.FontFamily, 11F, FontStyle.Bold);
        _items.ForeColor = UiStyle.Ink;
        _items.DrawItem += DrawAlert;
        _detail.SetBounds(16, 58, 360, 30);
        _open.SetBounds(16, 98, 98, 36);
        _later.SetBounds(122, 98, 134, 36);
        _done.SetBounds(264, 98, 112, 36);
        _done.FlatAppearance.BorderSize = 0;
        foreach (var control in new Control[] { _detail, _open, _later, _done })
            control.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        _items.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        Controls.AddRange([_items, _detail, _open, _later, _done]);
        _items.SelectedIndexChanged += (_, _) => ShowDetails();
        _open.Click += (_, _) => Submit(ReminderAction.Open);
        _later.Click += (_, _) => Submit(ReminderAction.Snooze);
        _done.Click += (_, _) => Submit(ReminderAction.Complete);
        _hideTimer.Tick += (_, _) =>
        {
            if (!ContainsFocus && !Bounds.Contains(Cursor.Position)) Close();
        };
    }

    private void DrawAlert(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _items.Items.Count) return;
        bool multiple = _items.Items.Count > 1;
        bool selected = multiple && e.State.HasFlag(DrawItemState.Selected);
        bool contrast = SystemInformation.HighContrast;
        var background = selected ? (contrast ? SystemColors.Highlight : UiStyle.Accent) :
            (contrast ? SystemColors.Window : UiStyle.Surface);
        var ink = selected ? (contrast ? SystemColors.HighlightText : Color.White) :
            (contrast ? SystemColors.WindowText : UiStyle.Ink);
        using var brush = new SolidBrush(background);
        e.Graphics.FillRectangle(brush, e.Bounds);
        var bounds = Rectangle.Inflate(e.Bounds, multiple ? -LogicalToDeviceUnits(6) : 0, 0);
        TextRenderer.DrawText(e.Graphics, _items.GetItemText(_items.Items[e.Index]), _items.Font, bounds, ink,
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (_items.Focused) e.DrawFocusRectangle();
    }

    internal void Present(ReminderAlert[] alerts, Guid? highlight)
    {
        // Creating the list handle and showing a TopMost form can focus a child even
        // with ShowWithoutActivation. Guard presentation only. A click or an explicit
        // Activate() from the tray must still allow normal keyboard interaction.
        using var activation = ContainsFocus ? null : new StickerForm.NonActivatingShowScope(this);
        Guid? current = (_items.SelectedItem as ReminderAlert)?.Reminder.BookmarkId;
        Guid? selected = Visible && (ContainsFocus || Bounds.Contains(Cursor.Position)) ? current : highlight ?? current;
        Text = alerts.Length == 1 ? "업무 알림" : $"업무 알림 · {alerts.Length}건";
        _ = _items.Handle;
        _items.ItemHeight = _items.Font.Height + LogicalToDeviceUnits(10);
        _items.BeginUpdate();
        try
        {
            _items.Items.Clear();
            _items.Items.AddRange(alerts);
            _items.SelectedIndex = Math.Max(0, Array.FindIndex(alerts, item => item.Reminder.BookmarkId == selected));
        }
        finally { _items.EndUpdate(); }
        int rows = Math.Clamp(alerts.Length, 1, 5);
        ClientSize = new Size(ClientSize.Width, ClientSize.Height - _items.Height + _items.ItemHeight * rows);
        _items.TopIndex = Math.Max(0, _items.SelectedIndex - rows + 1);
        if (!Visible) Show();
        UiStyle.Position(this);
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    internal void ActivateFromTray()
    {
        Activate();
        _items.Focus();
    }

    private void ShowDetails()
    {
        if (_items.SelectedItem is not ReminderAlert alert) return;
        var value = alert.Reminder;
        _detail.Text = $"{value.OccurrenceUtc.ToLocalTime():MM월 dd일 HH:mm}   ·   {value.Shown}/{value.Schedule.MaxAlerts}회";
        _later.Text = $"{value.Schedule.IntervalMinutes}분 뒤";
        bool canSnooze = ReminderPolicy.Snooze(value, DateTimeOffset.UtcNow, TimeZoneInfo.Local) is not null;
        _later.Visible = canSnooze;
        _open.Width = canSnooze ? _later.Left - _open.Left - LogicalToDeviceUnits(8) : _later.Right - _open.Left;
    }

    private void Submit(ReminderAction action)
    {
        if (_items.SelectedItem is ReminderAlert alert) Requested?.Invoke(alert.Reminder, action);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _hideTimer.Dispose();
        base.Dispose(disposing);
    }
}

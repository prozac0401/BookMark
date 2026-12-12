using System.Reflection;
using System.Runtime.InteropServices;
using WorkBookmark.App;
using WorkBookmark.Core;

namespace WorkBookmark.Desktop.Tests;

internal static class ReminderPopupFocusChecks
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetActiveWindow();

    internal static void Run(Action<bool, string> assert)
    {
        var app = typeof(BookmarkApplicationContext).Assembly;
        var popupType = app.GetType("WorkBookmark.App.UI.ReminderPopup")!;
        var alertType = app.GetType("WorkBookmark.App.UI.ReminderAlert")!;
        var present = popupType.GetMethod("Present", BindingFlags.Instance | BindingFlags.NonPublic)!;
        using var popup = (Form)Activator.CreateInstance(popupType, nonPublic: true)!;
        var items = popup.Controls.OfType<ListBox>().Single();
        using var editor = new Form { ShowInTaskbar = false, Text = "Reminder focus test" };
        var input = new TextBox { Text = "입력 중" };
        editor.Controls.Add(input);
        editor.Show();
        Application.DoEvents();
        editor.Activate();
        input.Focus();
        Application.DoEvents();
        // The runner can start behind a different process. Check the active
        // window of this UI thread and independently watch the desktop foreground.
        assert(GetActiveWindow() == editor.Handle && input.Focused,
            $"RF01 focused editor on the UI thread (active={GetActiveWindow()}, editor={editor.Handle}, focused={input.Focused})");

        // A transient focus loss also interrupts typing, even if focus later returns.
        int lostFocus = 0, activations = 0;
        input.LostFocus += (_, _) => lostFocus++;
        popup.Activated += (_, _) => activations++;
        var foreground = GetForegroundWindow();
        bool Preserved() => input.Focused && GetActiveWindow() == editor.Handle && GetForegroundWindow() == foreground &&
            lostFocus == 0 && activations == 0;

        var now = DateTimeOffset.UtcNow;
        var schedule = new ReminderSchedule(ReminderFrequency.Once, DateOnly.FromDateTime(now.UtcDateTime), TimeOnly.MinValue);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        void Present(params Guid[] ids)
        {
            var alerts = Array.CreateInstance(alertType, ids.Length);
            for (int i = 0; i < ids.Length; i++)
            {
                var due = ReminderPolicy.Create(ids[i], schedule, now.AddDays(-1), TimeZoneInfo.Utc);
                var shown = ReminderPolicy.Alert(due, now, TimeZoneInfo.Utc)!;
                alerts.SetValue(Activator.CreateInstance(alertType, shown, $"업무 {i + 1}"), i);
            }
            present.Invoke(popup, [alerts, ids[^1]]);
            Application.DoEvents();
        }

        Present(first);
        assert(Preserved() && popup.Visible && popup.TopMost && items.Items.Count == 1,
            "RF02 automatic popup creation keeps the text editor active without even transient focus loss");
        Present(first, second);
        assert(Preserved() && items.Items.Count == 2,
            "RF03 refreshing and resizing the visible popup keeps the same keyboard and foreground targets");

        // The tray activates the window explicitly after presenting its contents.
        popupType.GetMethod("ActivateFromTray", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(popup, null);
        Application.DoEvents();
        assert(GetActiveWindow() == popup.Handle && activations > 0 && items.Focused,
            "RF04 explicitly opening the tray alert focuses the reminder list for keyboard input");
        items.SelectedIndex = 0;
        Present(first, second);
        assert(items.Focused && items.SelectedIndex == 0,
            "RF05 incoming alerts respect the selected reminder while the user navigates the active popup");
    }
}

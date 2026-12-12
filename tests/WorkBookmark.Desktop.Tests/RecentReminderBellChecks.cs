using System.Reflection;
using WorkBookmark.App;
using WorkBookmark.Core;

namespace WorkBookmark.Desktop.Tests;

internal static class RecentReminderBellChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(Action<bool, string> assert)
    {
        var type = typeof(BookmarkApplicationContext).Assembly.GetType("WorkBookmark.App.UI.RecentForm")!;
        var now = DateTimeOffset.UtcNow.AddDays(-10);
        Bookmark Make(int i)
        {
            var target = new CapturedTarget(TargetKind.File, $@"C:\합성\자료{i}.txt");
            return new(Guid.NewGuid(), target, target.Path, $"자료 {i}", "", now, now, 100 - i, null, null, null, null);
        }
        var records = Enumerable.Range(0, 10).Select(Make).ToArray();
        records[1] = records[1] with { ParentId = records[0].Id, Color = BookmarkColor.Yellow };
        var scheduled = records[1];
        Func<string, Task<SearchResults>> load = _ => Task.FromResult(new SearchResults(records, false));
        using var form = (Form)Activator.CreateInstance(type, load)!;
        string? time = null;
        Func<Guid, string?> hint = id => id == scheduled.Id ? time : null;
        type.GetProperty("ReminderHint", Private)!.SetValue(form, hint);
        ((Task)type.GetMethod("OpenAsync")!.Invoke(form, null)!).GetAwaiter().GetResult();
        var list = (ListBox)type.GetField("_items", Private)!.GetValue(form)!;
        var tip = (ToolTip)type.GetField("_tooltip", Private)!.GetValue(form)!;
        list.SelectedIndex = list.Items.IndexOf(records[0]);
        int index = list.Items.IndexOf(scheduled);
        var row = list.GetItemRectangle(index);
        int Scale(int value) => (int)Math.Round(value * list.DeviceDpi / 96F);
        Point Center(Rectangle rect) => new(rect.Right - Scale(124), rect.Top + Scale(20));
        void Move(Point p) => type.GetMethod("ItemsMouseMove", Private)!.Invoke(form,
            [list, new MouseEventArgs(MouseButtons.None, 0, p.X, p.Y, 0)]);
        void Refresh(Guid? id = null) => type.GetMethod("RefreshReminderHints", Private)!.Invoke(form, [id]);
        Bitmap Draw()
        {
            var image = new Bitmap(row.Width, row.Height);
            using var graphics = Graphics.FromImage(image);
            var args = new DrawItemEventArgs(graphics, form.Font, new Rectangle(Point.Empty, row.Size), index, DrawItemState.None);
            type.GetMethod("DrawBookmark", Private)!.Invoke(form, [list, args]);
            return image;
        }

        string? original = tip.GetToolTip(list);
        using var before = Draw();
        time = "다음 알림 · 2026. 12. 14. (월) 09:00";
        Refresh(scheduled.Id);
        using var after = Draw();
        var center = Center(row);
        int y = center.Y - row.Top;
        assert(before.GetPixel(center.X, y) != after.GetPixel(center.X, y) &&
            Enumerable.Range(row.Width - Scale(112), Scale(112)).All(x => before.GetPixel(x, y) == after.GetPixel(x, y)),
            "RB01 a scheduled nested row draws a bell in its title band without covering the timestamp");
        Move(center);
        assert(tip.GetToolTip(list) == time && list.SelectedItem is Bookmark selected && selected.Id == records[0].Id &&
            original?.Contains(records[0].Target.Path) == true,
            "RB02 hovering another row's bell reveals its next alert without changing selection");
        time = "다음 알림 · 2026. 12. 14. (월) 09:10";
        Refresh(scheduled.Id);
        assert(tip.GetToolTip(list) == time, "RB03 rescheduling updates the hint under a stationary pointer");
        Move(new Point(center.X, center.Y + Scale(27)));
        assert(tip.GetToolTip(list) == original, "RB04 moving outside the bell restores the regular selection hint");
        Move(center);
        typeof(Control).GetMethod("OnMouseLeave", Private)!.Invoke(list, [EventArgs.Empty]);
        assert(tip.GetToolTip(list) == original, "RB05 leaving the list clears the previous row's alert hint");
        Move(center);
        list.TopIndex = 2;
        assert(list.TopIndex == 2 && tip.GetToolTip(list) == original, "RB06 scrolling cannot leave the previous bell hint behind");
        list.TopIndex = 0;
        Move(center);
        time = null;
        Refresh();
        using var cleared = Draw();
        assert(tip.GetToolTip(list) == original && cleared.GetPixel(center.X, y) == before.GetPixel(center.X, y),
            "RB07 clearing the schedule removes both the bell and its time without reopening the list");
        time = "다음 알림 · 2026. 12. 15. (화) 09:00";
        Refresh();
        type.GetField("_dragging", Private)!.SetValue(form, true);
        Move(center);
        assert(tip.GetToolTip(list) != time, "RB08 dragging over a bell suppresses the reminder hint");
        type.GetMethod("FinishDrag", Private)!.Invoke(form, null);
        Move(center);
        type.GetMethod("Remove")!.Invoke(form, [scheduled.Id]);
        assert(tip.GetToolTip(list) == original && !list.Items.Contains(scheduled),
            "RB09 deleting a hovered row removes its time from the projected list");
    }
}

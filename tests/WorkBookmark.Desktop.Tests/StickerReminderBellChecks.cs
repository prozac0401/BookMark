using System.Reflection;
using WorkBookmark.App;
using WorkBookmark.Core;

namespace WorkBookmark.Desktop.Tests;

internal static class StickerReminderBellChecks
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Instance)!.GetValue(owner)!;

    internal static void Run(Action<bool, string> assert)
    {
        var now = DateTimeOffset.UtcNow;
        var target = new CapturedTarget(TargetKind.File, @"C:\synthetic\review.txt");
        var file = new Bookmark(Guid.NewGuid(), target, target.Path, "보고서", "긴 제목의 보고서 검토", now, now, 3,
            null, null, ResultCode.TargetUnavailable, null, Color: BookmarkColor.Blue);
        var folder = file with { Id = Guid.NewGuid(), Target = new(TargetKind.BookmarkFolder, ""), DisplayName = "자료",
            CaptureSequence = 2, FolderExpanded = true };
        var child = file with { Id = Guid.NewGuid(), ParentId = folder.Id, CaptureSequence = 1 };
        const string first = "다음 알림 2026. 12. 14. (월) 09:00";
        const string later = "다음 알림 2026. 12. 14. (월) 09:10";
        var hints = new Dictionary<Guid, string> { [folder.Id] = first, [child.Id] = first };
        var type = typeof(BookmarkApplicationContext).Assembly.GetType("WorkBookmark.App.StickerManager")!;
        Func<Task<(IReadOnlyList<Bookmark>, IReadOnlyList<StickerLayout>)>> load =
            () => Task.FromResult<(IReadOnlyList<Bookmark>, IReadOnlyList<StickerLayout>)>(([file, folder, child], []));
        using var manager = (IDisposable)Activator.CreateInstance(type, Instance, null,
            [load, (Action<IReadOnlyList<StickerLayout>>)(_ => { }), (Action<string>)(_ => { })], null)!;
        type.GetProperty("ReminderHint", Instance)!.SetValue(manager, (Func<Guid, string?>)(id => hints.GetValueOrDefault(id)));
        void Refresh(Guid? id = null) => type.GetMethod("RefreshReminderHints", Instance)!.Invoke(manager, [id]);
        ((Task)type.GetMethod("SetEnabledAsync", Instance)!.Invoke(manager, [true, false])!).GetAwaiter().GetResult();
        var forms = ((IEnumerable<Form>)type.GetProperty("Forms", Instance)!.GetValue(manager)!).ToArray();
        Form View(Bookmark item) => forms.Single(form => ((Bookmark)form.GetType().GetProperty("Bookmark")!.GetValue(form)!).Id == item.Id);
        var root = View(file);
        var bell = Field<Control>(root, "_reminderBell");
        var title = Field<Control>(root, "_title");
        var shortcut = Field<Control>(root, "_resume");
        var grip = Field<Control>(root, "_resizeGrip");
        var tip = Field<ToolTip>(root, "_tooltip");
        var original = (root.Bounds, title.Bounds, shortcut.Bounds, grip.Bounds);
        var row = View(child);
        var rowBell = Field<Control>(row, "_reminderBell");
        assert(!bell.Visible && !Field<Control>(View(folder), "_reminderBell").Visible &&
            rowBell.Visible && !row.TopLevel && rowBell.Left >= Field<Control>(row, "_title").Right &&
            Field<ToolTip>(row, "_tooltip").GetToolTip(rowBell) == first,
            "SRB01 scheduled embedded rows show their next alert while unscheduled stickers and virtual folders omit the bell");

        hints[file.Id] = first;
        hints[child.Id] = later;
        Refresh(file.Id);
        int size = (int)Math.Round(16 * root.DeviceDpi / 96F);
        assert(bell.Visible && bell.Size == new Size(size, size) && root.ClientRectangle.Contains(bell.Bounds) &&
            bell.Left >= title.Right && bell.Right <= grip.Left && title.Width < original.Item2.Width &&
            (root.Bounds, shortcut.Bounds, grip.Bounds) == (original.Item1, original.Item3, original.Item4),
            "SRB02 enabling a schedule reserves only title space and leaves the root, resume icon and resize grip unchanged");
        assert(tip.ShowAlways && tip.GetToolTip(bell) == first && bell.AccessibilityObject.Name == first &&
            !bell.TabStop && bell.ContextMenuStrip == root.ContextMenuStrip && rowBell.AccessibleName == first,
            "SRB03 targeted refresh sets the inactive-window tooltip and accessible name while retaining the sticker menu and tab order");
        using (var bitmap = new Bitmap(bell.Width, bell.Height))
        {
            bell.DrawToBitmap(bitmap, bell.ClientRectangle);
            assert(bell.BackColor == root.BackColor && Enumerable.Range(0, bitmap.Width).Any(x =>
                Enumerable.Range(0, bitmap.Height).Any(y => bitmap.GetPixel(x, y).ToArgb() != root.BackColor.ToArgb())),
                "SRB04 the bell paints on the bookmark's current sticker color");
        }

        root.GetType().GetMethod("BeginNoteEdit")!.Invoke(root, [(Func<string, Task>)(_ => Task.CompletedTask)]);
        var editor = Field<TextBox>(root, "_noteEditor");
        editor.Text = "편집 중인 메모";
        hints[file.Id] = later;
        Refresh();
        assert(!bell.Visible && editor.Visible && editor.Text == "편집 중인 메모" && rowBell.AccessibleName == later,
            "SRB05 a batch refresh updates child rows without showing a bell over an inline editor or losing its draft");
        root.GetType().GetMethod("CancelNoteEdit", Instance)!.Invoke(root, null);
        assert(bell.Visible && tip.GetToolTip(bell) == later && bell.AccessibleName == later,
            "SRB06 returning to the title exposes the latest rescheduled time");
        hints.Remove(file.Id);
        Refresh(file.Id);
        assert(!bell.Visible && string.IsNullOrEmpty(tip.GetToolTip(bell)) && bell.AccessibleName is null &&
            (root.Bounds, title.Bounds, shortcut.Bounds, grip.Bounds) == original,
            "SRB07 removing the last scheduled time clears its tooltip and restores the exact unscheduled layout");
    }
}

using System.Diagnostics;
using System.Reflection;
using WorkBookmark.App;
using WorkBookmark.Core;
using WorkBookmark.Storage;

namespace WorkBookmark.Desktop.Tests;

// Runs the real click -> context -> isolated worker -> persisted result path.
// The child only exchanges protocol frames; it never opens a user's document.
internal static class StickerOperationChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(string directory, Action<bool, string> assert)
    {
        Directory.CreateDirectory(directory);
        (UserSettings.Default with
        {
            DisplayMode = BookmarkDisplayMode.Stickers, IntroShown = true,
            CaptureHotkey = new Hotkey(7, (int)Keys.F15), RecentHotkey = new Hotkey(7, (int)Keys.F16)
        }).Save(directory);
        bool rejectNoteWrite = false;
        using var repository = new SqliteBookmarkRepository(Path.Combine(directory, "bookmarks.db"), operation =>
        {
            if (operation == "note" && rejectNoteWrite) throw new IOException("Synthetic note write failure");
        });
        var first = repository.UpsertCapture(new CapturedTarget(TargetKind.File, Path.Combine(directory, "first.txt"))).Bookmark;
        var second = repository.UpsertCapture(new CapturedTarget(TargetKind.File, Path.Combine(directory, "second.txt"))).Bookmark;
        string release = Path.Combine(directory, "release-worker");
        using var worker = new WorkerClient(Environment.ProcessPath!, ["--sticker-worker", release]);
        using var context = new BookmarkApplicationContext(repository, worker, directory);
        var manager = Field<object>(context, "_stickers");
        Form[] Forms() => ((System.Collections.IEnumerable)manager.GetType().GetProperty("Forms", Private)!.GetValue(manager)!).Cast<Form>().ToArray();
        Form For(Guid id) => Forms().Single(form => ((Bookmark)form.GetType().GetProperty("Bookmark")!.GetValue(form)!).Id == id);
        PumpUntil(() => Forms().Length == 2);
        var origin = For(first.Id);
        var sibling = For(second.Id);
        var originResume = Field<Button>(origin, "_resume");
        var siblingResume = Field<Button>(sibling, "_resume");
        var before = (siblingResume.Text, siblingResume.Enabled, siblingResume.Bounds, sibling.Bounds);
        originResume.PerformClick();
        PumpUntil(() => worker.IsBusy && !originResume.Enabled);
        assert(originResume.Text == before.Text && originResume.AccessibleName == "바로가기" &&
            originResume.AccessibleDescription?.Contains("처리 중", StringComparison.Ordinal) == true &&
            Field<ToolTip>(origin, "_tooltip").GetToolTip(originResume)?.Contains("처리 중", StringComparison.Ordinal) == true &&
            (siblingResume.Text, siblingResume.Enabled, siblingResume.Bounds, sibling.Bounds) == before &&
            Field<Button>(sibling, "_delete").Enabled && Field<Button>(sibling, "_title").Enabled,
            "SO01 resume click changes only the originating sticker; sibling actions and geometry remain unchanged");
        ClickNote(origin, MouseButtons.Left);
        ClickNote(sibling, MouseButtons.Right);
        assert(!Editing(origin) && !Editing(sibling) && !Field<bool>(context, "_openingNote"),
            "SO09 a busy sticker's note click and a right click cannot begin memo editing");
        var requestId = Field<Guid?>(context, "_activeRequest");
        siblingResume.PerformClick();
        Application.DoEvents();
        assert(Field<Guid?>(context, "_activeRequest") == requestId && Field<Guid?>(context, "_lastResumeId") == first.Id,
            "SO02 a second sticker click cannot queue or replace the active external operation");
        var fresh = repository.UpsertCapture(new CapturedTarget(TargetKind.File, Path.Combine(directory, "third.txt"))).Bookmark;
        Invoke(context, "PublishBookmark", fresh);
        assert(Field<Button>(For(fresh.Id), "_resume").Enabled && Field<Button>(For(fresh.Id), "_resume").Text == before.Text,
            "SO03 a sticker created during another bookmark's request does not inherit its progress state");
        File.WriteAllText(release, "complete");
        PumpUntil(() => !Field<bool>(context, "_operationInFlight"));
        assert(originResume.Enabled && originResume.Text == before.Text &&
            repository.Get(first.Id)!.LastResumeResult == ResultCode.PositionRestored &&
            repository.Get(second.Id)!.LastResumeResult is null && origin.Visible && sibling.Visible,
            "SO04 completion persists only the requested bookmark result and keeps stickers displayed");

        // A capture has no source sticker, so no sticker should advertise that it is opening.
        Guid captureId = Guid.NewGuid();
        assert((bool)Invoke(context, "BeginOperation", captureId, null)! && Forms().All(form => Field<Button>(form, "_resume").Enabled),
            "SO05 capture/background operations do not animate existing sticker buttons");
        Invoke(context, "EndOperation", captureId);

        ClickNote(origin, MouseButtons.Left);
        PumpUntil(() => Editing(origin));
        assert(!Editing(sibling) && Field<Form?>(context, "_note") is null && Field<TextBox>(origin, "_noteEditor").Text == "",
            "SO06 one click on an empty sticker memo starts a blank inline editor on that sticker only");
        var noteEditor = Field<TextBox>(origin, "_noteEditor");
        var bounds = origin.Bounds;
        noteEditor.Text = "이 스티커에서 저장할 다음 작업";
        rejectNoteWrite = true;
        FocusSticker(sibling);
        PumpUntil(() => (Field<Label>(origin, "_noteStatus").Text + Field<Label>(origin, "_noteStatus").AccessibleDescription)
            .Contains("저장하지 못했습니다", StringComparison.Ordinal));
        assert(repository.Get(first.Id)!.Note == "" && noteEditor.Text == "이 스티커에서 저장할 다음 작업" &&
            (bool)origin.GetType().GetProperty("IsEditingNote")!.GetValue(origin)! && origin.Bounds == bounds && sibling.ContainsFocus,
            "SO07 a failed automatic repository write keeps the draft and destination focus without changing stored data");
        rejectNoteWrite = false;
        origin.Activate();
        noteEditor.Focus();
        FocusSticker(sibling);
        PumpUntil(() => !Editing(origin));
        assert(repository.Get(first.Id)!.Note == "이 스티커에서 저장할 다음 작업" && repository.Get(second.Id)!.Note == "" &&
            !(bool)origin.GetType().GetProperty("IsEditingNote")!.GetValue(origin)! &&
            ((Bookmark)origin.GetType().GetProperty("Bookmark")!.GetValue(origin)!).Note == repository.Get(first.Id)!.Note && sibling.ContainsFocus,
            "SO08 returning and leaving retries automatic persistence for only the edited bookmark");
        ClickNote(origin, MouseButtons.Left);
        PumpUntil(() => Editing(origin));
        assert(noteEditor.Text == repository.Get(first.Id)!.Note && noteEditor.Focused && origin.Bounds == bounds &&
            !Editing(sibling) && Field<Form?>(context, "_note") is null,
            "SO10 one click on existing memo text edits the saved text in place without another window");
        noteEditor.Text = "첫 스티커에서 바뀐 최종 메모";
        ClickNote(sibling, MouseButtons.Left);
        PumpUntil(() => !Editing(origin) && Editing(sibling));
        var siblingEditor = Field<TextBox>(sibling, "_noteEditor");
        assert(repository.Get(first.Id)!.Note == "첫 스티커에서 바뀐 최종 메모" && repository.Get(second.Id)!.Note == "" &&
            siblingEditor.Focused && siblingEditor.Text == "" && Field<Form?>(context, "_note") is null,
            "SO11 switching to another sticker editor automatically persists the first draft without copying it into the second");
        siblingEditor.Text = "두 번째 스티커의 독립적인 메모";
        FocusSticker(origin);
        PumpUntil(() => !Editing(sibling));
        assert(repository.Get(first.Id)!.Note == "첫 스티커에서 바뀐 최종 메모" &&
            repository.Get(second.Id)!.Note == "두 번째 스티커의 독립적인 메모" && origin.ContainsFocus,
            "SO12 leaving the second sticker commits its own draft and preserves the first sticker's stored note");

        var saved = repository.UpsertCapture(SnapshotFixture()).Bookmark;
        var recent = Field<Form>(context, "_recent");
        Pump((Task)recent.GetType().GetMethod("OpenAsync")!.Invoke(recent, null)!);
        Bookmark Summary() => (Bookmark)Invoke(recent, "FindBookmark", saved.Id)!;
        var summary = Summary();
        assert(summary.Target == (saved.Target with { TextContent = null }),
            "SO13 the real recent list reads snapshot metadata without the saved body");
        Invoke(context, "ResumeFromList", summary);
        PumpUntil(() => Field<bool>(context, "_operationInFlight"));
        PumpUntil(() => !Field<bool>(context, "_operationInFlight"));
        assert(repository.Get(saved.Id)!.LastResumeResult == ResultCode.PositionRestored && File.Exists(release + ".snapshot") &&
            Summary().Target.TextContent is null,
            "SO14 resuming a summary sends the original text and selection to the worker without retaining the body in the list");

        File.Delete(release + ".snapshot");
        var beforeCancel = repository.Get(saved.Id);
        Task pending;
        lock (Field<object>(context, "_repositoryLock"))
        {
            pending = (Task)Invoke(context, "ResumeAsync", summary, null)!;
            Invoke(context, "CancelOperation");
        }
        Pump(pending);
        assert(!File.Exists(release + ".snapshot") && repository.Get(saved.Id) == beforeCancel,
            "SO16 cancelling during the deferred read prevents worker launch and history changes");

        repository.SoftDelete(saved.Id);
        var deleted = repository.Get(saved.Id);
        Pump((Task)Invoke(context, "ResumeAsync", summary, null)!);
        assert(!File.Exists(release + ".snapshot") && repository.Get(saved.Id) == deleted,
            "SO15 a stale summary cannot send a deleted snapshot to the worker or update its history");
    }

    private static CapturedTarget SnapshotFixture() => NotepadSnapshotPolicy.Create("초안", "첫 줄\n선택한 글", 4, 7, true);

    internal static void RunWorker(string release)
    {
        var request = FrameProtocol.ReadAsync<WorkerRequest>(Console.OpenStandardInput(), CancellationToken.None).GetAwaiter().GetResult();
        var watch = Stopwatch.StartNew();
        while (!File.Exists(release) && watch.Elapsed < TimeSpan.FromSeconds(12)) Thread.Sleep(5);
        if (request.Target?.Kind == TargetKind.NotepadSnapshot) File.WriteAllText(release + ".snapshot", "received");
        bool expected = request.Target?.Kind != TargetKind.NotepadSnapshot || request.Target == SnapshotFixture();
        var response = new WorkerResponse(FrameProtocol.Version, request.RequestId,
            File.Exists(release) && expected ? ResultCode.PositionRestored : ResultCode.ResumeOutcomeUnknown);
        FrameProtocol.WriteAsync(Console.OpenStandardOutput(), response, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static T Field<T>(object value, string name) => (T)value.GetType().GetField(name, Private)!.GetValue(value)!;
    private static bool Editing(Form form) => (bool)form.GetType().GetProperty("IsEditingNote")!.GetValue(form)!;
    private static void ClickNote(Form form, MouseButtons button)
    {
        var title = Field<Button>(form, "_title");
        if (button == MouseButtons.Left) title.PerformClick();
        else typeof(Control).GetMethod("OnMouseClick", Private)!
            .Invoke(title, [new MouseEventArgs(button, 1, 4, 4, 0)]);
    }
    private static void FocusSticker(Form form)
    {
        form.Activate();
        Field<Button>(form, "_title").Focus();
    }
    private static object? Invoke(object value, string name, params object?[] arguments) => value.GetType().GetMethod(name, Private)!.Invoke(value, arguments);
    private static void Pump(Task task) { PumpUntil(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
    private static void PumpUntil(Func<bool> ready)
    {
        var watch = Stopwatch.StartNew();
        while (!ready() && watch.Elapsed < TimeSpan.FromSeconds(15)) { Application.DoEvents(); Thread.Sleep(2); }
        if (!ready()) throw new TimeoutException("Sticker request regression check timed out.");
    }
}

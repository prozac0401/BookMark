namespace WorkBookmark.Core;

public enum TargetKind { Folder, File, ExcelCell, WordPosition, PowerPointSlide, PdfPage, WebPage, NotepadPosition, NotepadSnapshot, BookmarkFolder }
public enum BookmarkColor { Default = 0, Yellow, Green, Blue, Pink, Purple, Gray }
public enum Operation { Capture, Resume, ValidateRelink }
public enum ResultCode { Captured, CaptureCommitted, UnsupportedTarget, AmbiguousTarget, ContextChanged, MultipleSelection, UnsavedWorkbook, AppBusy, CaptureTimedOut, PersistenceFailed, OpenRequested, RevealRequested, PositionRestored, PositionRestoredFocusPending, OpenedPositionFailed, ResumeOutcomeUnknown, TargetUnavailable, InvalidRequest, Cancelled, Validated, EnumerationIncomplete, DuplicateTarget, UnsavedDocument, BrowserExtensionRequired, NotepadFileRequired, NotepadOpenRequested, OfficeResumePending, OfficeDocumentOpened, BrowserAddressUnavailable }
public sealed record CapturedTarget(TargetKind Kind, string Path, string? SheetName = null, string? CellAddress = null, bool? HadUnsavedChanges = null, int? WordStart = null, int? SlideId = null, int? SlideNumber = null, int? PdfPage = null, string? PageTitle = null, int? TextOffset = null, string? TextContent = null, int? TextSelectionEnd = null, string? SnapshotTitle = null);
public sealed record TargetSnapshot(long Hwnd, uint ProcessId, long ProcessStartTimeUtcTicks = 0, long FocusHwnd = 0, uint InputTick = 0, long ActiveViewHwnd = 0);
public sealed record NotepadObservation(string ContentFingerprint, int TextOffset, int SelectionEnd, bool HadUnsavedChanges);
public sealed record WorkerRequest(int ProtocolVersion, Guid RequestId, Operation Operation, DateTimeOffset DeadlineUtc, TargetSnapshot? Snapshot = null, CapturedTarget? Target = null, NotepadObservation? ExpectedNotepad = null, bool MonitorInput = false);
public sealed record WorkerResponse(int ProtocolVersion, Guid RequestId, ResultCode Code, CapturedTarget? Target = null, bool ExternalActionStarted = false, long TargetHwnd = 0, NotepadObservation? NotepadObservation = null);
public sealed record Bookmark(Guid Id, CapturedTarget Target, string NormalizedPath, string DisplayName, string Note, DateTimeOffset CreatedAtUtc, DateTimeOffset CapturedAtUtc, long CaptureSequence, DateTimeOffset? NoteUpdatedAtUtc, DateTimeOffset? LastResumeAtUtc, ResultCode? LastResumeResult, DateTimeOffset? DeletedAtUtc, Guid? ParentId = null, BookmarkColor Color = BookmarkColor.Default, bool FolderExpanded = false, long? SiblingOrder = null)
{
 public bool IsFolder => Target.Kind == TargetKind.BookmarkFolder;
}
public sealed record FolderDropCommit(Bookmark? CreatedFolder, IReadOnlyList<Bookmark> ChangedItems);
public enum BookmarkDropKind { MoveInto, InsertBefore, Group, Detach }
public enum BookmarkSortMode { Name, Recent }
public sealed record BookmarkDropRequest(Guid BookmarkId, BookmarkDropKind Kind, Guid? TargetId = null, Guid? BeforeId = null,
 StickerLayout? RootLayout = null, IReadOnlyList<Guid>? BookmarkIds = null, IReadOnlyList<StickerLayout>? RootLayouts = null)
{
 public IReadOnlyList<Guid> SourceIds => BookmarkIds is null ? [BookmarkId] : new[] { BookmarkId }.Concat(BookmarkIds).Distinct().ToArray();
}
public sealed record BookmarkUndoResult(IReadOnlyList<Guid> ChangedIds);
public sealed record CaptureCommit(Bookmark Bookmark, bool ExistingNotePreserved, bool RestoredDeleted);
public sealed record SearchResults(IReadOnlyList<Bookmark> Items, bool HasMore);
/// <summary>Sticker position and expanded size in 96-DPI logical units relative to the monitor working area, with the parent relationship at placement time.</summary>
public sealed record StickerLayout(Guid BookmarkId, string MonitorDevice, int Left, int Top, int Width, int Height, bool IsCollapsed = false, bool AlwaysOnTop = false, Guid? ParentId = null);
public interface IBookmarkRepository : IDisposable {
 CaptureCommit UpsertCapture(CapturedTarget target);
 SearchResults List(string query = "");
 IReadOnlyList<Bookmark> ListActive() => List().Items;
 /// <summary>Active rows for display. Snapshot bodies may be omitted; use Get to load a complete bookmark.</summary>
 IReadOnlyList<Bookmark> ListActiveSummaries() => ListActive();
 IReadOnlyList<BookmarkReminder> ListReminders() => [];
 /// <summary>Replace or clear an active bookmark's reminder only at the expected revision. Null expects no reminder.</summary>
 bool TrySetReminder(Guid bookmarkId, Guid? expectedRevision, BookmarkReminder? value) => throw new BookmarkException(ResultCode.InvalidRequest);
 IReadOnlyList<Bookmark> ListDeleted(int limit = 100) => [];
 IReadOnlyList<StickerLayout> GetStickerLayouts() => [];
 void SaveStickerLayout(StickerLayout layout) => throw new BookmarkException(ResultCode.InvalidRequest);
 /// <summary>One completed user move/resize/arrangement, committed and undone as a unit.</summary>
 void SaveStickerLayouts(IReadOnlyList<StickerLayout> layouts) { foreach (var layout in layouts) SaveStickerLayout(layout); }
 bool CanUndo => false;
 BookmarkUndoResult Undo() => new([]);
 void SetParent(Guid id, Guid? parentId) => throw new BookmarkException(ResultCode.InvalidRequest);
 void SetColor(Guid id, BookmarkColor color) => throw new BookmarkException(ResultCode.InvalidRequest);
 Bookmark CreateFolder(string name, Guid? parentId = null) => throw new BookmarkException(ResultCode.InvalidRequest);
 void RenameFolder(Guid id, string name) => throw new BookmarkException(ResultCode.InvalidRequest);
 void SetFolderExpanded(Guid id, bool expanded) => throw new BookmarkException(ResultCode.InvalidRequest);
 FolderDropCommit DropOnto(Guid id, Guid targetId) => throw new BookmarkException(ResultCode.InvalidRequest);
 FolderDropCommit ApplyDrop(BookmarkDropRequest request) => throw new BookmarkException(ResultCode.InvalidRequest);
 FolderDropCommit SortChildren(Guid parentId, BookmarkSortMode mode) => throw new BookmarkException(ResultCode.InvalidRequest);
 Bookmark? Get(Guid id);
 Bookmark? GetSummary(Guid id) => Get(id);
 void UpdateNote(Guid id, string note);
 void SoftDelete(Guid id);
 void Restore(Guid id);
 void RecordResume(Guid id, ResultCode result);
 void Relink(Guid id, CapturedTarget validatedTarget);
 void UpdateWebAddress(Guid id, string originalUrl, string newUrl) => throw new BookmarkException(ResultCode.InvalidRequest);
}
public sealed class BookmarkException(ResultCode code) : Exception(code.ToString()) { public ResultCode Code { get; } = code; }

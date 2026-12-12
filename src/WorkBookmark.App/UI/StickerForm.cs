using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WorkBookmark.Core;

namespace WorkBookmark.App.UI;

/// <summary>A bookmark view; all data changes go through the application context.</summary>
internal sealed class StickerForm : Form
{
    public static readonly Size DefaultClientSize = new(260, 36);
    public static readonly Size MinimumClientSize = new(240, 36);

    private static readonly Color Paper = Color.FromArgb(255, 253, 245);
    private static readonly Color Rule = Color.FromArgb(226, 225, 213);
    private static readonly Color Hover = Color.FromArgb(241, 239, 228);
    private readonly Panel _header = new();
    private readonly PictureBox _typeIcon = new();
    private readonly Label _kind = new();
    private readonly StickerHierarchyMark _treeMark = new();
    private readonly Button _collapse = new();
    private readonly Button _options = new();
    private readonly TitleButton _title = new();
    private readonly PictureBox _reminderBell = new() { TabStop = false, Visible = false, AccessibleRole = AccessibleRole.Graphic };
    private string? _reminderHint;
    private readonly Label _resumeStatus = new();
    private readonly ImeTextBox _noteEditor = new();
    private readonly Label _noteStatus = new();
    private readonly Button _cancelNote = new();
    private readonly Button _delete = new();
    private readonly StickerActionButton _resume = new();
    private readonly ResizeGrip _resizeGrip = new();
    private readonly ContextMenuStrip _menu = new();
    private readonly ToolStripMenuItem _collapseMenu;
    private readonly ToolStripMenuItem _relinkMenu;
    private readonly ToolStripMenuItem _copyMenu;
    private readonly ToolStripMenuItem _undoMenu;
    private readonly ToolStripMenuItem _deleteMenu;
    private readonly ToolStripMenuItem _detachMenu;
    private readonly ToolStripMenuItem _colorMenu;
    private readonly ToolStripMenuItem _noteMenu, _folderToggleMenu, _renameFolderMenu, _createFolderMenu;
    private readonly ToolStripMenuItem _reminderMenu;
    private readonly ToolStripMenuItem _sortNameMenu, _sortRecentMenu;
    private readonly ToolStripMenuItem _moveMenu, _hideMenu;
    private readonly ToolTip _tooltip = new() { AutoPopDelay = 12000, InitialDelay = 500, ReshowDelay = 100, ShowAlways = true };
    private readonly Icon _ownedIcon;
    private readonly Font _bodyFont;
    private readonly Font _titleFont;
    private readonly Font _smallFont;
    private readonly Font _noteFont;
    private Size _expandedSize;
    private Rectangle? _noteRestoreBounds;
    private Size _noteRestoreExpandedSize;
    private bool _noteRestoreCollapsed;
    private Point _noteEditAnchor;
    private bool _presentationChanging;
    private bool _busy;
    private bool _layoutReady;
    private bool _noteSaving;
    private bool _noteAutoSavePending;
    private bool _noteAutoSaveQueued;
    private bool _editingFolderName;
    private Func<string, Task>? _saveNoteCallback;
    private string? _iconIdentity;
    private int _iconSize;
    private int _iconRevision;
    private bool _iconLookupStarted;
    private bool _nativeMoving;
    private bool _insideSizeMove;
    private Size _nativeSizeMoveSize;
    private Point _nativeMoveOrigin;
    private Point? _pointerMoveOffset;
    private bool _dropTarget;
    private string? _parentTitle;
    private int _treeDepth, _childCount;
    private bool _hidingForFolder;
    private bool _treeEmbedded;
    private int _treeIndent;
    private TaskCompletionSource<bool>? _noteSaveCompletion;
    private string _compactEditStatusText = "Enter 저장 · Esc 취소 · 자동저장";
    private bool _compactEditHasError;
    private Point? _managedPointerDown;
    private Control? _managedPointerSource;
    private bool _managedTreeInteractions;
    private Region? _embeddedCardRegion;
    private Size _embeddedCardRegionSize;
    private int _embeddedCardRegionDpi;
    private bool _selectedForMove;
    private bool _selectionPointerActive, _selectionPointerDragged;

    internal bool IsTreeEmbedded => _treeEmbedded;
    internal bool SelectedForMove => _selectedForMove;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool ManagedTreeInteractions
    {
        get => _managedTreeInteractions;
        set
        {
            if (_managedTreeInteractions == value) return;
            _managedTreeInteractions = value;
            if (_layoutReady)
            {
                SetMinimumSize();
                if (value && !_treeEmbedded) Height = MinimumSize.Height;
                UpdateBookmark(Bookmark);
            }
        }
    }
    internal Rectangle ScreenBounds => TopLevel ? Bounds : RectangleToScreen(ClientRectangle);
    internal int PreferredTreeRowHeight => TreeRowHeightAtDpi(DeviceDpi);
    internal int TreeRowHeightAtDpi(int dpi) => Math.Max(1, (int)Math.Round((IsEditingNote ? 96 : DefaultClientSize.Height) * Math.Max(96, dpi) / 96d));
    internal Rectangle EditorFocusBounds => IsEditingNote ? _cancelNote.Focused ? _cancelNote.Bounds : _noteEditor.Bounds : _title.Bounds;

    public Bookmark Bookmark { get; private set; }
    public bool IsCollapsed { get; private set; }
    public bool IsEditingNote => _saveNoteCallback is not null;
    public Size DefaultExpandedSize => SizeFromClientSize(new Size(Px(DefaultClientSize.Width), Px(DefaultClientSize.Height)));
    public Size ExpandedSize => _noteRestoreBounds.HasValue ? _noteRestoreExpandedSize
        : IsCollapsed ? new Size(Width, _expandedSize.Height) : Size;
    public bool PlacementIsCollapsed => _noteRestoreBounds.HasValue ? _noteRestoreCollapsed : IsCollapsed;
    public Rectangle PlacementScreenBounds => new(PlacementBounds.Location, _noteRestoreBounds?.Size ?? Size);
    public Rectangle PlacementBounds
    {
        get
        {
            Point location = _noteRestoreBounds is { } saved
                ? new Point(saved.Left + Left - _noteEditAnchor.X, saved.Top + Top - _noteEditAnchor.Y)
                : Location;
            return new Rectangle(location, ExpandedSize);
        }
    }
    public event Action<Bookmark>? ResumeRequested;
    public event Action<Bookmark>? NoteRequested;
    public event Action<Bookmark>? ReminderRequested;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<Guid, string?>? ReminderSummary { get; set; }
    public event Action<Bookmark>? DeleteRequested;
    public event Action<Bookmark>? RelinkRequested;
    public event Action<Bookmark>? DetachRequested;
    public event Action<Bookmark, BookmarkColor>? ColorChangeRequested;
    public event Action<Bookmark>? FolderToggleRequested, RenameFolderRequested;
    public event Action<Guid?>? CreateFolderRequested;
    internal event Action<Bookmark, BookmarkSortMode>? SortChildrenRequested;
    public event Action? HideAllRequested;
    public event Action? ShowListRequested;
    public event Action? SettingsRequested;
    public event Action? UndoRequested;
    public event Action<StickerForm>? PlacementChanged;
    internal event Action<StickerForm>? FootprintChanged;
    internal event Action<StickerForm, bool>? NativeMoveCompleted;
    internal event Action<StickerForm>? HideRequested;
    internal event Action<StickerForm>? RequestGroupActivation;
    internal event Action<StickerForm, Point>? TreeDragRequested;
    internal event Action<StickerForm, Point>? EmbeddedDragRequested;
    internal event Action<StickerForm, Keys>? SelectionPointerDownRequested;
    internal event Action<StickerForm, bool>? SelectionPointerUpRequested;
    internal event Func<bool>? SelectionClearRequested;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<Rectangle, Keys, Rectangle>? AdjustMoveBounds { get; set; }

    internal void RequestHide()
    {
        if (ManagedTreeInteractions && HideRequested is not null) HideRequested.Invoke(this);
        else Hide();
    }

    /// <summary>Hosts a row without transferring ownership of its lifetime to the panel.</summary>
    internal void SetTreeEmbedded(Control? host)
    {
        if (IsDisposed || host is not null && _treeEmbedded && ReferenceEquals(Parent, host) || host is null && !_treeEmbedded) return;
        Point screenOrigin = IsHandleCreated ? PointToScreen(Point.Empty) : Location;
        int clientWidth = ClientSize.Width;
        bool changing = _presentationChanging;
        _presentationChanging = true;
        using var activation = new NonActivatingShowScope(this);
        HideForFolder();
        try
        {
            Parent?.Controls.Remove(this);
            if (host is not null)
            {
                Owner = null;
                TopMost = false;
                TopLevel = false;
                _treeEmbedded = true;
                FormBorderStyle = FormBorderStyle.None;
                IsCollapsed = false;
                host.Controls.Add(this);
                SetMinimumSize();
                ClientSize = new Size(Math.Max(Px(80), clientWidth), PreferredTreeRowHeight);
            }
            else
            {
                _treeEmbedded = false;
                _treeIndent = 0;
                TopLevel = true;
                FormBorderStyle = FormBorderStyle.SizableToolWindow;
                TopMost = true;
                IsCollapsed = false;
                SetMinimumSize();
                Size = SizeFromClientSize(new Size(Math.Max(Px(MinimumClientSize.Width), clientWidth), Px(DefaultClientSize.Height)));
                Location = screenOrigin;
            }
            _expandedSize = Size;
            UpdateBookmark(Bookmark);
            UpdateEmbeddedCardRegion();
        }
        finally { _presentationChanging = changing; }
    }

    internal void SetTreeIndent(int depth)
    {
        int indent = _treeEmbedded ? (int)Math.Min((long)Math.Max(0, depth) * Px(20), Math.Max(0, ClientSize.Width / 3)) : 0;
        if (_treeIndent == indent) return;
        _treeIndent = indent;
        PerformLayout();
    }

    private void UpdateEmbeddedCardRegion()
    {
        if (!_treeEmbedded || ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            if (_embeddedCardRegion is null) return;
            Region = null;
            _embeddedCardRegion.Dispose();
            _embeddedCardRegion = null;
            _embeddedCardRegionSize = Size.Empty;
            return;
        }
        if (_embeddedCardRegion is not null && _embeddedCardRegionSize == ClientSize && _embeddedCardRegionDpi == DeviceDpi) return;
        // DWM rounds top-level stickers, but does not round hosted child HWNDs.
        // Give those rows the same 8-DIP silhouette without adding an outline.
        int diameter = Math.Min(Math.Max(2, Px(16)), Math.Min(ClientSize.Width, ClientSize.Height));
        using var path = new GraphicsPath();
        path.AddArc(0, 0, diameter, diameter, 180, 90);
        path.AddArc(ClientSize.Width - diameter, 0, diameter, diameter, 270, 90);
        path.AddArc(ClientSize.Width - diameter, ClientSize.Height - diameter, diameter, diameter, 0, 90);
        path.AddArc(0, ClientSize.Height - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        var previous = _embeddedCardRegion;
        _embeddedCardRegion = new Region(path);
        Region = _embeddedCardRegion;
        previous?.Dispose();
        _embeddedCardRegionSize = ClientSize;
        _embeddedCardRegionDpi = DeviceDpi;
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        UpdateEmbeddedCardRegion();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        UpdateEmbeddedCardRegion();
    }

    private void UpdateCompactEditStatus(bool showError = false)
    {
        if (showError && _treeEmbedded && IsHandleCreated && Visible)
            _tooltip.Show(_noteStatus.Text, _noteEditor, new Point(0, _noteEditor.Height), 5000);
        if (!ManagedTreeInteractions || _treeEmbedded || !IsEditingNote) return;
        if (_noteStatus.Text is not ("!" or "…" or "↵")) _compactEditStatusText = _noteStatus.Text;
        _compactEditHasError |= showError;
        _noteStatus.Text = _noteSaving ? "…" : _compactEditHasError ? "!" : "↵";
        _noteStatus.AccessibleDescription = _compactEditStatusText;
        _tooltip.SetToolTip(_noteStatus, _compactEditStatusText);
        _tooltip.SetToolTip(_noteEditor, _compactEditStatusText);
        if (showError && IsHandleCreated && Visible)
            _tooltip.Show(_compactEditStatusText, _noteEditor, new Point(0, _noteEditor.Height), 5000);
    }

    // Only the act of showing is non-activating. A real click still activates the window,
    // so its buttons, keyboard navigation and native window move/size commands work.
    protected override bool ShowWithoutActivation => true;

    protected override void SetVisibleCore(bool value)
    {
        if (_treeEmbedded || !value || Visible)
        {
            base.SetVisibleCore(value);
            return;
        }

        var recent = Form.ActiveForm as RecentForm;
        nint recentWindow = recent is { IsDisposed: false, IsHandleCreated: true, Visible: true }
            && GetForegroundWindow() == recent.Handle ? recent.Handle : nint.Zero;
        // WinForms reapplies TopMost while creating the first handle and focuses
        // a child after Show(), even with ShowWithoutActivation. Veto only this
        // sticker's activation/focus during the synchronous show on this UI thread.
        // No global hook, permanent window style, or focus restoration is needed.
        using (new NonActivatingShowScope(this))
            base.SetVisibleCore(true);

        // Keep newly revealed children behind the list only while that same
        // list is still foreground. Never reactivate it after the user leaves.
        if (!IsDisposed && IsHandleCreated && Visible && recentWindow != nint.Zero &&
            recent is { IsDisposed: false, IsHandleCreated: true, Visible: true } &&
            recent.Handle == recentWindow && GetForegroundWindow() == recentWindow)
            SetWindowPos(Handle, recentWindow, 0, 0, 0, 0, 0x0013); // SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE
    }

    internal sealed class NonActivatingShowScope : IDisposable
    {
        // Keep the native callback rooted even if removing a hook ever fails.
        private static readonly HookProc Callback = FilterActivation;
        [ThreadStatic] private static NonActivatingShowScope? _current;
        private readonly NonActivatingShowScope? _previous;
        private readonly Form _form;
        private nint _hook;

        internal NonActivatingShowScope(Form form)
        {
            _form = form;
            _previous = _current;
            _hook = SetWindowsHookEx(5, Callback, nint.Zero, GetCurrentThreadId()); // WH_CBT, this thread only
            if (_hook == nint.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            _current = this;
        }

        public void Dispose()
        {
            if (_hook == nint.Zero) return;
            // Remove the veto before unhooking. A surviving hook is harmless
            // once its scope ends, and nested shows retain their outer scope.
            _current = _previous;
            nint hook = _hook;
            _hook = nint.Zero;
            UnhookWindowsHookEx(hook);
        }

        private static nint FilterActivation(int code, nint target, nint data)
        {
            if (code is 5 or 9) // HCBT_ACTIVATE / HCBT_SETFOCUS
            {
                for (var scope = _current; scope is not null; scope = scope._previous)
                {
                    var form = scope._form;
                    if (!form.IsDisposed && form.IsHandleCreated &&
                        (target == form.Handle || code == 9 && IsChild(form.Handle, target)))
                        return new nint(1);
                }
            }
            return CallNextHookEx(nint.Zero, code, target, data);
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.Style &= ~0x00C00000; // WS_CAPTION: retain the native resize frame without a duplicate title bar.
            return parameters;
        }
    }

    public StickerForm(Bookmark bookmark)
    {
        Bookmark = bookmark;
        SuspendLayout();
        _bodyFont = new Font("맑은 고딕", 9F);
        Font = _bodyFont;
        _titleFont = new Font(Font.FontFamily, 9.5F, FontStyle.Bold);
        _smallFont = new Font(Font.FontFamily, 8.5F);
        _noteFont = new Font(Font.FontFamily, 9.5F);
        ForeColor = UiStyle.Ink;
        BackColor = Paper;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.SizableToolWindow;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        SizeGripStyle = SizeGripStyle.Hide;
        DoubleBuffered = true;
        _ownedIcon = Branding.CreateApplicationIcon();
        Icon = _ownedIcon;

        _header.BackColor = Paper;
        _header.Visible = false;
        _header.TabIndex = 4;
        _header.AccessibleName = "스티커 이동 영역";
        _header.Cursor = Cursors.SizeAll;
        _kind.Font = _smallFont;
        _kind.ForeColor = UiStyle.Accent;
        _kind.AutoEllipsis = true;
        _kind.TextAlign = ContentAlignment.MiddleLeft;
        _kind.Cursor = Cursors.SizeAll;
        _kind.UseMnemonic = false;
        _typeIcon.SizeMode = PictureBoxSizeMode.Zoom;
        _typeIcon.AccessibleName = "책갈피 파일 종류 아이콘";
        _typeIcon.Cursor = Cursors.SizeAll;
        _typeIcon.TabStop = false;
        _treeMark.Font = _smallFont;
        _treeMark.ForeColor = UiStyle.Accent;
        _treeMark.BackColor = Paper;
        _treeMark.TextAlign = ContentAlignment.MiddleCenter;
        _treeMark.Cursor = Cursors.SizeAll;
        _treeMark.UseMnemonic = false;
        _treeMark.MouseDown += DragHeader;
        ConfigureButton(_collapse, "접기", "스티커 접기", 4);
        ConfigureButton(_options, "•••", "스티커 더 보기", 5);
        _collapse.Font = _smallFont;
        _options.Font = _smallFont;
        _header.Controls.AddRange([_typeIcon, _kind, _collapse, _options]);
        _header.MouseDown += DragHeader;
        _typeIcon.MouseDown += DragHeader;
        _kind.MouseDown += DragHeader;
        _tooltip.SetToolTip(_header, "드래그하여 이동 · 창 가장자리를 드래그하여 크기 조절");
        _tooltip.SetToolTip(_kind, "드래그하여 이동 · 창 가장자리를 드래그하여 크기 조절");

        ConfigureButton(_title, "", "책갈피 제목 · 메모 편집", 1);
        _title.Font = _titleFont;
        _title.ForeColor = UiStyle.Ink;
        _title.AutoEllipsis = true;
        _title.TextAlign = ContentAlignment.TopLeft;
        _title.Padding = Padding.Empty;
        _title.Cursor = Cursors.SizeAll;
        _title.Click += (_, _) => RequestNoteEdit();
        _title.DoubleClick += (_, _) => RequestNoteEdit();
        _title.DragRequested += (_, _) => BeginPointerMove(_title.DragOrigin);
        _title.MouseDown += SelectionPointerDown;
        _title.MouseUp += SelectionPointerUp;
        _reminderBell.Paint += (_, e) => ReminderBell.Draw(e.Graphics, _reminderBell.ClientRectangle);
        _reminderBell.MouseDown += DragHeader;
        _reminderBell.Cursor = Cursors.SizeAll;
        _reminderBell.ContextMenuStrip = _menu;
        _resumeStatus.Font = _smallFont;
        _resumeStatus.UseCompatibleTextRendering = false; // Match the GDI line height used by OnLayout.
        _resumeStatus.ForeColor = Color.FromArgb(138, 80, 43);
        _resumeStatus.AutoEllipsis = true;
        _resumeStatus.UseMnemonic = false;
        _resumeStatus.AccessibleName = "바로가기 상태";

        _noteEditor.Font = _noteFont;
        _noteEditor.BackColor = Paper;
        _noteEditor.ForeColor = UiStyle.Ink;
        _noteEditor.BorderStyle = BorderStyle.FixedSingle;
        _noteEditor.Multiline = false;
        _noteEditor.MaxLength = 500;
        _noteEditor.TabIndex = 0;
        _noteEditor.AccessibleName = "스티커 메모 입력";
        _noteEditor.AccessibleDescription = "한 줄, 최대 500자. 다른 창으로 이동하면 자동저장합니다. Enter로 저장, Esc로 취소합니다.";
        _noteEditor.CompositionEnded += QueueNoteAutoSave;
        _noteStatus.Font = _smallFont;
        _noteStatus.ForeColor = UiStyle.Muted;
        _noteStatus.AccessibleName = "메모 저장 상태";
        _noteStatus.UseMnemonic = false;
        ConfigureButton(_cancelNote, "취소", "스티커 메모 편집 취소", 1);
        _cancelNote.Click += (_, _) => CancelNoteEdit();

        ConfigureButton(_delete, "지우기", "스티커와 목록에서 책갈피 지우기", 6);
        _delete.ForeColor = UiStyle.Muted;
        _delete.FlatAppearance.MouseOverBackColor = Color.FromArgb(249, 232, 225);
        _tooltip.SetToolTip(_delete, "스티커와 목록에서 함께 지웁니다. 원본 파일은 유지됩니다. (Ctrl+Delete)");
        ConfigureButton(_resume, "", "바로가기", 0);
        _resume.BackColor = UiStyle.Accent;
        _resume.ForeColor = Color.White;
        _resume.FlatAppearance.MouseOverBackColor = Color.FromArgb(20, 91, 84);
        _resume.FlatAppearance.MouseDownBackColor = Color.FromArgb(16, 78, 72);
        _tooltip.SetToolTip(_resume, "바로가기 (Ctrl+Enter)");
        AcceptButton = _resume;

        _collapseMenu = new ToolStripMenuItem("스티커 접기", null, (_, _) => ToggleCollapsed());
        _copyMenu = new ToolStripMenuItem("전체 경로/URL 복사", null, (_, _) => CopyLocation());
        _relinkMenu = new ToolStripMenuItem("위치 다시 지정", null, (_, _) => { if (!_busy && !IsEditingNote) RelinkRequested?.Invoke(Bookmark); });
        _undoMenu = new ToolStripMenuItem("마지막 변경 되돌리기", null, (_, _) => { if (!IsEditingNote) UndoRequested?.Invoke(); }) { ShortcutKeyDisplayString = "Ctrl+Z" };
        _deleteMenu = new ToolStripMenuItem("책갈피 지우기", null, (_, _) => { if (!_busy && !IsEditingNote) DeleteRequested?.Invoke(Bookmark); }) { ShortcutKeyDisplayString = "Ctrl+Delete" };
        _detachMenu = new ToolStripMenuItem("최상위로 꺼내기", null, (_, _) =>
        {
            if (!_busy && !IsEditingNote && Bookmark.ParentId is not null) DetachRequested?.Invoke(Bookmark);
        });
        _colorMenu = BookmarkColors.CreateMenu(() => Bookmark, (value, color) => ColorChangeRequested?.Invoke(value, color), () => !_busy && !_noteSaving);
        _noteMenu = new ToolStripMenuItem("메모 편집", null, (_, _) => RequestNoteEdit()) { ShortcutKeyDisplayString = "Ctrl+E" };
        _reminderMenu = new ToolStripMenuItem("업무 알림…", null, (_, _) =>
        {
            if (!Bookmark.IsFolder && !_busy && !IsEditingNote) ReminderRequested?.Invoke(Bookmark);
        });
        _folderToggleMenu = new ToolStripMenuItem("폴더 열기", null, (_, _) => RequestFolderToggle());
        _renameFolderMenu = new ToolStripMenuItem("이름 변경", null, (_, _) => RequestNoteEdit()) { ShortcutKeyDisplayString = "F2" };
        _createFolderMenu = new ToolStripMenuItem("새 폴더", null, (_, _) =>
        {
            if (!_busy && !IsEditingNote) CreateFolderRequested?.Invoke(Bookmark.IsFolder ? Bookmark.Id : Bookmark.ParentId);
        });
        _sortNameMenu = new ToolStripMenuItem("원본 이름순 정렬", null, (_, _) =>
        {
            if (Bookmark.IsFolder && !_busy && !IsEditingNote) SortChildrenRequested?.Invoke(Bookmark, BookmarkSortMode.Name);
        });
        _sortRecentMenu = new ToolStripMenuItem("최근 저장순 정렬", null, (_, _) =>
        {
            if (Bookmark.IsFolder && !_busy && !IsEditingNote) SortChildrenRequested?.Invoke(Bookmark, BookmarkSortMode.Recent);
        });
        _moveMenu = new ToolStripMenuItem("스티커 이동", null, (_, _) => BeginWindowMove());
        _hideMenu = new ToolStripMenuItem("이 스티커 숨기기", null, (_, _) => RequestHide()) { ShortcutKeyDisplayString = "Esc" };
        _menu.Items.AddRange([
            _folderToggleMenu, _renameFolderMenu, _createFolderMenu, _sortNameMenu, _sortRecentMenu, _noteMenu, _reminderMenu,
            _collapseMenu,
            _colorMenu,
            _detachMenu,
            _moveMenu,
            _hideMenu,
            new ToolStripSeparator(),
            new ToolStripMenuItem("목록으로 찾기", null, (_, _) => ShowListRequested?.Invoke()),
            new ToolStripMenuItem("설정…", null, (_, _) => SettingsRequested?.Invoke()),
            new ToolStripMenuItem("스티커 모두 숨기기", null, (_, _) => HideAllRequested?.Invoke()),
            new ToolStripSeparator(),
            _copyMenu,
            _relinkMenu,
            _deleteMenu,
            _undoMenu
        ]);
        _menu.Font = Font;
        _menu.Opening += (_, _) => UpdateMenu();
        _menu.Closed += (_, _) => QueueNoteAutoSave();
        ContextMenuStrip = _menu;
        _title.ContextMenuStrip = _menu;
        _resume.ContextMenuStrip = _menu;
        _resumeStatus.ContextMenuStrip = _menu;
        MouseDown += DragHeader;
        foreach (Control dragSurface in new Control[] { this, _treeMark, _header, _typeIcon, _kind, _reminderBell })
        {
            dragSurface.MouseDown += SelectionPointerDown;
            dragSurface.MouseUp += SelectionPointerUp;
            dragSurface.MouseMove += ContinueHeaderDrag;
            dragSurface.MouseUp += (_, _) => EndHeaderDrag();
            dragSurface.MouseCaptureChanged += (_, _) =>
            {
                if (ReferenceEquals(_managedPointerSource, dragSurface) && !dragSurface.Capture) EndHeaderDrag();
            };
        }
        _tooltip.SetToolTip(this, "클릭하여 선택 · Ctrl+클릭으로 여러 항목 선택 · 선택한 항목을 드래그하여 함께 이동 · Esc: 선택 해제");
        _treeMark.ContextMenuStrip = _menu;
        _header.ContextMenuStrip = _menu;
        _typeIcon.ContextMenuStrip = _menu;
        _kind.ContextMenuStrip = _menu;
        _options.Click += (_, _) => _menu.Show(_options, new Point(_options.Width, _options.Height), ToolStripDropDownDirection.BelowLeft);
        _collapse.Click += (_, _) => ToggleCollapsed();
        _delete.Click += (_, _) => { if (!_busy && !IsEditingNote) DeleteRequested?.Invoke(Bookmark); };
        _resume.Click += (_, _) => RequestPrimaryAction();
        _resizeGrip.AccessibleName = "스티커 크기 조절";
        _resizeGrip.AccessibleRole = AccessibleRole.Grip;
        _resizeGrip.TabStop = false;
        _resizeGrip.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) BeginPointerResize();
        };
        _tooltip.SetToolTip(_resizeGrip, "드래그하여 크기 조절 · 접힌 스티커는 너비 조절");
        Controls.AddRange([_header, _treeMark, _title, _reminderBell, _resumeStatus, _noteEditor, _noteStatus, _cancelNote, _delete, _resume, _resizeGrip]);
        foreach (Control control in new Control[] { _title, _resume, _noteEditor, _cancelNote })
            control.Enter += (_, _) => { if (_treeEmbedded) RequestGroupActivation?.Invoke(this); };
        _layoutReady = true;
        UpdateBookmark(bookmark);
        ApplyPresentation(false, false);
        SetMinimumSize();
        // Use outer bounds so Form does not reapply captioned ClientSize during
        // native handle creation after our CreateParams removes that caption.
        Size = DefaultExpandedSize;
        _expandedSize = Size;
        ResumeLayout(false);
        PerformLayout();
    }

    public void UpdateBookmark(Bookmark value)
    {
        Bookmark = value;
        ApplyBookmarkColor();
        string title = PresentationTitle(value);
        Text = $"{title} · 업무 책갈피";
        AccessibleName = $"책갈피 스티커: {title}";
        _kind.Text = IsCollapsed ? title : KindLabel(value.Target.Kind);
        UpdateTypeIcon();
        _title.Text = title;
        _title.Cursor = Cursors.SizeAll;
        _title.AccessibleName = value.IsFolder ? "폴더 이름 · 이름 변경" : "책갈피 제목 · 메모 편집";
        UpdateTreeMark();
        string? issue = value.LastResumeResult switch
        {
            ResultCode.TargetUnavailable => "지난번에 열 때 대상에 접근하지 못했습니다.",
            ResultCode.OpenedPositionFailed => "파일은 열렸지만 작업 위치로 이동하지 못했습니다.",
            ResultCode.ResumeOutcomeUnknown => "처리 결과를 확인하지 못했습니다. 대상 앱을 확인해 주세요.",
            ResultCode.AppBusy => "편집이나 대화상자를 마친 뒤 다시 시도해 주세요.",
            _ => null
        };
        _resumeStatus.Text = value.LastResumeResult switch
        {
            ResultCode.TargetUnavailable => "지난번에 열 때 접근하지 못했습니다.",
            ResultCode.OpenedPositionFailed => "작업 위치로 이동하지 못했습니다.",
            ResultCode.ResumeOutcomeUnknown => "대상 앱에서 결과를 확인해 주세요.",
            ResultCode.AppBusy => "대상 앱에서 편집을 마쳐 주세요.",
            _ => ""
        };
        bool empty = string.IsNullOrWhiteSpace(value.Note);
        string details = title + (value.IsFolder ? "\n책갈피 폴더 · " + (value.FolderExpanded ? "열림" : "닫힘")
            : "\n" + value.DisplayName + "\n" + UiStyle.Location(value)) + $"\n저장: {value.CapturedAtUtc.ToLocalTime():yyyy.MM.dd HH:mm}";
        if (_parentTitle is not null) details += $"\n상위 책갈피: {_parentTitle} · {_treeDepth}단계";
        if (_childCount > 0) details += $"\n하위 책갈피 {_childCount}개 · 함께 드래그하여 이동";
        if (value.Target.HadUnsavedChanges == true) details += "\n저장 당시 문서에 미저장 변경이 있었습니다.";
        if (value.LastResumeResult == ResultCode.TargetUnavailable)
        {
            string recovery = value.Target.Kind == TargetKind.WebPage ? "우클릭 메뉴에서 웹 주소를 수정할 수 있습니다."
                : UiStyle.CanRelink(value) ? "우클릭 메뉴에서 위치를 다시 지정할 수 있습니다." : "대상 앱과 저장한 주소를 확인한 뒤 다시 시도해 주세요.";
            details += "\n" + recovery;
            issue += " " + recovery;
        }
        string dragHint = ManagedTreeInteractions
            ? value.ParentId is not null
                ? "드래그: 순서·폴더 변경 · 바탕화면에 놓기: 최상위로 꺼내기 · Alt: 이동 취소"
                : "드래그: 트리 이동 · 대상 중앙에 놓기: 폴더로 묶기/넣기 · Alt: 위치만 이동"
            : "다른 스티커 위에 놓아 폴더로 묶기/넣기 · Alt: 묶지 않고 자유 이동";
        const string selectionHint = "Ctrl+클릭: 선택 추가/해제 · 선택한 항목을 드래그하여 함께 이동 · Esc: 선택 해제";
        _tooltip.SetToolTip(_title, details + (value.IsFolder ? "\n클릭하여 선택 · 더블클릭/F2로 이름 변경\n왼쪽 버튼: 폴더 열기/닫기" : "\n클릭하여 선택 · 더블클릭/F2로 메모 편집") + "\n" + selectionHint + "\n" + dragHint);
        _tooltip.SetToolTip(this, "클릭하여 선택 · " + selectionHint + "\n" + dragHint);
        _tooltip.SetToolTip(_kind, details + "\n드래그하여 이동");
        _tooltip.SetToolTip(_resumeStatus, issue is null ? "" : issue + "\n" + details);
        _title.AccessibleDescription = details + "\n한 번 클릭하여 선택하고 Ctrl+클릭으로 여러 항목을 선택하여 함께 이동합니다. 더블클릭 또는 F2, Ctrl+E로 " +
            (value.IsFolder ? "이름을 변경합니다. 왼쪽 버튼으로 폴더를 열고 닫습니다." : empty ? "메모를 추가합니다." : "메모를 편집합니다.") +
            " " + dragHint;
        _resumeStatus.AccessibleDescription = issue;
        RefreshActionState();
        PerformLayout();
        // A refresh updates the saved bookmark, never the editor's in-progress draft.
    }

    internal void SetHierarchy(int depth, string? parentTitle, int childCount)
    {
        if (_treeDepth == depth && _parentTitle == parentTitle && _childCount == childCount) return;
        _treeDepth = depth;
        _parentTitle = parentTitle;
        _childCount = childCount;
        UpdateBookmark(Bookmark);
    }

    internal void SetReminderHint(string? hint)
    {
        if (IsDisposed || _reminderHint == hint) return;
        _reminderHint = hint;
        _reminderBell.AccessibleName = hint;
        _tooltip.SetToolTip(_reminderBell, hint);
        _reminderBell.Visible = _reminderHint is not null && !IsEditingNote;
        PerformLayout();
    }

    private void UpdateTreeMark()
    {
        _treeMark.Text = Bookmark.IsFolder ? _childCount > 99 ? "99+" : _childCount.ToString(CultureInfo.InvariantCulture) : _treeDepth > 0 ? "↳" : "┬";
        _treeMark.AccessibleName = Bookmark.IsFolder ? $"책갈피 폴더 · 하위 항목 {_childCount}개 · {(Bookmark.FolderExpanded ? "열림" : "닫힘")}" :
            _treeDepth > 0 ? $"{_parentTitle}의 하위 책갈피, {_treeDepth}단계" : $"하위 책갈피 {_childCount}개";
        _tooltip.SetToolTip(_treeMark, _treeMark.AccessibleName + "\n드래그하면 하위 책갈피도 함께 이동합니다.\n우클릭: 폴더와 책갈피 메뉴");
    }

    internal void SetDropTarget(bool value)
    {
        if (_dropTarget == value) return;
        _dropTarget = value;
        ApplyBookmarkColor();
        UpdateSelectionDescription();
        Invalidate(true);
    }

    internal void SetSelection(bool value)
    {
        if (_selectedForMove == value) return;
        _selectedForMove = value;
        UpdateSelectionDescription();
        Invalidate();
    }

    private void UpdateSelectionDescription() => AccessibleDescription = _dropTarget
        ? Bookmark.IsFolder ? "여기에 놓으면 이 폴더 안으로 이동합니다." : "여기에 놓으면 선택한 항목을 새 폴더로 묶습니다."
        : _selectedForMove ? "함께 이동할 책갈피로 선택됨. Ctrl+클릭으로 선택을 해제합니다." : null;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!_selectedForMove || ClientSize.Width < 8 || ClientSize.Height < 8) return;
        float width = Math.Max(2F, DeviceDpi / 48F);
        float inset = width / 2;
        var bounds = new RectangleF(inset, inset, ClientSize.Width - width, ClientSize.Height - width);
        float diameter = Math.Min(Px(14), Math.Min(bounds.Width, bounds.Height));
        using var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        var previous = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(UiStyle.Accent, width);
        e.Graphics.DrawPath(pen, path);
        e.Graphics.SmoothingMode = previous;
    }

    private void ApplyBookmarkColor()
    {
        var palette = BookmarkColors.Get(Bookmark.Color);
        Color paper = _dropTarget ? Color.FromArgb(209, 235, 225) : palette.Paper;
        BackColor = paper;
        foreach (Control control in new Control[] { _header, _typeIcon, _kind, _treeMark, _title, _reminderBell, _resumeStatus, _noteEditor, _noteStatus, _collapse, _options, _cancelNote, _delete, _resizeGrip })
            control.BackColor = paper;
        foreach (Button button in new Button[] { _title, _collapse, _options, _cancelNote, _delete })
        {
            button.FlatAppearance.MouseOverBackColor = palette.Hover;
            button.FlatAppearance.MouseDownBackColor = palette.Rule;
        }
        _delete.FlatAppearance.MouseOverBackColor = Color.FromArgb(249, 232, 225);
        BookmarkColors.UpdateMenu(_colorMenu, Bookmark, !_busy && !_noteSaving);
        Invalidate(true);
    }

    public void SetBusy(bool busy)
    {
        _busy = busy;
        RefreshActionState();
    }

    public void BeginNoteEdit(Func<string, Task> saveNote)
    {
        ArgumentNullException.ThrowIfNull(saveNote);
        if (IsDisposed || _busy || Bookmark.IsFolder) return;
        BeginTextEdit(saveNote, folderName: false);
    }

    public void BeginFolderRename(Func<string, Task> saveName)
    {
        ArgumentNullException.ThrowIfNull(saveName);
        if (IsDisposed || _busy || !Bookmark.IsFolder) return;
        BeginTextEdit(saveName, folderName: true);
    }

    private void BeginTextEdit(Func<string, Task> saveText, bool folderName)
    {
        if (!IsEditingNote)
        {
            Rectangle restingBounds = Bounds;
            Size restingExpandedSize = ExpandedSize;
            bool restingCollapsed = IsCollapsed;
            bool needsSpace = ClientSize.Height < Px(96) && (!ManagedTreeInteractions || _treeEmbedded);
            _noteRestoreBounds = restingBounds;
            _noteRestoreExpandedSize = restingExpandedSize;
            _noteRestoreCollapsed = restingCollapsed;
            _noteEditAnchor = Location;
            _saveNoteCallback = saveText;
            _editingFolderName = folderName;
            _noteAutoSavePending = false;
            _noteEditor.MaxLength = folderName ? 100 : 500;
            _noteEditor.AccessibleName = folderName ? "폴더 이름 입력" : "스티커 메모 입력";
            _noteEditor.AccessibleDescription = $"한 줄, 최대 {_noteEditor.MaxLength}자. 다른 창으로 이동하면 자동저장합니다. Enter로 저장, Esc로 취소합니다.";
            _noteStatus.AccessibleName = folderName ? "폴더 이름 저장 상태" : "메모 저장 상태";
            _cancelNote.AccessibleName = folderName ? "폴더 이름 편집 취소" : "스티커 메모 편집 취소";
            _noteEditor.Text = folderName ? Bookmark.DisplayName : Bookmark.Note;
            _noteEditor.SelectionStart = _noteEditor.TextLength;
            if (folderName) _noteEditor.SelectAll();
            _noteStatus.Text = "Enter 저장 · Esc 취소 · 자동저장";
            _compactEditHasError = false;
            _noteStatus.ForeColor = UiStyle.Muted;
            bool changing = _presentationChanging;
            _presentationChanging = true;
            SuspendLayout();
            try
            {
                IsCollapsed = false;
                SetMinimumSize();
                if (needsSpace)
                {
                    Height = Math.Max(Height, SizeFromClientSize(new Size(ClientSize.Width, Px(96))).Height);
                    // This automatic correction is not a user move. Only movement
                    // after the final anchor contributes to the persisted placement.
                    if (!ManagedTreeInteractions && !_treeEmbedded)
                    {
                        Rectangle area = Screen.FromRectangle(restingBounds).WorkingArea;
                        Location = new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)),
                            Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
                    }
                }
                _noteEditAnchor = Location;
                RefreshActionState();
            }
            finally
            {
                ResumeLayout(true);
                _presentationChanging = changing;
            }
            FootprintChanged?.Invoke(this);
        }
        if (!Visible) Show();
        if (_treeEmbedded) Parent?.FindForm()?.Activate();
        else Activate();
        _noteEditor.Focus();
    }

    private void RequestNoteEdit()
    {
        if (IsEditingNote) _noteEditor.Focus();
        else if (!_busy)
        {
            if (Bookmark.IsFolder) RenameFolderRequested?.Invoke(Bookmark);
            else NoteRequested?.Invoke(Bookmark);
        }
    }

    private void RequestFolderToggle()
    {
        if (Bookmark.IsFolder && !_busy && !IsEditingNote) FolderToggleRequested?.Invoke(Bookmark);
    }

    private void RequestPrimaryAction()
    {
        if (_busy || IsEditingNote) return;
        if (Bookmark.IsFolder) RequestFolderToggle();
        else ResumeRequested?.Invoke(Bookmark);
    }

    internal void HideForFolder()
    {
        // Closing an ancestor retains the editor and its draft. In particular,
        // do not manufacture a focus-loss save just because the manager hid it.
        _noteAutoSavePending = false;
        _hidingForFolder = true;
        try { Hide(); }
        finally { _hidingForFolder = false; }
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!IsEditingNote || _noteSaving || _hidingForFolder || IsDisposed || Disposing) return;
        _noteAutoSavePending = true;
        QueueNoteAutoSave();
    }

    protected override void OnActivated(EventArgs e)
    {
        _noteAutoSavePending = false;
        base.OnActivated(e);
        if (ManagedTreeInteractions) RequestGroupActivation?.Invoke(this);
    }

    protected override void OnEnter(EventArgs e)
    {
        base.OnEnter(e);
        _noteAutoSavePending = false;
        if (_treeEmbedded) RequestGroupActivation?.Invoke(this);
    }

    protected override void OnLeave(EventArgs e)
    {
        base.OnLeave(e);
        if (_treeEmbedded) NotifyHostDeactivated();
    }

    internal void NotifyHostDeactivated()
    {
        if (!IsEditingNote || _noteSaving || _hidingForFolder || IsDisposed || Disposing) return;
        _noteAutoSavePending = true;
        QueueNoteAutoSave();
    }

    internal async Task<bool> CommitPendingEditAsync()
    {
        if (!IsEditingNote || IsDisposed) return true;
        while (_noteEditor.IgnoreSubmit)
        {
            if (_noteEditor.IsComposing)
            {
                _noteEditor.Focus();
                return false;
            }
            // IME_ENDCOMPOSITION can precede the final native text update.
            // A hide/fold/exit must not bypass the same settling period as Enter.
            await Task.Delay(120);
            if (!IsEditingNote || IsDisposed) return true;
        }
        if (_noteSaving && _noteSaveCompletion is { } pending) return await pending.Task;
        await SaveNoteAsync();
        return !IsEditingNote || IsDisposed;
    }

    private void QueueNoteAutoSave()
    {
        if (!_noteAutoSavePending || _noteAutoSaveQueued || IsDisposed || Disposing || !IsHandleCreated) return;
        _noteAutoSaveQueued = true;
        // Let native focus and IME messages finish before reading the draft.
        // Moving between controls or opening this sticker's own menu is not a
        // move to another window. CompositionEnded/menu Closed will retry.
        BeginInvoke((Action)(async () =>
        {
            try
            {
                while (true)
                {
                    if (!_noteAutoSavePending || IsDisposed || Disposing || !IsEditingNote || _noteSaving) return;
                    if (ContainsFocus) { _noteAutoSavePending = false; return; }
                    if (_noteEditor.IsComposing || _menu.Visible) return;
                    // One posted callback can run before a later IME result. Keep
                    // the editor writable until the existing end-of-composition
                    // suppression interval has elapsed, then recheck its state.
                    if (_noteEditor.IgnoreSubmit) { await Task.Delay(120); continue; }
                    _noteAutoSavePending = false;
                    await SaveNoteAsync();
                    return;
                }
            }
            finally { _noteAutoSaveQueued = false; }
        }));
    }

    private async Task SaveNoteAsync()
    {
        if (!IsEditingNote || _noteSaving || IsDisposed) return;
        // Changing native edit-control mode can end an IME session. Capture the
        // settled draft before RefreshActionState switches the control read-only.
        string text = _noteEditor.Text.Replace('\r', ' ').Replace('\n', ' ');
        Bookmark revisionBeforeSave = Bookmark;
        _noteAutoSavePending = false;
        _noteSaving = true;
        _compactEditHasError = false;
        var completion = _noteSaveCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _noteStatus.Text = "저장 중…";
        _noteStatus.ForeColor = UiStyle.Muted;
        UpdateCompactEditStatus();
        RefreshActionState();
        try
        {
            if (_editingFolderName) text = BookmarkFolderPolicy.ValidateName(text);
            await _saveNoteCallback!(text);
            if (IsDisposed) return;
            // The callback can publish a newer authoritative revision while this
            // save is awaiting completion. Never replace that row with an older
            // draft; simple callbacks that do not publish still update locally.
            if (ReferenceEquals(Bookmark, revisionBeforeSave))
                Bookmark = _editingFolderName ? Bookmark with { DisplayName = text } : Bookmark with { Note = text };
            RestoreNotePresentation();
            UpdateBookmark(Bookmark);
        }
        catch (BookmarkException exception) when (_editingFolderName && exception.Code == ResultCode.InvalidRequest)
        {
            if (IsDisposed) return;
            _noteStatus.Text = "폴더 이름은 1~100자로 입력해 주세요.";
            _noteStatus.ForeColor = Color.FromArgb(138, 80, 43);
            UpdateCompactEditStatus(showError: true);
        }
        catch
        {
            if (IsDisposed) return;
            _noteStatus.Text = "저장하지 못했습니다. Enter로 재시도";
            _noteStatus.ForeColor = Color.FromArgb(138, 80, 43);
            UpdateCompactEditStatus(showError: true);
        }
        finally
        {
            _noteSaving = false;
            if (!IsDisposed)
            {
                RefreshActionState();
                if (IsEditingNote && ContainsFocus) _noteEditor.Focus();
                else if (!IsEditingNote && ContainsFocus) _title.Focus();
            }
            completion.TrySetResult(!IsEditingNote || IsDisposed);
            if (ReferenceEquals(_noteSaveCompletion, completion)) _noteSaveCompletion = null;
        }
    }

    private void CancelNoteEdit()
    {
        if (!IsEditingNote || _noteSaving) return;
        _noteAutoSavePending = false;
        RestoreNotePresentation();
        _noteEditor.Clear();
        _title.Focus();
    }

    private void RestoreNotePresentation()
    {
        Rectangle? resting = _noteRestoreBounds;
        Rectangle placement = PlacementBounds;
        bool collapsed = _noteRestoreCollapsed;
        Size expanded = _noteRestoreExpandedSize;
        _saveNoteCallback = null;
        _editingFolderName = false;
        if (resting is null) { RefreshActionState(); return; }

        bool changing = _presentationChanging;
        _presentationChanging = true;
        SuspendLayout();
        try
        {
            _noteRestoreBounds = null;
            IsCollapsed = collapsed;
            _expandedSize = expanded;
            SetMinimumSize();
            // Automatic editor expansion is temporary. Explicit native resizing
            // updates the resting size, while movement excludes the initial clamp.
            Bounds = new Rectangle(placement.Location, resting.Value.Size);
            RefreshActionState();
        }
        finally
        {
            ResumeLayout(true);
            _presentationChanging = changing;
        }
        FootprintChanged?.Invoke(this);
    }

    private void RefreshActionState()
    {
        bool editing = IsEditingNote;
        _resume.Enabled = !_busy && !editing;
        _delete.Enabled = !_busy && !editing;
        _collapse.Enabled = !editing;
        _cancelNote.Enabled = !_noteSaving;
        _noteEditor.ReadOnly = _noteSaving;
        AcceptButton = editing || IsCollapsed ? null : _resume;
        _header.Visible = false;
        _delete.Visible = false;
        _title.Visible = !editing;
        _reminderBell.Visible = !editing && _reminderHint is not null;
        _treeMark.Visible = !editing && (Bookmark.IsFolder || _treeDepth > 0 || _childCount > 0);
        _resume.Visible = !IsCollapsed && !editing;
        _resumeStatus.Visible = false;
        _resume.Busy = _busy;
        _resume.IsFolder = Bookmark.IsFolder;
        _resume.FolderExpanded = Bookmark.FolderExpanded;
        _resume.HasIssue = !Bookmark.IsFolder && _resumeStatus.Text.Length > 0;
        _resume.BackColor = Bookmark.IsFolder ? Color.FromArgb(233, 237, 252)
            : _resume.HasIssue && !_busy ? Color.FromArgb(151, 89, 39) : UiStyle.Accent;
        _resume.ForeColor = Bookmark.IsFolder ? Color.FromArgb(69, 84, 142) : Color.White;
        _resume.FlatAppearance.MouseOverBackColor = Bookmark.IsFolder ? Color.FromArgb(219, 226, 248)
            : _resume.HasIssue ? Color.FromArgb(135, 75, 31) : Color.FromArgb(20, 97, 89);
        _resume.FlatAppearance.MouseDownBackColor = Bookmark.IsFolder ? Color.FromArgb(204, 214, 242)
            : _resume.HasIssue ? Color.FromArgb(115, 63, 26) : Color.FromArgb(16, 80, 74);
        string shortcutStatus = _busy ? "처리 중…" : _resumeStatus.AccessibleDescription ?? "";
        string action = Bookmark.IsFolder ? Bookmark.FolderExpanded ? "폴더 닫기" : "폴더 열기" : "바로가기";
        _resume.AccessibleName = action;
        string purpose = Bookmark.IsFolder ? Bookmark.FolderExpanded ? "자식 스티커 접기" : "자식 스티커 펼치기" : "북마크 위치로 이동";
        _resume.AccessibleDescription = purpose + " (Ctrl+Enter)" + (shortcutStatus.Length > 0 ? "\n" + shortcutStatus : "");
        _tooltip.SetToolTip(_resume, purpose + " · " + action + " (Ctrl+Enter)" + (shortcutStatus.Length > 0 ? "\n" + shortcutStatus : ""));
        _resume.Invalidate();
        _resizeGrip.Cursor = IsCollapsed || ManagedTreeInteractions ? Cursors.SizeWE : Cursors.SizeNWSE;
        _tooltip.SetToolTip(_resizeGrip, ManagedTreeInteractions ? "드래그하여 트리 너비 조절" : "드래그하여 크기 조절 · 접힌 스티커는 너비 조절");
        _resizeGrip.Visible = !_treeEmbedded && (!editing || !ManagedTreeInteractions);
        foreach (Control control in new Control[] { _noteEditor, _noteStatus, _cancelNote })
            control.Visible = editing;
        if (editing && ManagedTreeInteractions && !_treeEmbedded) UpdateCompactEditStatus();
    }

    public void FocusResume()
    {
        if (IsEditingNote) _noteEditor.Focus();
        else if (IsCollapsed) _title.Focus();
        else _resume.Focus();
    }

    internal void SetArrangedLocation(Point location)
    {
        Location = location;
        if (_noteRestoreBounds is { } resting)
        {
            // An explicit arrangement replaces the resting location, including
            // the temporary screen-edge correction made when editing began.
            _noteRestoreBounds = new Rectangle(Location, resting.Size);
            _noteEditAnchor = Location;
        }
    }

    public void ApplyPresentation(bool collapsed, bool alwaysOnTop)
    {
        _presentationChanging = true;
        SuspendLayout();
        try
        {
            // Retain the stored-layout API while sticker mode consistently stays
            // above ordinary windows, including layouts saved by older versions.
            TopMost = !_treeEmbedded;
            if (_treeEmbedded || ManagedTreeInteractions) collapsed = false;
            if (IsEditingNote) collapsed = false;
            if (IsCollapsed != collapsed)
            {
                if (collapsed) _expandedSize = Size;
                IsCollapsed = collapsed;
                SetMinimumSize();
                Size = collapsed
                    ? new Size(Width, CollapsedHeight)
                    : new Size(Width, Math.Max(_expandedSize.Height, MinimumSize.Height));
            }
            _kind.Text = collapsed ? PresentationTitle(Bookmark) : KindLabel(Bookmark.Target.Kind);
            _collapse.Text = collapsed ? "펼치기" : "접기";
            _collapse.AccessibleName = collapsed ? "스티커 펼치기" : "스티커 접기";
            _tooltip.SetToolTip(_collapse, collapsed ? "스티커 펼치기 (Ctrl+Space)" : "스티커 접기 (Ctrl+Space)");
            RefreshActionState();
            SizeGripStyle = SizeGripStyle.Hide;
        }
        finally
        {
            ResumeLayout(true);
            _presentationChanging = false;
        }
        Invalidate();
    }

    private void ToggleCollapsed()
    {
        if (Bookmark.IsFolder) { RequestFolderToggle(); return; }
        if (_treeEmbedded || ManagedTreeInteractions) return;
        if (IsEditingNote) { _noteEditor.Focus(); return; }
        ApplyPresentation(!IsCollapsed, TopMost);
        PlacementChanged?.Invoke(this);
    }

    private void SetMinimumSize()
    {
        MaximumSize = Size.Empty;
        if (_treeEmbedded)
        {
            MinimumSize = new Size(Px(80), Px(36));
            return;
        }
        if (ManagedTreeInteractions)
        {
            MinimumSize = SizeFromClientSize(new Size(Px(MinimumClientSize.Width), Px(DefaultClientSize.Height)));
            MaximumSize = new Size(Math.Max(MinimumSize.Width, SystemInformation.MaxWindowTrackSize.Width), MinimumSize.Height);
            return;
        }
        MinimumSize = SizeFromClientSize(new Size(Px(MinimumClientSize.Width),
            IsCollapsed ? Px(36) : IsEditingNote && !ManagedTreeInteractions ? Px(96) : Px(MinimumClientSize.Height)));
        // A zero width with a nonzero maximum height is a real width limit in
        // WinForms; it would also shrink MinimumSize and collapse the note to 42px.
        MaximumSize = IsCollapsed
            ? new Size(Math.Max(MinimumSize.Width, SystemInformation.MaxWindowTrackSize.Width), CollapsedHeight)
            : Size.Empty;
    }

    private int CollapsedHeight => SizeFromClientSize(new Size(Px(MinimumClientSize.Width), Px(36))).Height;
    private int Px(int value) => (int)Math.Round(value * DeviceDpi / 96F);

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (!_layoutReady) return;
        int gap = Px(6), width = ClientSize.Width;
        int contentLeft = gap + _treeIndent;
        bool showBell = !IsEditingNote && _reminderHint is not null;
        // On a narrow embedded row, shrink the decorative indent first.
        if (showBell && _treeEmbedded) contentLeft = Math.Clamp(contentLeft, gap, Math.Max(gap, width - Px(80)));
        int rowHeight = Px(DefaultClientSize.Height), actionSize = Px(28);
        _resume.SetBounds(contentLeft, (rowHeight - actionSize) / 2, actionSize, actionSize);
        int titleHeight = _title.OneLineHeight + Px(2);
        int titleLeft = IsCollapsed ? contentLeft - Px(3) : _resume.Right + gap;
        bool treeMarkVisible = Bookmark.IsFolder || _treeDepth > 0 || _childCount > 0;
        _treeMark.SetBounds(titleLeft, 0, treeMarkVisible ? Px(Bookmark.IsFolder ? 22 : 18) : 0, rowHeight);
        if (treeMarkVisible) titleLeft += _treeMark.Width;
        int gripSize = Px(14);
        _resizeGrip.SetBounds(width - gripSize - Px(2), ClientSize.Height - gripSize - Px(2), gripSize, gripSize);
        int titleRight = width - (_treeEmbedded ? 0 : gripSize) - Px(4);
        if (showBell)
        {
            int bell = Px(16);
            _reminderBell.SetBounds(titleRight - bell, (rowHeight - bell) / 2, bell, bell);
            titleRight = _reminderBell.Left - Px(2);
        }
        _title.SetBounds(titleLeft, Math.Max(0, (rowHeight - titleHeight) / 2), Math.Max(0, titleRight - titleLeft), titleHeight);
        // Failures belong to the shortcut icon and its tooltip, never a second row.
        _resumeStatus.Bounds = Rectangle.Empty;
        int bottom = ClientSize.Height - Px(8);
        _delete.SetBounds(contentLeft, bottom - Px(28), Px(60), Px(28));
        _cancelNote.Bounds = _delete.Bounds;
        _noteEditor.SetBounds(contentLeft, Px(8), Math.Max(1, width - contentLeft - gap), _noteEditor.PreferredHeight);
        int noteStatusTop = _noteEditor.Bottom + Px(4);
        _noteStatus.SetBounds(gap, noteStatusTop, width - gap * 2, Math.Max(0, _cancelNote.Top - Px(2) - noteStatusTop));
        if (IsEditingNote && ManagedTreeInteractions && !_treeEmbedded)
        {
            int cancelWidth = Px(42), statusWidth = Px(18);
            _cancelNote.SetBounds(Math.Max(gap, width - gap - cancelWidth), Math.Max(0, (ClientSize.Height - Px(28)) / 2), cancelWidth, Px(28));
            _noteStatus.SetBounds(_cancelNote.Left - statusWidth, 0, statusWidth, ClientSize.Height);
            _noteStatus.TextAlign = ContentAlignment.MiddleCenter;
            _noteEditor.SetBounds(gap, Math.Max(0, (ClientSize.Height - _noteEditor.PreferredHeight) / 2),
                Math.Max(1, _noteStatus.Left - gap * 2), _noteEditor.PreferredHeight);
        }
        Invalidate();
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0231) // WM_ENTERSIZEMOVE also occurs for resizing.
        {
            _insideSizeMove = true;
            _nativeSizeMoveSize = Size;
            _nativeMoving = false;
            _nativeMoveOrigin = Location;
        }
        // Windows can build the next WM_MOVING rectangle from our last snapped
        // rectangle. Pointer moves must retain their original grip offset so
        // small cursor steps accumulate far enough to escape a magnet.
        if (message.Msg == 0x0216 && message.LParam != nint.Zero && !_presentationChanging)
        {
            if (!_nativeMoving)
            {
                if (!_insideSizeMove) _nativeMoveOrigin = Location;
                _nativeMoving = true;
            }
            var bounds = Marshal.PtrToStructure<MovingRectangle>(message.LParam);
            var proposed = Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
            var snapped = AdjustNativeMoveBounds(proposed, Cursor.Position, ModifierKeys);
            Marshal.StructureToPtr(new MovingRectangle
            {
                Left = snapped.Left, Top = snapped.Top, Right = snapped.Right, Bottom = snapped.Bottom
            }, message.LParam, false);
            message.Result = new nint(1);
            return;
        }
        base.WndProc(ref message);
        if (message.Msg == 0x0084 && ManagedTreeInteractions && !_treeEmbedded) // WM_NCHITTEST: managed roots resize horizontally only.
            message.Result = (int)message.Result switch
            {
                12 or 15 => new nint(1),
                13 or 16 => new nint(10),
                14 or 17 => new nint(11),
                _ => message.Result
            };
        if (message.Msg == 0x0232) // WM_EXITSIZEMOVE; programmatic arrange/resize never reparents.
        {
            bool moved = _nativeMoving && Location != _nativeMoveOrigin;
            bool hadNativeMove = _nativeMoving;
            _insideSizeMove = _nativeMoving = false;
            _pointerMoveOffset = null;
            if (hadNativeMove && !_presentationChanging) NativeMoveCompleted?.Invoke(this, moved);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MovingRectangle { public int Left, Top, Right, Bottom; }

    private Rectangle AdjustNativeMoveBounds(Rectangle proposed, Point cursor, Keys modifiers)
    {
        if (_pointerMoveOffset is { } offset)
            proposed.Location = new Point(cursor.X - offset.X, cursor.Y - offset.Y);
        return AdjustMoveBounds?.Invoke(proposed, modifiers) ?? proposed;
    }


    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        if (!_presentationChanging)
        {
            if (_insideSizeMove && !_nativeMoving && IsEditingNote && _noteRestoreBounds is { } resting)
            {
                bool widthChanged = Width != _nativeSizeMoveSize.Width;
                bool heightChanged = Height != _nativeSizeMoveSize.Height;
                _noteRestoreBounds = new Rectangle(resting.Location, new Size(
                    widthChanged ? Width : resting.Width, heightChanged ? Height : resting.Height));
                _noteRestoreExpandedSize = new Size(widthChanged ? Width : _noteRestoreExpandedSize.Width,
                    heightChanged ? Height : _noteRestoreExpandedSize.Height);
                if (heightChanged) _noteRestoreCollapsed = false;
            }
            if (!IsCollapsed && !IsEditingNote) _expandedSize = Size;
            PlacementChanged?.Invoke(this);
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        double scale = (double)e.DeviceDpiNew / e.DeviceDpiOld;
        Size ScaleSize(Size value) => new((int)Math.Round(value.Width * scale), (int)Math.Round(value.Height * scale));
        if (_insideSizeMove) _nativeSizeMoveSize = ScaleSize(_nativeSizeMoveSize);
        if (_pointerMoveOffset is { } offset)
            _pointerMoveOffset = new Point((int)Math.Round(offset.X * scale), (int)Math.Round(offset.Y * scale));
        Rectangle? resting = _noteRestoreBounds;
        Point restoreOffset = resting.HasValue
            ? new Point(PlacementBounds.Left - Left, PlacementBounds.Top - Top) : Point.Empty;
        if (IsCollapsed) _expandedSize = ScaleSize(_expandedSize);
        bool changing = _presentationChanging;
        _presentationChanging = true;
        try
        {
            base.OnDpiChanged(e);
            SetMinimumSize();
            if (resting is { } saved)
            {
                _noteRestoreBounds = new Rectangle(
                    new Point(Left + (int)Math.Round(restoreOffset.X * scale), Top + (int)Math.Round(restoreOffset.Y * scale)),
                    ScaleSize(saved.Size));
                _noteRestoreExpandedSize = ScaleSize(_noteRestoreExpandedSize);
                _noteEditAnchor = Location;
            }
            UpdateTypeIcon();
            PerformLayout();
        }
        finally { _presentationChanging = changing; }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            RequestHide();
        }
        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (IsEditingNote)
        {
            if (keyData == Keys.Enter || keyData == (Keys.Control | Keys.Enter))
            {
                if (keyData == Keys.Enter && _cancelNote.Focused) { CancelNoteEdit(); return true; }
                if (_noteEditor.IgnoreSubmit) return base.ProcessCmdKey(ref message, keyData);
                _ = SaveNoteAsync();
                return true;
            }
            if (keyData == Keys.Escape)
            {
                if (_noteEditor.IsComposing) return base.ProcessCmdKey(ref message, keyData);
                CancelNoteEdit();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Space)) return true;
            if (keyData == (Keys.Control | Keys.E)) { _noteEditor.Focus(); return true; }
            // Preserve native text editing (Ctrl+Delete/Ctrl+Z) while the draft
            // is active; these keys must never delete or restore a bookmark.
            return base.ProcessCmdKey(ref message, keyData);
        }
        if (_title.Focused && (keyData == Keys.Enter || keyData == Keys.Space)) { RequestNoteEdit(); return true; }
        if (keyData == Keys.Escape)
        {
            if (SelectionClearRequested?.Invoke() != true) RequestHide();
            return true;
        }
        if (keyData == (Keys.Control | Keys.Space)) { ToggleCollapsed(); return true; }
        if (keyData == (Keys.Control | Keys.Z)) { UndoRequested?.Invoke(); return true; }
        if (keyData == (Keys.Control | Keys.E)) { RequestNoteEdit(); return true; }
        if (keyData == Keys.F2) { RequestNoteEdit(); return true; }
        if (keyData == (Keys.Control | Keys.Enter)) { RequestPrimaryAction(); return true; }
        if (keyData == (Keys.Control | Keys.Delete)) { if (!_busy) DeleteRequested?.Invoke(Bookmark); return true; }
        return base.ProcessCmdKey(ref message, keyData);
    }

    private void UpdateMenu()
    {
        _collapseMenu.Text = IsCollapsed ? "스티커 펼치기" : "스티커 접기";
        _collapseMenu.Enabled = !IsEditingNote;
        _collapseMenu.Visible = !Bookmark.IsFolder && !_treeEmbedded && !ManagedTreeInteractions;
        _moveMenu.Visible = !ManagedTreeInteractions && !_treeEmbedded;
        _hideMenu.Text = ManagedTreeInteractions ? "이 트리 숨기기" : "이 스티커 숨기기";
        _copyMenu.Text = Bookmark.Target.Kind == TargetKind.NotepadSnapshot ? "보관 ID 복사" : "전체 경로/URL 복사";
        _copyMenu.Visible = !Bookmark.IsFolder;
        _noteMenu.Visible = !Bookmark.IsFolder;
        ReminderEditorForm.UpdateMenu(_reminderMenu, Bookmark, ReminderSummary);
        _reminderMenu.Enabled = !_busy && !IsEditingNote;
        _folderToggleMenu.Visible = _renameFolderMenu.Visible = Bookmark.IsFolder;
        _sortNameMenu.Visible = _sortRecentMenu.Visible = Bookmark.IsFolder;
        _sortNameMenu.Enabled = _sortRecentMenu.Enabled = !_busy && !IsEditingNote;
        _folderToggleMenu.Text = Bookmark.FolderExpanded ? "폴더 닫기" : "폴더 열기";
        _folderToggleMenu.Enabled = _renameFolderMenu.Enabled = _createFolderMenu.Enabled = !_busy && !IsEditingNote;
        _relinkMenu.Visible = UiStyle.CanRelink(Bookmark);
        _relinkMenu.Text = Bookmark.Target.Kind == TargetKind.WebPage ? "웹 주소 수정…" : "위치 다시 지정";
        _relinkMenu.Enabled = !_busy && !IsEditingNote;
        _undoMenu.Enabled = !IsEditingNote;
        _deleteMenu.Enabled = !_busy && !IsEditingNote;
        _detachMenu.Visible = Bookmark.ParentId is not null;
        _detachMenu.Enabled = !_busy && !IsEditingNote;
        BookmarkColors.UpdateMenu(_colorMenu, Bookmark, !_busy && !_noteSaving);
    }

    private void UpdateTypeIcon()
    {
        string identity = BookmarkTypeIcon.GetIdentity(Bookmark.Target);
        int size = Px(20);
        if (_iconIdentity == identity && _iconSize == size) return;
        _iconIdentity = identity;
        _iconSize = size;
        int revision = ++_iconRevision;
        _iconLookupStarted = false;
        Image? previous = _typeIcon.Image;
        _typeIcon.Image = BookmarkTypeIcon.Create(Bookmark.Target, size);
        previous?.Dispose();
        _typeIcon.AccessibleDescription = KindLabel(Bookmark.Target.Kind);
        if (IsHandleCreated)
        {
            _iconLookupStarted = true;
            _ = LoadTypeIconAsync(Bookmark.Target, size, revision);
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateEmbeddedCardRegion();
        if (!_treeEmbedded && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            // Keep the native resize frame and shadow, with rounded corners and
            // no DWM outline. Older Windows versions retain their native frame.
            uint cornerPreference = 2; // DWMWCP_ROUND
            uint borderColor = 0xFFFFFFFE; // DWMWA_COLOR_NONE
            DwmSetWindowAttribute(Handle, 33, ref cornerPreference, sizeof(uint));
            DwmSetWindowAttribute(Handle, 34, ref borderColor, sizeof(uint));
        }
        if (_layoutReady && !_iconLookupStarted)
        {
            _iconLookupStarted = true;
            _ = LoadTypeIconAsync(Bookmark.Target, _iconSize, _iconRevision);
        }
    }

    private async Task LoadTypeIconAsync(CapturedTarget target, int size, int revision)
    {
        Image? image = null;
        try
        {
            image = await BookmarkTypeIcon.CreateAsync(target, size);
            if (IsDisposed || Disposing || revision != _iconRevision) return;
            Image? previous = _typeIcon.Image;
            _typeIcon.Image = image;
            image = null;
            previous?.Dispose();
        }
        catch
        {
            // The immediate, locally drawn type icon remains usable when the
            // optional Windows association lookup fails during shutdown.
        }
        finally { image?.Dispose(); }
    }

    private void CopyLocation()
    {
        try { Clipboard.SetText(Bookmark.Target.Path); }
        catch (ExternalException) { _tooltip.Show("클립보드에 복사하지 못했습니다. 다시 시도해 주세요.", this, Px(16), Px(50), 3500); }
    }

    private void DragHeader(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if ((ManagedTreeInteractions || _treeEmbedded) && sender is Control surface)
        {
            _managedPointerDown = surface.PointToScreen(e.Location);
            _managedPointerSource = surface;
            surface.Capture = true;
            RequestGroupActivation?.Invoke(this);
            return;
        }
        BeginPointerMove();
    }

    private void SelectionPointerDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || IsEditingNote) return;
        BeginSelectionPointer(ModifierKeys);
    }

    // Keep the modifier snapshot from mouse-down: releasing Ctrl before the
    // button must not turn an additive click into a single selection.
    internal void BeginSelectionPointer(Keys modifiers)
    {
        _selectionPointerActive = true;
        _selectionPointerDragged = false;
        SelectionPointerDownRequested?.Invoke(this, modifiers);
    }

    private void SelectionPointerUp(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) EndSelectionPointer();
    }

    internal void EndSelectionPointer()
    {
        if (!_selectionPointerActive) return;
        _selectionPointerActive = false;
        SelectionPointerUpRequested?.Invoke(this, _selectionPointerDragged);
    }

    private void ContinueHeaderDrag(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _managedPointerDown is not { } origin || sender is not Control surface) return;
        Size threshold = SystemInformation.DragSize;
        var clickArea = new Rectangle(origin.X - threshold.Width / 2, origin.Y - threshold.Height / 2, threshold.Width, threshold.Height);
        if (clickArea.Contains(surface.PointToScreen(e.Location))) return;
        EndHeaderDrag();
        BeginPointerMove(origin);
    }

    private void EndHeaderDrag()
    {
        Control? source = _managedPointerSource;
        _managedPointerDown = null;
        _managedPointerSource = null;
        if (source is { IsDisposed: false }) source.Capture = false;
    }

    private void BeginPointerMove(Point? pointerDown = null)
    {
        if (IsDisposed) return;
        _selectionPointerDragged = true;
        if (ManagedTreeInteractions || _treeEmbedded)
        {
            Point dragOrigin = pointerDown ?? Cursor.Position;
            if (TreeDragRequested is not null) TreeDragRequested.Invoke(this, dragOrigin);
            else EmbeddedDragRequested?.Invoke(this, dragOrigin);
            return;
        }
        ReleaseCapture();
        Point cursor = Cursor.Position;
        int position = unchecked((int)((uint)(ushort)cursor.X | ((uint)(ushort)cursor.Y << 16)));
        Point origin = pointerDown ?? cursor;
        _pointerMoveOffset = new Point(origin.X - Left, origin.Y - Top);
        try { SendMessage(Handle, 0x00A1, (nint)2, (nint)position); } // WM_NCLBUTTONDOWN / HTCAPTION
        finally { _pointerMoveOffset = null; }
    }

    private void BeginPointerResize()
    {
        if (IsDisposed || _treeEmbedded) return;
        Activate();
        ReleaseCapture();
        Point cursor = Cursor.Position;
        int position = unchecked((int)((uint)(ushort)cursor.X | ((uint)(ushort)cursor.Y << 16)));
        SendMessage(Handle, 0x00A1, (nint)(IsCollapsed || ManagedTreeInteractions ? 11 : 17), (nint)position); // HTRIGHT / HTBOTTOMRIGHT
    }

    private void BeginWindowMove()
    {
        if (IsDisposed) return;
        if (ManagedTreeInteractions || _treeEmbedded) { BeginPointerMove(); return; }
        ReleaseCapture();
        SendMessage(Handle, 0x0112, (nint)0xF010, nint.Zero); // WM_SYSCOMMAND / SC_MOVE
    }

    private static string KindLabel(TargetKind kind) => kind switch
    {
        TargetKind.ExcelCell => "Excel",
        TargetKind.WordPosition => "Word",
        TargetKind.PowerPointSlide => "PowerPoint",
        TargetKind.PdfPage => "PDF",
        TargetKind.WebPage => "웹 페이지",
        TargetKind.Folder => "폴더",
        TargetKind.BookmarkFolder => "책갈피 폴더",
        TargetKind.NotepadSnapshot or TargetKind.NotepadPosition => "메모장",
        _ => "파일"
    };

    private static string PresentationTitle(Bookmark bookmark)
    {
        if (bookmark.IsFolder) return bookmark.DisplayName;
        if (!string.IsNullOrWhiteSpace(bookmark.Note)) return bookmark.Note.Trim();
        CapturedTarget target = bookmark.Target;
        if (target.Kind == TargetKind.NotepadSnapshot) return bookmark.DisplayName;
        if (target.Kind is TargetKind.WebPage or TargetKind.Folder || OfficeLocation.IsWebTarget(target)) return target.Path;
        string name = Path.GetFileName(target.Path);
        return string.IsNullOrWhiteSpace(name) ? bookmark.DisplayName : name;
    }

    private static void ConfigureButton(Button button, string text, string accessibleName, int tabIndex)
    {
        button.Text = text;
        button.AccessibleName = accessibleName;
        button.TabIndex = tabIndex;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Hover;
        button.FlatAppearance.MouseDownBackColor = Rule;
        button.UseVisualStyleBackColor = false;
        button.BackColor = Paper;
        button.ForeColor = UiStyle.Muted;
        button.Cursor = Cursors.Hand;
        button.UseMnemonic = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Region = null;
            _embeddedCardRegion?.Dispose();
            _embeddedCardRegion = null;
            _iconRevision++;
            _typeIcon.Image?.Dispose();
            _typeIcon.Image = null;
            _menu.Dispose();
            _tooltip.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            _ownedIcon.Dispose();
            _titleFont.Dispose();
            _smallFont.Dispose();
            _noteFont.Dispose();
            _bodyFont.Dispose();
        }
    }

    private sealed class ResizeGrip : Control
    {
        internal ResizeGrip() => SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            float scale = DeviceDpi / 96F;
            using var pen = new Pen(UiStyle.Muted, Math.Max(1, scale));
            for (int inset = 3; inset <= 9; inset += 3)
                e.Graphics.DrawLine(pen, Width - inset * scale, Height - 2 * scale,
                    Width - 2 * scale, Height - inset * scale);
        }
    }

    // Button semantics keep the title reachable by Tab, Enter/Space and assistive
    // technology, while explicit text drawing keeps the title on one line.
    private sealed class TitleButton : Button
    {
        private const TextFormatFlags TitleTextFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        private Point? _pointerDown;
        private bool _dragging;
        private bool _suppressPointerClick;
        private bool _pointerClick;
        private bool _processingPointer;
        private bool _previousPointerControl;
        internal event EventHandler? DragRequested;
        internal Point DragOrigin { get; private set; }

        protected override void WndProc(ref Message message)
        {
            bool controlPointer = (ModifierKeys & Keys.Control) != 0 ||
                message.Msg is 0x0201 or 0x0203 && (message.WParam.ToInt64() & 0x0008) != 0;
            if (message.Msg == 0x0203) // A Button does not normally expose native double clicks.
            {
                if (controlPointer || _previousPointerControl)
                {
                    // A quick drag after releasing Ctrl still follows the Ctrl
                    // selection click. Use normal button capture instead of editing.
                    message.Msg = 0x0201;
                }
                else
                {
                    _pointerDown = null;
                    // Opening the editor hides this button, so the second release
                    // can go to the editor. Never leave pointer-only state latched.
                    _pointerClick = false;
                    _suppressPointerClick = true;
                    if (!_dragging) OnDoubleClick(EventArgs.Empty);
                    message.Result = nint.Zero;
                    return;
                }
            }
            if (message.Msg == 0x0201) _previousPointerControl = controlPointer;
            // WinForms may dispatch Click before OnMouseUp. Guard the complete
            // mouse message so a late release after move/cancel cannot edit.
            if (message.Msg == 0x0202 && _suppressPointerClick)
            {
                _suppressPointerClick = false;
                _pointerDown = null;
                bool dragging = _dragging;
                _dragging = true;
                try { base.WndProc(ref message); }
                finally { _dragging = dragging; _pointerClick = false; }
                return;
            }
            bool processing = _processingPointer;
            if (message.Msg is 0x0201 or 0x0202) _processingPointer = true;
            try { base.WndProc(ref message); }
            finally { _processingPointer = processing; }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            _suppressPointerClick = false;
            _pointerClick = e.Button == MouseButtons.Left;
            _pointerDown = e.Button == MouseButtons.Left ? PointToScreen(e.Location) : null;
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (e.Button != MouseButtons.Left || _pointerDown is not { } origin) return;
            Size threshold = SystemInformation.DragSize;
            var clickArea = new Rectangle(origin.X - threshold.Width / 2, origin.Y - threshold.Height / 2,
                threshold.Width, threshold.Height);
            if (clickArea.Contains(PointToScreen(e.Location))) return;
            _pointerDown = null;
            _suppressPointerClick = true;
            _dragging = true;
            try
            {
                // Releasing native button capture cancels its pending click.
                // Keep the click guard throughout the nested window-move loop.
                Capture = false;
                DragOrigin = origin;
                DragRequested?.Invoke(this, EventArgs.Empty);
            }
            finally { _dragging = false; }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _pointerDown = null;
            bool suppress = _suppressPointerClick;
            _suppressPointerClick = false;
            bool dragging = _dragging;
            if (suppress) _dragging = true;
            try { base.OnMouseUp(e); }
            finally { _dragging = dragging; _pointerClick = false; }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            _pointerDown = null;
            _pointerClick = false;
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnClick(EventArgs e)
        {
            if (_dragging) return;
            // Pointer clicks select; keyboard and accessibility invocation edit.
            if (_pointerClick || _processingPointer) { Focus(); return; }
            base.OnClick(e);
        }

        public int OneLineHeight => MeasureTitleHeight(1);

        private int MeasureTitleHeight(int lines)
        {
            // Constructor layout must not force native handle creation.
            if (!IsHandleCreated) return MeasureTitleHeight(null, lines);
            using Graphics graphics = CreateGraphics();
            return MeasureTitleHeight(graphics, lines);
        }

        private int MeasureTitleHeight(IDeviceContext? context, int count)
        {
            // Font.Height uses GDI+ metrics, which can be shorter than the GDI
            // lines drawn by TextRenderer at fractional display scaling.
            string lines = count == 1 ? "가Ag" : "가Ag\n가Ag";
            var size = new Size(int.MaxValue, int.MaxValue);
            return (context is null
                ? TextRenderer.MeasureText(lines, Font, size, TitleTextFlags)
                : TextRenderer.MeasureText(context, lines, Font, size, TitleTextFlags)).Height;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            int padding = (int)Math.Round(3 * DeviceDpi / 96F);
            var textBounds = new Rectangle(padding, 0, Math.Max(0, ClientSize.Width - padding * 2), ClientSize.Height);
            TextRenderer.DrawText(e.Graphics, FitTitle(e.Graphics, textBounds.Size), Font, textBounds, ForeColor, TitleTextFlags);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, ForeColor, BackColor);
        }

        private string FitTitle(IDeviceContext context, Size bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return "";
            bool Fits(string value)
            {
                Size measured = TextRenderer.MeasureText(context, value, Font, new Size(bounds.Width, int.MaxValue), TitleTextFlags);
                return measured.Width <= bounds.Width && measured.Height <= bounds.Height;
            }
            if (Fits(Text)) return Text;

            // Fit the actual single-line prefix plus ellipsis using the same flags,
            // without splitting a surrogate pair or a combining text element.
            int[] elements = StringInfo.ParseCombiningCharacters(Text);
            int low = 0, high = elements.Length;
            string visible = "…";
            while (low <= high)
            {
                int count = low + (high - low) / 2;
                int end = count == elements.Length ? Text.Length : elements[count];
                string candidate = Text[..end].TrimEnd() + "…";
                if (Fits(candidate))
                {
                    visible = candidate;
                    low = count + 1;
                }
                else high = count - 1;
            }
            return visible;
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref uint value, uint size);
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    private delegate nint HookProc(int code, nint wParam, nint lParam);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int type, HookProc callback, nint module, uint thread);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(nint parent, nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
}

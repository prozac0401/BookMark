using System.Globalization;
using Microsoft.Data.Sqlite;
using WorkBookmark.Core;

namespace WorkBookmark.Storage;

/// <summary>One local writer. Every successful mutation has committed before it returns.</summary>
public sealed partial class SqliteBookmarkRepository : IBookmarkRepository
{
    private readonly string _connectionString;
    private readonly object _gate = new();
    private readonly Action<string>? _beforeCommit;
    private readonly Func<DateTimeOffset> _utcNow;
    private bool _disposed;
    private const int SchemaVersion = 10;
    private const string LegacyColumns = "id,kind,path,normalized_path,sheet_name,cell_address,display_name,note,created_at_utc,captured_at_utc,capture_sequence,note_updated_at_utc,had_unsaved_changes,last_resume_at_utc,last_resume_result,deleted_at_utc";

    private const string VersionTwoColumns = LegacyColumns + ",word_start,slide_id,slide_number,pdf_page,page_title";
    private const string VersionThreeColumns = VersionTwoColumns + ",text_offset";
    private const string VersionFourColumns = VersionThreeColumns + ",text_content,text_selection_end,snapshot_title";
    private const string VersionSixColumns = VersionFourColumns + ",parent_id";
    private const string VersionSevenColumns = VersionSixColumns + ",color";
    private const string VersionEightColumns = VersionSevenColumns + ",folder_expanded";
    private const string Columns = VersionEightColumns + ",sibling_order";
    // Keep the materializer's field positions without reading the snapshot body from SQLite.
    private static readonly string SummaryColumns = Columns.Replace("text_content,", "NULL AS text_content,", StringComparison.Ordinal);
    private const string VersionFiveStickerColumns = "bookmark_id,monitor_device,left_offset,top_offset,width,height,is_collapsed,always_on_top";
    private const string StickerColumns = VersionFiveStickerColumns + ",parent_id";

    // Hooks are local test injection only; product construction supplies just databasePath.
    public SqliteBookmarkRepository(string databasePath, Action<string>? beforeCommit = null, Func<DateTimeOffset>? utcNow = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        string fullPath = Path.GetFullPath(databasePath);
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal)) throw new BookmarkException(ResultCode.PersistenceFailed);
        _beforeCommit = beforeCommit;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _connectionString = ConnectionString(fullPath);
        try
        {
            string directory = Path.GetDirectoryName(fullPath)!;
            Directory.CreateDirectory(directory);
            if (!File.Exists(fullPath) && TryCreateDatabase(directory, fullPath)) return;
            // An existing empty/truncated file is evidence to preserve, not a new database.
            if (new FileInfo(fullPath).Length == 0) throw new BookmarkException(ResultCode.PersistenceFailed);
            InitializeDatabase(_connectionString, fullPath);
        }
        catch (BookmarkException) { throw; }
        catch { throw new BookmarkException(ResultCode.PersistenceFailed); }
    }

    private bool TryCreateDatabase(string directory, string destination)
    {
        // SQLite can leave a zero-byte file after a failed first transaction. Only
        // publish a fully committed, closed database, on the same volume as its destination.
        string staging = Path.Combine(directory, ".workbookmark-" + Guid.NewGuid().ToString("N") + ".tmp");
        using (new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try
        {
            InitializeDatabase(ConnectionString(staging), existingPath: null);
            try { File.Move(staging, destination); }
            catch (IOException) when (File.Exists(destination)) { return false; }
            return true;
        }
        finally { File.Delete(staging); }
    }

    private void InitializeDatabase(string connectionString, string? existingPath)
    {
        using (var db = Open(connectionString))
        {
            using (var check = Command(db, null, "PRAGMA quick_check"))
            {
                if (!string.Equals(check.ExecuteScalar()?.ToString(), "ok", StringComparison.Ordinal)) throw new BookmarkException(ResultCode.PersistenceFailed);
            }
            int version;
            using (var readVersion = Command(db, null, "PRAGMA user_version")) version = Convert.ToInt32(readVersion.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (version > SchemaVersion || version < 0) throw new BookmarkException(ResultCode.PersistenceFailed);
            if (version == SchemaVersion)
            {
                foreach (string sql in new[] { "SELECT " + Columns + " FROM bookmarks LIMIT 0", "SELECT " + StickerColumns + " FROM sticker_layouts LIMIT 0", ReminderSelect + " LIMIT 0" })
                {
                    using var verify = Command(db, null, sql);
                    using var reader = verify.ExecuteReader();
                }
                using var cleanup = Command(db, null, "SELECT 1 FROM sqlite_master WHERE type='trigger' AND name='remove_deleted_reminder' AND tbl_name='bookmarks'");
                if (cleanup.ExecuteScalar() is null) throw new BookmarkException(ResultCode.PersistenceFailed);
                return;
            }
            if (version == 0)
            {
                // Only a truly empty v0 schema may be initialized. Unknown user tables are preserved.
                using var tables = Command(db, null, "SELECT count(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'");
                if (Convert.ToInt64(tables.ExecuteScalar(), CultureInfo.InvariantCulture) != 0) throw new BookmarkException(ResultCode.PersistenceFailed);
            }
            else
            {
                string columns = version switch
                {
                    1 => LegacyColumns, 2 => VersionTwoColumns, 3 => VersionThreeColumns,
                    4 or 5 => VersionFourColumns, 6 => VersionSixColumns, 7 => VersionSevenColumns,
                    8 => VersionEightColumns, _ => Columns
                };
                using var verify = Command(db, null, "SELECT " + columns + " FROM bookmarks LIMIT 0");
                using var reader = verify.ExecuteReader();
            }
            if (version >= 5)
            {
                using var verify = Command(db, null, "SELECT " + (version == 5 ? VersionFiveStickerColumns : StickerColumns) + " FROM sticker_layouts LIMIT 0");
                using var reader = verify.ExecuteReader();
            }
            if (existingPath is not null)
            {
                string backupPath = existingPath + ".pre-migration-" + DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfffffff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".bak";
                using var backup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backupPath, Pooling = false }.ToString());
                backup.Open();
                db.BackupDatabase(backup);
            }
            // Keep referencing tables and their data intact while rebuilding the target table.
            // Re-enable and verify foreign keys before accepting the migrated database.
            using (var prepare = Command(db, null, "PRAGMA foreign_keys=OFF; PRAGMA legacy_alter_table=ON;")) prepare.ExecuteNonQuery();
            using var tx = db.BeginTransaction();
            if (version is 1 or 2 or 3)
            {
                using var rename = Command(db, tx, "ALTER TABLE bookmarks RENAME TO bookmarks_previous; DROP INDEX bookmark_target; DROP INDEX bookmark_recent;");
                rename.ExecuteNonQuery();
            }
            // Versions 4 onward gain presentation, hierarchy and color state without rebuilding existing tables.
            if (version < 4)
                using (var create = Command(db, tx, SchemaSql)) create.ExecuteNonQuery();
            if (version is 1 or 2 or 3)
            {
                var preservedColumns = version == 1 ? LegacyColumns : version == 2 ? VersionTwoColumns : VersionThreeColumns;
                using var copy = Command(db, tx, "INSERT INTO bookmarks (" + preservedColumns + ") SELECT " + preservedColumns + " FROM bookmarks_previous; DROP TABLE bookmarks_previous;");
                copy.ExecuteNonQuery();
            }
            else if (version == 0)
            {
                using var metadata = Command(db, tx, "CREATE TABLE metadata (name TEXT PRIMARY KEY NOT NULL,value INTEGER NOT NULL); INSERT INTO metadata(name,value) VALUES('capture_sequence',0);");
                metadata.ExecuteNonQuery();
            }
            if (version < 5)
                using (var createStickers = Command(db, tx, StickerSchemaSql)) createStickers.ExecuteNonQuery();
            if (version < 6)
                using (var createHierarchy = Command(db, tx, HierarchySchemaSql)) createHierarchy.ExecuteNonQuery();
            if (version < 7)
                using (var createColor = Command(db, tx, "ALTER TABLE bookmarks ADD COLUMN color INTEGER NOT NULL DEFAULT 0 CHECK(color BETWEEN 0 AND 6);")) createColor.ExecuteNonQuery();
            if (version < 8) MigrateFolders(db, tx);
            if (version < 9) MigrateSiblingOrder(db, tx);
            using (var reminders = Command(db, tx, ReminderSchemaSql)) reminders.ExecuteNonQuery();
            using (var foreignKeys = Command(db, tx, "PRAGMA foreign_key_check"))
            using (var reader = foreignKeys.ExecuteReader())
                if (reader.Read()) throw new BookmarkException(ResultCode.PersistenceFailed);
            using (var setVersion = Command(db, tx, $"PRAGMA user_version={SchemaVersion};")) setVersion.ExecuteNonQuery();
            _beforeCommit?.Invoke("migration");
            tx.Commit();
            using (var finish = Command(db, null, "PRAGMA foreign_keys=ON; PRAGMA legacy_alter_table=OFF;")) finish.ExecuteNonQuery();
        }
    }

    private const string SchemaSql = @"
CREATE TABLE bookmarks (
 id TEXT PRIMARY KEY NOT NULL,
 kind INTEGER NOT NULL CHECK(kind BETWEEN 0 AND 8),
 path TEXT NOT NULL,
 normalized_path TEXT COLLATE BINARY NOT NULL,
 sheet_name TEXT COLLATE BINARY,
 cell_address TEXT COLLATE BINARY,
 display_name TEXT NOT NULL,
 note TEXT NOT NULL DEFAULT '' CHECK(length(note)<=500),
 created_at_utc TEXT NOT NULL,
 captured_at_utc TEXT NOT NULL,
 capture_sequence INTEGER NOT NULL CHECK(capture_sequence>0),
 note_updated_at_utc TEXT,
 had_unsaved_changes INTEGER CHECK(had_unsaved_changes IS NULL OR had_unsaved_changes IN (0,1)),
 last_resume_at_utc TEXT,
 last_resume_result INTEGER,
 deleted_at_utc TEXT,
 word_start INTEGER CHECK(word_start>=0),
 slide_id INTEGER CHECK(slide_id>0),
 slide_number INTEGER CHECK(slide_number>0),
 pdf_page INTEGER CHECK(pdf_page>0),
 page_title TEXT CHECK(length(page_title)<=256),
 text_offset INTEGER CHECK(text_offset>=0),
 text_content TEXT CHECK(text_content IS NULL OR (length(text_content)<=2097152 AND instr(text_content,char(0))=0 AND instr(text_content,char(13))=0)),
 text_selection_end INTEGER CHECK(text_selection_end>=0 AND text_selection_end<=2097152),
 snapshot_title TEXT CHECK(length(snapshot_title) BETWEEN 1 AND 256),
 CHECK((kind IN (7,8) AND text_offset IS NOT NULL) OR (kind NOT IN (7,8) AND text_offset IS NULL)),
 CHECK((kind=8 AND text_content IS NOT NULL AND text_selection_end IS NOT NULL AND snapshot_title IS NOT NULL AND text_offset<=text_selection_end
        AND length(path)=81 AND substr(path,1,17)='notepad-snapshot:' AND substr(path,18) NOT GLOB '*[^0-9A-F]*' AND normalized_path=path) OR
       (kind<>8 AND text_content IS NULL AND text_selection_end IS NULL AND snapshot_title IS NULL)),
 CHECK((kind=6 AND page_title IS NOT NULL) OR (kind<>6 AND page_title IS NULL)),
 CHECK((kind IN (0,1) AND sheet_name IS NULL AND cell_address IS NULL AND had_unsaved_changes IS NULL AND word_start IS NULL AND slide_id IS NULL AND slide_number IS NULL AND pdf_page IS NULL) OR
       (kind=2 AND sheet_name IS NOT NULL AND cell_address IS NOT NULL AND had_unsaved_changes IS NOT NULL AND word_start IS NULL AND slide_id IS NULL AND slide_number IS NULL AND pdf_page IS NULL) OR
       (kind=3 AND sheet_name IS NULL AND cell_address IS NULL AND had_unsaved_changes IS NOT NULL AND word_start IS NOT NULL AND slide_id IS NULL AND slide_number IS NULL AND pdf_page IS NULL) OR
       (kind=4 AND sheet_name IS NULL AND cell_address IS NULL AND had_unsaved_changes IS NOT NULL AND word_start IS NULL AND slide_id IS NOT NULL AND slide_number IS NOT NULL AND pdf_page IS NULL) OR
       (kind=5 AND sheet_name IS NULL AND cell_address IS NULL AND had_unsaved_changes IS NULL AND word_start IS NULL AND slide_id IS NULL AND slide_number IS NULL AND pdf_page IS NOT NULL) OR
       (kind=6 AND sheet_name IS NULL AND cell_address IS NULL AND had_unsaved_changes IS NULL AND word_start IS NULL AND slide_id IS NULL AND slide_number IS NULL AND pdf_page IS NULL) OR
       (kind IN (7,8) AND sheet_name IS NULL AND cell_address IS NULL AND had_unsaved_changes IS NOT NULL AND word_start IS NULL AND slide_id IS NULL AND slide_number IS NULL AND pdf_page IS NULL))
);
CREATE UNIQUE INDEX bookmark_target ON bookmarks(kind, normalized_path, ifnull(sheet_name,''), ifnull(cell_address,''), ifnull(word_start,-1), ifnull(slide_id,-1), ifnull(pdf_page,-1), ifnull(text_offset,-1), ifnull(text_selection_end,-1));
CREATE INDEX bookmark_recent ON bookmarks(deleted_at_utc,capture_sequence DESC);";

    private const string StickerSchemaSql = @"
CREATE TABLE sticker_layouts (
 bookmark_id TEXT PRIMARY KEY NOT NULL REFERENCES bookmarks(id) ON DELETE CASCADE,
 monitor_device TEXT NOT NULL CHECK(length(monitor_device)<=256 AND instr(monitor_device,char(0))=0),
 left_offset INTEGER NOT NULL CHECK(left_offset BETWEEN -100000 AND 100000),
 top_offset INTEGER NOT NULL CHECK(top_offset BETWEEN -100000 AND 100000),
 width INTEGER NOT NULL CHECK(width BETWEEN 1 AND 16384),
 height INTEGER NOT NULL CHECK(height BETWEEN 1 AND 16384),
 is_collapsed INTEGER NOT NULL CHECK(is_collapsed IN (0,1)),
 always_on_top INTEGER NOT NULL CHECK(always_on_top IN (0,1))
);
CREATE INDEX bookmark_deleted ON bookmarks(deleted_at_utc DESC,capture_sequence DESC) WHERE deleted_at_utc IS NOT NULL;";

    private const string HierarchySchemaSql = @"
ALTER TABLE bookmarks ADD COLUMN parent_id TEXT REFERENCES bookmarks(id) ON DELETE SET NULL CHECK(parent_id IS NULL OR parent_id<>id);
CREATE INDEX bookmark_parent ON bookmarks(parent_id);
ALTER TABLE sticker_layouts ADD COLUMN parent_id TEXT;";

    private static void MigrateFolders(SqliteConnection db, SqliteTransaction tx)
    {
        // A custom/unknown column could contain data that the known-column copy cannot preserve.
        using (var columns = Command(db, tx, "SELECT count(*) FROM pragma_table_info('bookmarks')"))
            if (Convert.ToInt32(columns.ExecuteScalar(), CultureInfo.InvariantCulture) != VersionSevenColumns.Split(',').Length)
                throw new BookmarkException(ResultCode.PersistenceFailed);
        var schemaObjects = new List<(string Kind, string Sql)>();
        using (var schema = Command(db, tx, "SELECT type,sql FROM sqlite_master WHERE tbl_name='bookmarks' AND type IN ('index','trigger') AND sql IS NOT NULL ORDER BY type,name"))
        using (var reader = schema.ExecuteReader())
            while (reader.Read()) schemaObjects.Add((reader.GetString(0), reader.GetString(1)));
        string tableSql = SchemaSql[..SchemaSql.IndexOf("CREATE UNIQUE INDEX", StringComparison.Ordinal)]
            .Replace("CREATE TABLE bookmarks (", "CREATE TABLE bookmarks_next (", StringComparison.Ordinal)
            .Replace("kind BETWEEN 0 AND 8", "kind BETWEEN 0 AND 9", StringComparison.Ordinal)
            .Replace("kind IN (0,1)", "kind IN (0,1,9)", StringComparison.Ordinal)
            .Replace(" snapshot_title TEXT CHECK(length(snapshot_title) BETWEEN 1 AND 256),", @" snapshot_title TEXT CHECK(length(snapshot_title) BETWEEN 1 AND 256),
 parent_id TEXT REFERENCES bookmarks(id) ON DELETE SET NULL CHECK(parent_id IS NULL OR parent_id<>id),
 color INTEGER NOT NULL DEFAULT 0 CHECK(color BETWEEN 0 AND 6),
 folder_expanded INTEGER NOT NULL DEFAULT 0 CHECK(folder_expanded IN (0,1) AND (kind=9 OR folder_expanded=0)),
 CHECK(kind<>9 OR (path='' AND normalized_path=id AND length(display_name) BETWEEN 1 AND 100 AND instr(display_name,char(0))=0 AND last_resume_at_utc IS NULL AND last_resume_result IS NULL)),", StringComparison.Ordinal);
        using (var rebuild = Command(db, tx, tableSql + " INSERT INTO bookmarks_next(" + VersionSevenColumns + ") SELECT " + VersionSevenColumns +
            " FROM bookmarks; DROP TABLE bookmarks; ALTER TABLE bookmarks_next RENAME TO bookmarks;")) rebuild.ExecuteNonQuery();
        foreach (var item in schemaObjects.Where(item => item.Kind == "index"))
            using (var create = Command(db, tx, item.Sql)) create.ExecuteNonQuery();

        var records = ReadAll(db, tx, VersionEightColumns);
        var byId = records.ToDictionary(item => item.Id);
        var complete = new HashSet<Guid>();
        foreach (var item in records)
        {
            var seen = new HashSet<Guid>();
            Guid? ancestor = item.Id;
            while (ancestor is Guid current && !complete.Contains(current))
            {
                if (!seen.Add(current) || !byId.TryGetValue(current, out var row)) throw new BookmarkException(ResultCode.PersistenceFailed);
                ancestor = row.ParentId;
            }
            complete.UnionWith(seen);
        }
        var parentIds = records.Where(item => item.ParentId is not null).Select(item => item.ParentId!.Value).ToHashSet();
        var wrappers = records.Where(item => parentIds.Contains(item.Id))
            .ToDictionary(item => item.Id, _ => Guid.NewGuid());
        foreach (var original in records.Where(item => wrappers.ContainsKey(item.Id)))
        {
            string title = (string.IsNullOrWhiteSpace(original.Note) ? original.DisplayName : original.Note).Trim();
            title = new string(title.Where(character => !char.IsControl(character)).ToArray());
            if (title.Length > 97) title = title[..(char.IsHighSurrogate(title[96]) ? 96 : 97)];
            string name = BookmarkFolderPolicy.ValidateName(title.Length == 0 ? "새 폴더" : title + " 모음");
            Guid? parent = original.ParentId is Guid oldParent ? wrappers[oldParent] : null;
            InsertFolder(db, tx, wrappers[original.Id], name, parent, original.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture),
                original.CaptureSequence, original.DeletedAtUtc?.ToString("O", CultureInfo.InvariantCulture));
            CloneFolderLayout(db, tx, original.Id, wrappers[original.Id], parent);
        }
        foreach (var original in records)
        {
            Guid? parent = wrappers.TryGetValue(original.Id, out var ownFolder) ? ownFolder
                : original.ParentId is Guid oldParent ? wrappers[oldParent] : null;
            if (parent != original.ParentId)
                ExecuteExisting(db, tx, original.Id, "UPDATE bookmarks SET parent_id=$parent WHERE id=$id", ("$parent", parent?.ToString()));
        }
        // Restore application/user triggers after migration has finished rewriting ancestry.
        foreach (var item in schemaObjects.Where(item => item.Kind == "trigger"))
            using (var create = Command(db, tx, item.Sql)) create.ExecuteNonQuery();
    }

    public CaptureCommit UpsertCapture(CapturedTarget target)
    {
        target = PathPolicy.Validate(target);
        string normalized = PathPolicy.NormalizeLocation(target);
        return Write("capture", (db, tx) =>
        {
            Bookmark? old = FindTarget(db, tx, target, normalized);
            long sequence;
            using (var current = Command(db, tx, "SELECT value FROM metadata WHERE name='capture_sequence'"))
                sequence = checked(Convert.ToInt64(current.ExecuteScalar(), CultureInfo.InvariantCulture) + 1);
            using (var advance = Command(db, tx, "UPDATE metadata SET value=$value WHERE name='capture_sequence'", ("$value", sequence)))
                if (advance.ExecuteNonQuery() != 1) throw new BookmarkException(ResultCode.PersistenceFailed);
            string now = Timestamp();
            Guid id = old?.Id ?? Guid.NewGuid();
            if (old is null)
            {
                using var insert = Command(db, tx, @"INSERT INTO bookmarks
(id,kind,path,normalized_path,sheet_name,cell_address,display_name,note,created_at_utc,captured_at_utc,capture_sequence,had_unsaved_changes,word_start,slide_id,slide_number,pdf_page,page_title,text_offset,text_content,text_selection_end,snapshot_title)
VALUES($id,$kind,$path,$normalized,$sheet,$cell,$display,'',$now,$now,$sequence,$unsaved,$word,$slide,$slideNumber,$pdf,$title,$text,$content,$textEnd,$snapshotTitle)",
                    ("$id", id.ToString()), ("$kind", (int)target.Kind), ("$path", target.Path), ("$normalized", normalized),
                    ("$sheet", target.SheetName), ("$cell", target.CellAddress), ("$display", PathPolicy.DisplayName(target)),
                    ("$now", now), ("$sequence", sequence), ("$unsaved", target.HadUnsavedChanges),
                    ("$word", target.WordStart), ("$slide", target.SlideId), ("$slideNumber", target.SlideNumber), ("$pdf", target.PdfPage), ("$title", target.PageTitle), ("$text", target.TextOffset),
                    ("$content", target.TextContent), ("$textEnd", target.TextSelectionEnd), ("$snapshotTitle", target.SnapshotTitle));
                insert.ExecuteNonQuery();
            }
            else
            {
                using var update = Command(db, tx, @"UPDATE bookmarks SET path=$path,display_name=$display,captured_at_utc=$now,
 capture_sequence=$sequence,had_unsaved_changes=$unsaved,slide_number=$slideNumber,page_title=$title,deleted_at_utc=NULL WHERE id=$id",
                    ("$path", target.Path), ("$display", PathPolicy.DisplayName(target)), ("$now", now),
                    ("$sequence", sequence), ("$unsaved", target.HadUnsavedChanges), ("$slideNumber", target.SlideNumber), ("$title", target.PageTitle), ("$id", id.ToString()));
                update.ExecuteNonQuery();
            }
            if (old is null)
                ExecuteExisting(db, tx, id, "UPDATE bookmarks SET sibling_order=$order WHERE id=$id", ("$order", PrependOrder(db, tx, null)));
            return new CaptureCommit(FindId(db, tx, id)!, !string.IsNullOrEmpty(old?.Note), old?.DeletedAtUtc != null);
        });
    }

    public SearchResults List(string query = "") => Read(db =>
    {
        query ??= "";
        int limit = string.IsNullOrWhiteSpace(query) ? 20 : 100;
        string filter = string.IsNullOrWhiteSpace(query) ? "" : @" AND (
 instr(lower(display_name),lower($query))>0 OR instr(lower(path),lower($query))>0 OR
 instr(lower(ifnull(sheet_name,'')),lower($query))>0 OR instr(lower(note),lower($query))>0)";
        using var command = Command(db, null, "SELECT " + Columns + " FROM bookmarks WHERE deleted_at_utc IS NULL" + filter + " ORDER BY capture_sequence DESC LIMIT $limit", ("$limit", limit + 1));
        if (filter.Length != 0) command.Parameters.AddWithValue("$query", query);
        using var reader = command.ExecuteReader();
        var results = new List<Bookmark>();
        while (reader.Read()) results.Add(Materialize(reader));
        bool more = results.Count > limit;
        if (more) results.RemoveAt(results.Count - 1);
        return new SearchResults(results, more);
    });

    public Bookmark? Get(Guid id) => Read(db => FindId(db, null, id));

    public Bookmark? GetSummary(Guid id) => Read(db => FindId(db, null, id, includeSnapshotContent: false));

    public IReadOnlyList<Bookmark> ListActive() => ReadActive(includeSnapshotContent: true);

    public IReadOnlyList<Bookmark> ListActiveSummaries() => ReadActive(includeSnapshotContent: false);

    private IReadOnlyList<Bookmark> ReadActive(bool includeSnapshotContent) => Read(db =>
    {
        string columns = includeSnapshotContent ? Columns : SummaryColumns;
        using var command = Command(db, null, "SELECT " + columns + " FROM bookmarks WHERE deleted_at_utc IS NULL ORDER BY capture_sequence DESC");
        using var reader = command.ExecuteReader();
        var results = new List<Bookmark>();
        while (reader.Read()) results.Add(Materialize(reader, includeSnapshotContent));
        return results;
    });

    public IReadOnlyList<Bookmark> ListDeleted(int limit = 100)
    {
        if (limit is < 1 or > 1000) throw new BookmarkException(ResultCode.InvalidRequest);
        return Read(db =>
        {
            using var command = Command(db, null, "SELECT " + Columns + " FROM bookmarks WHERE deleted_at_utc IS NOT NULL ORDER BY deleted_at_utc DESC,capture_sequence DESC LIMIT $limit", ("$limit", limit));
            using var reader = command.ExecuteReader();
            var results = new List<Bookmark>();
            while (reader.Read()) results.Add(Materialize(reader));
            return results;
        });
    }

    public IReadOnlyList<StickerLayout> GetStickerLayouts() => Read(db =>
    {
        using var command = Command(db, null, "SELECT " + StickerColumns + " FROM sticker_layouts ORDER BY bookmark_id");
        using var reader = command.ExecuteReader();
        var results = new List<StickerLayout>();
        while (reader.Read())
        {
            var layout = new StickerLayout(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3),
                reader.GetInt32(4), reader.GetInt32(5), reader.GetBoolean(6), reader.GetBoolean(7), reader.IsDBNull(8) ? null : Guid.Parse(reader.GetString(8)));
            ValidateStickerLayout(layout, ResultCode.PersistenceFailed);
            results.Add(layout);
        }
        return results;
    });

    public void SaveStickerLayout(StickerLayout layout)
    {
        ValidateStickerLayout(layout, ResultCode.InvalidRequest);
        Write("sticker-layout", (db, tx) => SaveLayout(db, tx, layout));
    }

    private static int SaveLayout(SqliteConnection db, SqliteTransaction tx, StickerLayout layout)
    {
        ValidateStickerLayout(layout, ResultCode.InvalidRequest);
        using (var exists = Command(db, tx, "SELECT 1 FROM bookmarks WHERE id=$id", ("$id", layout.BookmarkId.ToString())))
            if (exists.ExecuteScalar() is null) throw new BookmarkException(ResultCode.TargetUnavailable);
        using var command = Command(db, tx, @"INSERT INTO sticker_layouts (bookmark_id,monitor_device,left_offset,top_offset,width,height,is_collapsed,always_on_top,parent_id)
VALUES($id,$monitor,$left,$top,$width,$height,$collapsed,$topmost,$parent)
ON CONFLICT(bookmark_id) DO UPDATE SET monitor_device=excluded.monitor_device,left_offset=excluded.left_offset,top_offset=excluded.top_offset,
width=excluded.width,height=excluded.height,is_collapsed=excluded.is_collapsed,always_on_top=excluded.always_on_top,parent_id=excluded.parent_id",
            ("$id", layout.BookmarkId.ToString()), ("$monitor", layout.MonitorDevice), ("$left", layout.Left), ("$top", layout.Top),
            ("$width", layout.Width), ("$height", layout.Height), ("$collapsed", layout.IsCollapsed), ("$topmost", layout.AlwaysOnTop), ("$parent", layout.ParentId?.ToString()));
        return command.ExecuteNonQuery();
    }

    private static void ValidateStickerLayout(StickerLayout layout, ResultCode failure)
    {
        if (layout is null || layout.BookmarkId == Guid.Empty || layout.ParentId == Guid.Empty || layout.MonitorDevice is null || layout.MonitorDevice.Length > 256 || layout.MonitorDevice.Any(char.IsControl)
            || layout.Left is < -100000 or > 100000 || layout.Top is < -100000 or > 100000
            || layout.Width is < 1 or > 16384 || layout.Height is < 1 or > 16384)
            throw new BookmarkException(failure);
    }

    public void UpdateNote(Guid id, string note)
    {
        if (note == null || note.Length > 500 || note.Any(c => c is '\r' or '\n' or '\0' or '\u0085' or '\u2028' or '\u2029'))
            throw new BookmarkException(ResultCode.InvalidRequest);
        Write("note", (db, tx) =>
        {
            Bookmark current = FindId(db, tx, id) ?? throw new BookmarkException(ResultCode.TargetUnavailable);
            if (current.Note == note) return 0;
            return ExecuteExisting(db, tx, id, "UPDATE bookmarks SET note=$note,note_updated_at_utc=$now WHERE id=$id",
                ("$note", note), ("$now", Timestamp()));
        });
    }

    public void SetParent(Guid id, Guid? parentId)
    {
        if (id == Guid.Empty || parentId == Guid.Empty || id == parentId) throw new BookmarkException(ResultCode.InvalidRequest);
        Write("parent", (db, tx) =>
        {
            var child = RequireActive(db, tx, id);
            if (parentId is Guid parent) RequireFolder(db, tx, parent);
            if (child.ParentId == parentId) return new FolderDropCommit(null, []);
            return ApplyDrop(db, tx, new(id, parentId is null ? BookmarkDropKind.Detach : BookmarkDropKind.MoveInto, parentId));
        });
    }

    public Bookmark CreateFolder(string name, Guid? parentId = null)
    {
        name = BookmarkFolderPolicy.ValidateName(name);
        return Write("folder-create", (db, tx) =>
        {
            if (parentId is Guid parent) RequireFolder(db, tx, parent);
            Guid id = Guid.NewGuid();
            InsertFolder(db, tx, id, name, parentId, Timestamp(), NextSequence(db, tx));
            ExecuteExisting(db, tx, id, "UPDATE bookmarks SET sibling_order=$order WHERE id=$id",
                ("$order", parentId is null ? PrependOrder(db, tx, null) : AppendOrder(db, tx, parentId)));
            return FindId(db, tx, id)!;
        });
    }

    public void RenameFolder(Guid id, string name)
    {
        name = BookmarkFolderPolicy.ValidateName(name);
        Write("folder-rename", (db, tx) =>
        {
            RequireFolder(db, tx, id);
            return ExecuteExisting(db, tx, id, "UPDATE bookmarks SET display_name=$name WHERE id=$id", ("$name", name));
        });
    }

    public void SetFolderExpanded(Guid id, bool expanded) => Write("folder-expanded", (db, tx) =>
    {
        RequireFolder(db, tx, id);
        return ExecuteExisting(db, tx, id, "UPDATE bookmarks SET folder_expanded=$expanded WHERE id=$id", ("$expanded", expanded));
    });

    public FolderDropCommit DropOnto(Guid id, Guid targetId)
    {
        if (id == Guid.Empty || targetId == Guid.Empty || id == targetId) throw new BookmarkException(ResultCode.InvalidRequest);
        return Write("folder-drop", (db, tx) =>
        {
            Bookmark target = RequireActive(db, tx, targetId);
            return ApplyDrop(db, tx, new(id, target.IsFolder ? BookmarkDropKind.MoveInto : BookmarkDropKind.Group, targetId));
        });
    }

    private static Bookmark RequireActive(SqliteConnection db, SqliteTransaction tx, Guid id)
    {
        if (id == Guid.Empty) throw new BookmarkException(ResultCode.InvalidRequest);
        Bookmark row = FindId(db, tx, id) ?? throw new BookmarkException(ResultCode.TargetUnavailable);
        if (row.DeletedAtUtc is not null) throw new BookmarkException(ResultCode.TargetUnavailable);
        return row;
    }

    private static Bookmark RequireFolder(SqliteConnection db, SqliteTransaction tx, Guid id)
    {
        Bookmark row = RequireActive(db, tx, id);
        if (!row.IsFolder) throw new BookmarkException(ResultCode.InvalidRequest);
        return row;
    }

    private static long NextSequence(SqliteConnection db, SqliteTransaction tx)
    {
        long sequence;
        using (var current = Command(db, tx, "SELECT value FROM metadata WHERE name='capture_sequence'"))
            sequence = checked(Convert.ToInt64(current.ExecuteScalar(), CultureInfo.InvariantCulture) + 1);
        using var advance = Command(db, tx, "UPDATE metadata SET value=$value WHERE name='capture_sequence'", ("$value", sequence));
        if (advance.ExecuteNonQuery() != 1) throw new BookmarkException(ResultCode.PersistenceFailed);
        return sequence;
    }

    private static void InsertFolder(SqliteConnection db, SqliteTransaction tx, Guid id, string name, Guid? parentId, string now, long sequence, string? deletedAt = null)
    {
        using var insert = Command(db, tx, @"INSERT INTO bookmarks(id,kind,path,normalized_path,display_name,note,created_at_utc,captured_at_utc,capture_sequence,parent_id,deleted_at_utc)
VALUES($id,9,'',$id,$name,'',$now,$now,$sequence,$parent,$deleted)", ("$id", id.ToString()), ("$name", name), ("$now", now),
            ("$sequence", sequence), ("$parent", parentId?.ToString()), ("$deleted", deletedAt));
        insert.ExecuteNonQuery();
    }

    private static void CloneFolderLayout(SqliteConnection db, SqliteTransaction tx, Guid sourceId, Guid folderId, Guid? parentId)
    {
        // A list-only grouping may exit before a sticker view exists. Persist its anchor
        // with the grouping transaction while retaining the source's untouched placement.
        using var clone = Command(db, tx, @"INSERT INTO sticker_layouts(bookmark_id,monitor_device,left_offset,top_offset,width,height,is_collapsed,always_on_top,parent_id)
SELECT $folder,monitor_device,left_offset,top_offset,width,height,is_collapsed,always_on_top,$parent FROM sticker_layouts WHERE bookmark_id=$source",
            ("$folder", folderId.ToString()), ("$parent", parentId?.ToString()), ("$source", sourceId.ToString()));
        clone.ExecuteNonQuery();
    }

    private static List<Bookmark> ReadAll(SqliteConnection db, SqliteTransaction tx, string columns = Columns)
    {
        using var command = Command(db, tx, "SELECT " + columns + " FROM bookmarks");
        using var reader = command.ExecuteReader();
        var rows = new List<Bookmark>();
        while (reader.Read()) rows.Add(Materialize(reader));
        return rows;
    }

    public void SetColor(Guid id, BookmarkColor color)
    {
        if (id == Guid.Empty || !Enum.IsDefined(color)) throw new BookmarkException(ResultCode.InvalidRequest);
        Write("color", (db, tx) => ExecuteExisting(db, tx, id,
            "UPDATE bookmarks SET color=$color WHERE id=$id AND deleted_at_utc IS NULL", ("$color", (int)color)));
    }

    public void SoftDelete(Guid id) => Write("delete", (db, tx) =>
    {
        Bookmark current = FindId(db, tx, id) ?? throw new BookmarkException(ResultCode.TargetUnavailable);
        return current.DeletedAtUtc is not null ? 0 : ExecuteExisting(db, tx, id,
            "UPDATE bookmarks SET deleted_at_utc=$now WHERE id=$id", ("$now", Timestamp()));
    });

    public void Restore(Guid id) => Write("restore", (db, tx) => ExecuteExisting(db, tx, id,
        "UPDATE bookmarks SET deleted_at_utc=NULL WHERE id=$id"));

    public void RecordResume(Guid id, ResultCode result)
    {
        if (!Enum.IsDefined(result)) throw new BookmarkException(ResultCode.InvalidRequest);
        Write("resume", (db, tx) =>
        {
            if (FindId(db, tx, id)?.IsFolder == true) throw new BookmarkException(ResultCode.InvalidRequest);
            return ExecuteExisting(db, tx, id, "UPDATE bookmarks SET last_resume_at_utc=$now,last_resume_result=$result WHERE id=$id", ("$now", Timestamp()), ("$result", (int)result));
        });
    }

    public void Relink(Guid id, CapturedTarget validatedTarget)
    {
        PathPolicy.Validate(validatedTarget);
        if (validatedTarget.Kind is TargetKind.WebPage or TargetKind.NotepadSnapshot || OfficeLocation.IsWebTarget(validatedTarget)) throw new BookmarkException(ResultCode.InvalidRequest);
        string normalized = PathPolicy.Normalize(validatedTarget.Path);
        Write("relink", (db, tx) =>
        {
            Bookmark old = RequireActive(db, tx, id);
            if (old.IsFolder) throw new BookmarkException(ResultCode.InvalidRequest);
            if (OfficeLocation.IsWebTarget(old.Target)) throw new BookmarkException(ResultCode.InvalidRequest);
            if (old.Target.Kind != validatedTarget.Kind || !string.Equals(old.Target.SheetName, validatedTarget.SheetName, StringComparison.Ordinal)
                || !string.Equals(old.Target.CellAddress, validatedTarget.CellAddress, StringComparison.Ordinal)
                || old.Target.WordStart != validatedTarget.WordStart || old.Target.SlideId != validatedTarget.SlideId || old.Target.PdfPage != validatedTarget.PdfPage || old.Target.TextOffset != validatedTarget.TextOffset) throw new BookmarkException(ResultCode.InvalidRequest);
            Bookmark? duplicate = FindTarget(db, tx, validatedTarget, normalized);
            if (duplicate != null && duplicate.Id != id) throw new BookmarkException(ResultCode.DuplicateTarget);
            return ExecuteExisting(db, tx, id, "UPDATE bookmarks SET path=$path,normalized_path=$normalized,display_name=$display WHERE id=$id",
                ("$path", validatedTarget.Path), ("$normalized", normalized), ("$display", PathPolicy.DisplayName(validatedTarget)));
        });
    }

    public void UpdateWebAddress(Guid id, string originalUrl, string newUrl)
    {
        var replacement = BrowserProtocol.ValidateTarget(new CapturedTarget(TargetKind.WebPage, newUrl, PageTitle: ""));
        Write("web-address", (db, tx) =>
        {
            var bookmark = RequireActive(db, tx, id);
            if (bookmark.Target.Kind != TargetKind.WebPage) throw new BookmarkException(ResultCode.InvalidRequest);
            if (bookmark.Target.Path != originalUrl) throw new BookmarkException(ResultCode.ContextChanged);
            if (FindTarget(db, tx, replacement, replacement.Path) is { } duplicate && duplicate.Id != id)
                throw new BookmarkException(ResultCode.DuplicateTarget);

            // A page without a captured title displays its host. Keep meaningful titles across a move.
            string? title = bookmark.Target.PageTitle;
            if (string.IsNullOrWhiteSpace(title) || Uri.TryCreate(originalUrl, UriKind.Absolute, out var uri) && title == uri.Host)
                title = replacement.PageTitle;
            return ExecuteExisting(db, tx, id,
                "UPDATE bookmarks SET path=$url,normalized_path=$url,page_title=$title,display_name=$title WHERE id=$id",
                ("$url", replacement.Path), ("$title", title));
        });
    }

    public void Dispose() { lock (_gate) _disposed = true; }

    private static string ConnectionString(string path) => new SqliteConnectionStringBuilder
        { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 3 }.ToString();

    private static SqliteConnection Open(string connectionString)
    {
        var db = new SqliteConnection(connectionString);
        try
        {
            db.Open();
            using var command = Command(db, null, "PRAGMA busy_timeout=3000; PRAGMA foreign_keys=ON; PRAGMA synchronous=FULL;");
            command.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private T Read<T>(Func<SqliteConnection, T> read)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try { using var db = Open(_connectionString); return read(db); }
            catch (BookmarkException) { throw; }
            catch { throw new BookmarkException(ResultCode.PersistenceFailed); }
        }
    }

    private T Write<T>(string operation, Func<SqliteConnection, SqliteTransaction, T> action) => Read(db =>
    {
        using var tx = db.BeginTransaction();
        bool undoable = IsUndoable(operation);
        if (undoable) BeginUndoCapture(db, tx);
        T result = action(db, tx);
        UndoEntry? undo = undoable ? CompleteUndoCapture(db, tx) : null;
        _beforeCommit?.Invoke(operation);
        tx.Commit();
        if (undo is { Patches.Count: > 0 }) _undo.Push(undo);
        return result;
    });

    private string Timestamp() => _utcNow().ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static int ExecuteExisting(SqliteConnection db, SqliteTransaction tx, Guid id, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(db, tx, sql, parameters);
        command.Parameters.AddWithValue("$id", id.ToString());
        int count = command.ExecuteNonQuery();
        if (count != 1) throw new BookmarkException(ResultCode.TargetUnavailable);
        return count;
    }

    private static Bookmark? FindId(SqliteConnection db, SqliteTransaction? tx, Guid id, bool includeSnapshotContent = true)
    {
        string columns = includeSnapshotContent ? Columns : SummaryColumns;
        using var command = Command(db, tx, "SELECT " + columns + " FROM bookmarks WHERE id=$id", ("$id", id.ToString()));
        using var reader = command.ExecuteReader();
        return reader.Read() ? Materialize(reader, includeSnapshotContent) : null;
    }

    private static Bookmark? FindTarget(SqliteConnection db, SqliteTransaction tx, CapturedTarget target, string normalized)
    {
        using var command = Command(db, tx, "SELECT " + Columns + " FROM bookmarks WHERE kind=$kind AND normalized_path=$path AND ifnull(sheet_name,'')=$sheet AND ifnull(cell_address,'')=$cell AND ifnull(word_start,-1)=$word AND ifnull(slide_id,-1)=$slide AND ifnull(pdf_page,-1)=$pdf AND ifnull(text_offset,-1)=$text AND ifnull(text_selection_end,-1)=$textEnd",
            ("$kind", (int)target.Kind), ("$path", normalized), ("$sheet", target.SheetName ?? ""), ("$cell", target.CellAddress ?? ""), ("$word", target.WordStart ?? -1), ("$slide", target.SlideId ?? -1), ("$pdf", target.PdfPage ?? -1), ("$text", target.TextOffset ?? -1), ("$textEnd", target.TextSelectionEnd ?? -1));
        using var reader = command.ExecuteReader();
        return reader.Read() ? Materialize(reader) : null;
    }

    private static Bookmark Materialize(SqliteDataReader row, bool includeSnapshotContent = true)
    {
        var target = new CapturedTarget((TargetKind)row.GetInt32(1), row.GetString(2), StringOrNull(row, 4), StringOrNull(row, 5), row.IsDBNull(12) ? null : row.GetBoolean(12),
            row.IsDBNull(16) ? null : row.GetInt32(16), row.IsDBNull(17) ? null : row.GetInt32(17), row.IsDBNull(18) ? null : row.GetInt32(18), row.IsDBNull(19) ? null : row.GetInt32(19), StringOrNull(row, 20), row.IsDBNull(21) ? null : row.GetInt32(21),
            StringOrNull(row, 22), row.IsDBNull(23) ? null : row.GetInt32(23), StringOrNull(row, 24));
        var bookmark = new Bookmark(
        Guid.Parse(row.GetString(0)),
        includeSnapshotContent ? ValidatedTarget(target) : target,
        row.GetString(3), row.GetString(6), row.GetString(7), DateTimeOffset.Parse(row.GetString(8), CultureInfo.InvariantCulture),
        DateTimeOffset.Parse(row.GetString(9), CultureInfo.InvariantCulture), row.GetInt64(10), DateOrNull(row, 11), DateOrNull(row, 13),
        row.IsDBNull(14) ? null : (ResultCode)row.GetInt32(14), DateOrNull(row, 15), row.IsDBNull(25) ? null : Guid.Parse(row.GetString(25)), ValidatedColor(row.GetInt32(26)), row.GetBoolean(27),
        row.FieldCount > 28 && !row.IsDBNull(28) ? row.GetInt64(28) : null);
        if (row.GetInt32(27) is not (0 or 1) || !bookmark.IsFolder && bookmark.FolderExpanded)
            throw new BookmarkException(ResultCode.PersistenceFailed);
        if (bookmark.IsFolder)
        {
            try
            {
                if (bookmark.Target != new CapturedTarget(TargetKind.BookmarkFolder, "") || bookmark.NormalizedPath != bookmark.Id.ToString()
                    || BookmarkFolderPolicy.ValidateName(bookmark.DisplayName) != bookmark.DisplayName || bookmark.LastResumeAtUtc is not null || bookmark.LastResumeResult is not null)
                    throw new BookmarkException(ResultCode.PersistenceFailed);
            }
            catch (BookmarkException) { throw new BookmarkException(ResultCode.PersistenceFailed); }
        }
        return bookmark;
    }

    private static BookmarkColor ValidatedColor(int value) => Enum.IsDefined((BookmarkColor)value)
        ? (BookmarkColor)value : throw new BookmarkException(ResultCode.PersistenceFailed);

    private static CapturedTarget ValidatedTarget(CapturedTarget target)
    {
        if (target.Kind != TargetKind.NotepadSnapshot) return target;
        try { return NotepadSnapshotPolicy.Validate(target); }
        catch (BookmarkException) { throw new BookmarkException(ResultCode.PersistenceFailed); }
    }

    private static string? StringOrNull(SqliteDataReader row, int index) => row.IsDBNull(index) ? null : row.GetString(index);
    private static DateTimeOffset? DateOrNull(SqliteDataReader row, int index) => row.IsDBNull(index) ? null : DateTimeOffset.Parse(row.GetString(index), CultureInfo.InvariantCulture);
}

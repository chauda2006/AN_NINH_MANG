using System.Text;
using Microsoft.Data.Sqlite;

namespace FileGuard;

public sealed partial class FileGuardStore
{
    private readonly string _connectionString;
    private readonly string _databasePath;
    private readonly string _dataPath;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public FileGuardStore(IWebHostEnvironment environment)
    {
        _dataPath = Path.Combine(environment.ContentRootPath, "data");
        Directory.CreateDirectory(_dataPath);
        _databasePath = Path.Combine(_dataPath, "fileguard.db");
        _connectionString = new SqliteConnectionStringBuilder { DataSource = _databasePath, ForeignKeys = true }.ToString();
    }

    public string DataPath => _dataPath;
    private SqliteConnection Open() => new(_connectionString);

    public async Task InitializeAsync()
    {
        await using var connection = Open();
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA foreign_keys=ON;
            CREATE TABLE IF NOT EXISTS folders(
              id INTEGER PRIMARY KEY,
              path TEXT NOT NULL UNIQUE,
              added_at TEXT NOT NULL,
              last_scanned_at TEXT NULL,
              include_subdirectories INTEGER NOT NULL DEFAULT 1,
              scan_error TEXT NULL,
              ignore_temporary INTEGER NOT NULL DEFAULT 1,
              is_paused INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS files(
              folder_id INTEGER NOT NULL,
              path TEXT NOT NULL,
              hash TEXT NOT NULL,
              size INTEGER NOT NULL,
              modified_at TEXT NOT NULL,
              PRIMARY KEY(folder_id,path)
            );
            CREATE TABLE IF NOT EXISTS observed_files(
              folder_id INTEGER NOT NULL,
              path TEXT NOT NULL,
              hash TEXT NOT NULL,
              size INTEGER NOT NULL,
              modified_at TEXT NOT NULL,
              status TEXT NOT NULL,
              last_seen TEXT NOT NULL,
              PRIMARY KEY(folder_id,path)
            );
            CREATE TABLE IF NOT EXISTS events(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              folder_id INTEGER,
              path TEXT NOT NULL,
              folder_path TEXT NOT NULL DEFAULT '',
              kind TEXT NOT NULL,
              occurred_at TEXT NOT NULL,
              detail TEXT
            );
            CREATE TABLE IF NOT EXISTS alerts(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              folder_id INTEGER NOT NULL,
              path TEXT NOT NULL,
              kind TEXT NOT NULL,
              occurred_at TEXT NOT NULL,
              detail TEXT NOT NULL,
              old_hash TEXT NULL,
              current_hash TEXT NULL,
              previous_path TEXT NULL,
              acknowledged_at TEXT NULL,
              dismissed_at TEXT NULL,
              resolved_at TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS settings(
              key TEXT PRIMARY KEY,
              value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS dismissed_downloads(
              id TEXT PRIMARY KEY,
              folder_id INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS locked_baselines(
              folder_id INTEGER NOT NULL,
              locked_hash TEXT NOT NULL,
              original_hash TEXT NOT NULL,
              original_size INTEGER NOT NULL,
              original_modified TEXT NOT NULL,
              protected_snapshot BLOB NULL,
              PRIMARY KEY(folder_id,locked_hash)
            );
            CREATE INDEX IF NOT EXISTS ix_events_occurred ON events(id DESC);
            CREATE INDEX IF NOT EXISTS ix_alerts_open ON alerts(resolved_at,acknowledged_at,occurred_at);
            CREATE INDEX IF NOT EXISTS ix_observed_folder ON observed_files(folder_id,status);
            INSERT OR IGNORE INTO settings(key,value) VALUES('scan_interval_minutes','0');
            INSERT OR IGNORE INTO settings(key,value) VALUES('include_subdirectories','true');
            INSERT OR IGNORE INTO settings(key,value) VALUES('scan_on_startup','true');
            INSERT OR IGNORE INTO settings(key,value) VALUES('real_time_monitoring','true');
            INSERT OR IGNORE INTO settings(key,value) VALUES('ignored_extensions','.tmp,.log');
            """;
        await command.ExecuteNonQueryAsync();
        await EnsureColumnAsync(connection, "locked_baselines", "protected_snapshot", "BLOB NULL");
        await EnsureColumnAsync(connection, "folders", "last_scanned_at", "TEXT NULL");
        await EnsureColumnAsync(connection, "folders", "include_subdirectories", "INTEGER NOT NULL DEFAULT 1");
        await EnsureColumnAsync(connection, "folders", "scan_error", "TEXT NULL");
        await EnsureColumnAsync(connection, "folders", "ignore_temporary", "INTEGER NOT NULL DEFAULT 1");
        await EnsureColumnAsync(connection, "folders", "is_paused", "INTEGER NOT NULL DEFAULT 0");
        await EnsureColumnAsync(connection, "folders", "is_file", "INTEGER NOT NULL DEFAULT 0");
        await EnsureColumnAsync(connection, "files", "tracking_id", "TEXT NULL");
        await EnsureColumnAsync(connection, "observed_files", "previous_path", "TEXT NULL");
        var lookup = connection.CreateCommand();
        lookup.CommandText = "CREATE INDEX IF NOT EXISTS ix_observed_origin ON observed_files(folder_id,COALESCE(previous_path,path))";
        await lookup.ExecuteNonQueryAsync();
        await EnsureColumnAsync(connection, "alerts", "dismissed_at", "TEXT NULL");
        await EnsureColumnAsync(connection, "alerts", "old_hash", "TEXT NULL");
        await EnsureColumnAsync(connection, "alerts", "previous_path", "TEXT NULL");
        await EnsureColumnAsync(connection, "events", "folder_path", "TEXT NOT NULL DEFAULT ''");
        var backfillEventFolders = connection.CreateCommand(); backfillEventFolders.CommandText = "UPDATE events SET folder_path=(SELECT path FROM folders WHERE folders.id=events.folder_id) WHERE folder_id IS NOT NULL AND folder_path=''";
        await backfillEventFolders.ExecuteNonQueryAsync();
    }

    private static async Task EnsureColumnAsync(SqliteConnection connection, string table, string column, string definition)
    {
        var check = connection.CreateCommand();
        check.CommandText = $"PRAGMA table_info({table})";
        await using var reader = await check.ExecuteReaderAsync();
        while (await reader.ReadAsync()) if (reader.GetString(1).Equals(column, StringComparison.OrdinalIgnoreCase)) return;
        await reader.DisposeAsync();
        var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        await alter.ExecuteNonQueryAsync();
    }

    public async Task<List<FolderDto>> FoldersAsync()
    {
        var folders = new List<FolderDto>();
        await using var connection = Open(); await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT f.id,f.path,f.added_at,
              (SELECT COUNT(*) FROM observed_files o WHERE o.folder_id=f.id),
              f.last_scanned_at,f.include_subdirectories,f.ignore_temporary,f.is_paused,f.scan_error,f.is_file
            FROM folders f ORDER BY f.id DESC
            """;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) folders.Add(new(reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetInt32(5) != 0, reader.GetInt32(6) != 0, reader.GetInt32(7) != 0, reader.IsDBNull(8) ? null : reader.GetString(8), reader.GetInt32(9) != 0));
        return folders;
    }

    public async Task<FolderDto?> FolderAsync(int id) => (await FoldersAsync()).FirstOrDefault(folder => folder.Id == id);

    internal async Task<HashSet<string>> DismissedDownloadsAsync()
    {
        await using var connection = Open(); await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM dismissed_downloads";
        var ids = new HashSet<string>();
        await using var rows = await command.ExecuteReaderAsync();
        while (await rows.ReadAsync()) ids.Add(rows.GetString(0));
        return ids;
    }

    internal async Task DismissDownloadAsync(DownloadMatch match)
    {
        await using var connection = Open(); await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO dismissed_downloads(id, folder_id) SELECT $id, id FROM folders WHERE id=$folder";
        command.Parameters.AddWithValue("$id", match.Id);
        command.Parameters.AddWithValue("$folder", match.FolderId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<string?> FolderPathAsync(int id)
    {
        await using var connection = Open(); await connection.OpenAsync();
        var command = connection.CreateCommand(); command.CommandText = "SELECT path FROM folders WHERE id=$id"; command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteScalarAsync() as string;
    }

    public async Task<bool> FolderExistsAsync(string path)
    {
        await using var connection = Open(); await connection.OpenAsync();
        var command = connection.CreateCommand(); command.CommandText = "SELECT EXISTS(SELECT 1 FROM folders WHERE path=$path COLLATE NOCASE)"; command.Parameters.AddWithValue("$path", path);
        return Convert.ToInt32(await command.ExecuteScalarAsync()) == 1;
    }

    public async Task<int> AddFolderAsync(string path, bool includeSubdirectories, bool ignoreTemporary, bool isFile = false)
    {
        await using var connection = Open(); await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO folders(path,added_at,include_subdirectories,ignore_temporary,is_file) VALUES($path,$at,$recursive,$ignore,$file); SELECT last_insert_rowid();";
        command.Parameters.AddWithValue("$file", isFile ? 1 : 0);
        command.Parameters.AddWithValue("$path", path); command.Parameters.AddWithValue("$at", Now()); command.Parameters.AddWithValue("$recursive", includeSubdirectories ? 1 : 0); command.Parameters.AddWithValue("$ignore", ignoreTemporary ? 1 : 0);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public async Task<bool> SetFolderPausedAsync(int id, bool paused)
    {
        await using var connection = Open(); await connection.OpenAsync(); await using var transaction = connection.BeginTransaction();
        var query = connection.CreateCommand(); query.Transaction = transaction; query.CommandText = "SELECT path FROM folders WHERE id=$id"; query.Parameters.AddWithValue("$id", id);
        var path = await query.ExecuteScalarAsync() as string;
        if (path is null) return false;
        var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = "UPDATE folders SET is_paused=$paused WHERE id=$id";
        command.Parameters.AddWithValue("$paused", paused ? 1 : 0); command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync();
        await InsertEventAsync(connection, transaction, id, path, paused ? "folder_paused" : "folder_resumed", paused ? "Đã tạm dừng giám sát thư mục." : "Đã tiếp tục giám sát thư mục.", Now());
        await transaction.CommitAsync(); return true;
    }

    public async Task RecordGlobalEventAsync(string kind, string detail, string path = "", string folderPath = "")
    {
        await using var connection = Open(); await connection.OpenAsync();
        var command = connection.CreateCommand(); command.CommandText = "INSERT INTO events(folder_id,path,folder_path,kind,occurred_at,detail) VALUES(NULL,$path,$folderPath,$kind,$at,$detail)";
        command.Parameters.AddWithValue("$path", path); command.Parameters.AddWithValue("$folderPath", folderPath); command.Parameters.AddWithValue("$kind", kind); command.Parameters.AddWithValue("$at", Now()); command.Parameters.AddWithValue("$detail", detail);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<bool> RemoveFolderAsync(int id)
    {
        await _writeGate.WaitAsync();
        try
        {
            await using var connection = Open(); await connection.OpenAsync(); await using var transaction = connection.BeginTransaction();
            var getPath = connection.CreateCommand(); getPath.Transaction = transaction; getPath.CommandText = "SELECT path FROM folders WHERE id=$id"; getPath.Parameters.AddWithValue("$id", id);
            var removedPath = await getPath.ExecuteScalarAsync() as string;
            if (removedPath is null) return false;
            foreach (var table in new[] { "files", "observed_files", "alerts", "locked_baselines" })
            {
                var delete = connection.CreateCommand(); delete.Transaction = transaction; delete.CommandText = $"DELETE FROM {table} WHERE folder_id=$id"; delete.Parameters.AddWithValue("$id", id); await delete.ExecuteNonQueryAsync();
            }
            var detachEvents = connection.CreateCommand(); detachEvents.Transaction = transaction; detachEvents.CommandText = "UPDATE events SET folder_id=NULL WHERE folder_id=$id"; detachEvents.Parameters.AddWithValue("$id", id); await detachEvents.ExecuteNonQueryAsync();
            var folder = connection.CreateCommand(); folder.Transaction = transaction; folder.CommandText = "DELETE FROM folders WHERE id=$id"; folder.Parameters.AddWithValue("$id", id);
            var affected = await folder.ExecuteNonQueryAsync();
            if (affected > 0)
            {
                var log = connection.CreateCommand(); log.Transaction = transaction; log.CommandText = "INSERT INTO events(folder_id,path,kind,occurred_at,detail) VALUES(NULL,$path,'folder_removed',$at,'Đã xóa thư mục khỏi danh sách giám sát.')";
                log.Parameters.AddWithValue("$path", removedPath); log.Parameters.AddWithValue("$at", Now()); await log.ExecuteNonQueryAsync();
                var preserveRemovedPath = connection.CreateCommand(); preserveRemovedPath.Transaction = transaction; preserveRemovedPath.CommandText = "UPDATE events SET folder_path=$path WHERE id=last_insert_rowid()";
                preserveRemovedPath.Parameters.AddWithValue("$path", removedPath); await preserveRemovedPath.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync(); return affected > 0;
        }
        finally { _writeGate.Release(); }
    }

    public async Task<SettingsDto> SettingsAsync()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using var connection = Open(); await connection.OpenAsync();
        var command = connection.CreateCommand(); command.CommandText = "SELECT key,value FROM settings";
        await using var reader = await command.ExecuteReaderAsync(); while (await reader.ReadAsync()) values[reader.GetString(0)] = reader.GetString(1);
        return new(int.TryParse(values.GetValueOrDefault("scan_interval_minutes"), out var minutes) ? minutes : 0,
            bool.TryParse(values.GetValueOrDefault("include_subdirectories"), out var recursive) && recursive,
            !bool.TryParse(values.GetValueOrDefault("scan_on_startup"), out var startup) || startup,
            !bool.TryParse(values.GetValueOrDefault("real_time_monitoring"), out var realtime) || realtime,
            NormalizeExtensions(values.GetValueOrDefault("ignored_extensions") ?? ".tmp,.log"));
    }

    public async Task SaveSettingsAsync(SaveSettingsRequest settings)
    {
        await using var connection = Open(); await connection.OpenAsync(); await using var transaction = connection.BeginTransaction();
        foreach (var (key, value) in new[]
        {
            ("scan_interval_minutes", settings.ScanIntervalMinutes.ToString()),
            ("include_subdirectories", settings.IncludeSubdirectories.ToString().ToLowerInvariant()),
            ("scan_on_startup", settings.ScanOnStartup.ToString().ToLowerInvariant()),
            ("real_time_monitoring", settings.RealTimeMonitoring.ToString().ToLowerInvariant()),
            ("ignored_extensions", NormalizeExtensions(settings.IgnoredExtensions))
        })
        {
            var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = "INSERT INTO settings(key,value) VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
            command.Parameters.AddWithValue("$key", key); command.Parameters.AddWithValue("$value", value); await command.ExecuteNonQueryAsync();
        }
        var recursive = connection.CreateCommand(); recursive.Transaction = transaction;
        recursive.CommandText = "UPDATE folders SET include_subdirectories=$value WHERE is_file=0";
        recursive.Parameters.AddWithValue("$value", settings.IncludeSubdirectories ? 1 : 0);
        await recursive.ExecuteNonQueryAsync();
        var log = connection.CreateCommand(); log.Transaction = transaction;
        log.CommandText = "INSERT INTO events(folder_id,path,kind,occurred_at,detail) VALUES(NULL,'','settings_saved',$at,$detail)";
        log.Parameters.AddWithValue("$at", Now()); log.Parameters.AddWithValue("$detail", "Đã lưu cấu hình quét, watcher và danh sách đuôi tệp ngoại lệ.");
        await log.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
    }

    public async Task<List<FileDto>> FilesAsync(int? folderId = null, string? status = null, string? search = null)
    {
        var result = new List<FileDto>();
        await using var connection = Open(); await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT f.folder_id,d.path,COALESCE(o.path,f.path),COALESCE(o.hash,f.hash),f.hash,
              COALESCE(o.size,f.size),COALESCE(o.modified_at,f.modified_at,''),
              CASE WHEN o.path IS NULL THEN CASE WHEN d.last_scanned_at IS NULL THEN 'pending' ELSE 'deleted' END
                   WHEN o.previous_path IS NOT NULL THEN o.status WHEN o.hash=f.hash THEN 'intact' ELSE 'modified' END,
              COALESCE(o.last_seen,d.last_scanned_at,''),o.previous_path,f.tracking_id
            FROM files f JOIN folders d ON d.id=f.folder_id
            LEFT JOIN observed_files o ON o.folder_id=f.folder_id AND COALESCE(o.previous_path,o.path)=f.path
            WHERE ($folder IS NULL OR f.folder_id=$folder)
            UNION ALL
            SELECT o.folder_id,d.path,o.path,o.hash,NULL,o.size,o.modified_at,'added',o.last_seen,NULL,NULL
            FROM observed_files o JOIN folders d ON d.id=o.folder_id
            LEFT JOIN files f ON f.folder_id=o.folder_id AND f.path=o.path
            WHERE f.path IS NULL AND o.previous_path IS NULL AND ($folder IS NULL OR o.folder_id=$folder)
            ORDER BY 3 COLLATE NOCASE
            """;
        command.Parameters.AddWithValue("$folder", folderId is null ? DBNull.Value : folderId.Value);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var path = reader.GetString(2);
            var size = reader.GetInt64(5);
            var state = reader.GetString(7);
            if (state == "intact" && size == 0 && path.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
                state = "empty";
            var item = new FileDto(reader.GetInt32(0), reader.GetString(1), path, reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), size, reader.GetString(6), state,
                reader.IsDBNull(8) ? "" : reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10));
            if (!string.IsNullOrWhiteSpace(status) && !item.Status.Equals(status, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrWhiteSpace(search) && !item.Path.Contains(search, StringComparison.OrdinalIgnoreCase) && !item.FolderPath.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(item);
        }
        return result;
    }

    public async Task<ScanResult> ApplyBaselineAsync(int folderId, string root, List<FileRow> current, bool folderAdded = false)
    {
        await _writeGate.WaitAsync();
        try
        {
            await using var connection = Open(); await connection.OpenAsync(); await using var transaction = connection.BeginTransaction();
            foreach (var table in new[] { "files", "observed_files" })
            {
                var clear = connection.CreateCommand(); clear.Transaction = transaction; clear.CommandText = $"DELETE FROM {table} WHERE folder_id=$id"; clear.Parameters.AddWithValue("$id", folderId); await clear.ExecuteNonQueryAsync();
            }
            var closeAlerts = connection.CreateCommand(); closeAlerts.Transaction = transaction; closeAlerts.CommandText = "UPDATE alerts SET resolved_at=$at WHERE folder_id=$id AND resolved_at IS NULL"; closeAlerts.Parameters.AddWithValue("$at", Now()); closeAlerts.Parameters.AddWithValue("$id", folderId); await closeAlerts.ExecuteNonQueryAsync();
            var now = Now();
            foreach (var file in current)
            {
                await InsertFileAsync(connection, transaction, "files", folderId, file, "intact", now);
                await InsertFileAsync(connection, transaction, "observed_files", folderId, file, "intact", now);
            }
            await UpdateFolderScanAsync(connection, transaction, folderId, now, null);
            if (folderAdded) await InsertEventAsync(connection, transaction, folderId, root, "folder_added", "Đã thêm vào danh sách giám sát.", now);
            await InsertEventAsync(connection, transaction, folderId, root, "baseline", $"Đã tạo mốc SHA-256 cho {current.Count} tập tin.", now);
            await InsertEventAsync(connection, transaction, folderId, root, "baseline_scan", $"Hoàn tất quét mốc chuẩn · {current.Count} tập tin.", now);
            await transaction.CommitAsync(); return new(current.Count, 0, now);
        }
        finally { _writeGate.Release(); }
    }

    public async Task<ScanResult> ApplyScanAsync(int folderId, string root, List<FileRow> current, IReadOnlySet<string> ignoredExtensions, string scanKind, bool recursive, bool singleFile)
    {
        await _writeGate.WaitAsync();
        try
        {
            await using var connection = Open(); await connection.OpenAsync(); await using var transaction = connection.BeginTransaction();
            var baseline = new Dictionary<string, FileRow>(StringComparer.Ordinal);
            var ignoredBaselinePaths = new List<string>();
            var oldRead = connection.CreateCommand(); oldRead.Transaction = transaction; oldRead.CommandText = "SELECT path,hash,size,modified_at,tracking_id FROM files WHERE folder_id=$id"; oldRead.Parameters.AddWithValue("$id", folderId);
            await using (var reader = await oldRead.ExecuteReaderAsync()) while (await reader.ReadAsync())
            {
                var path = reader.GetString(0);
                // Đuôi bị bỏ qua hoặc nằm ngoài phạm vi quét thì không so sánh (tránh báo xóa giả).
                if (!singleFile && (IsIgnoredExtension(path, ignoredExtensions) || (!recursive && !string.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase)))) ignoredBaselinePaths.Add(path);
                else baseline[path] = new(path, reader.GetString(1), reader.GetInt64(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4));
            }
            foreach (var path in ignoredBaselinePaths)
            {
                foreach (var table in new[] { "files", "observed_files" })
                {
                    var removeIgnored = connection.CreateCommand(); removeIgnored.Transaction = transaction; removeIgnored.CommandText = $"DELETE FROM {table} WHERE folder_id=$id AND path=$path";
                    removeIgnored.Parameters.AddWithValue("$id", folderId); removeIgnored.Parameters.AddWithValue("$path", path); await removeIgnored.ExecuteNonQueryAsync();
                }
            }
            var currentByPath = current.ToDictionary(file => file.Path, StringComparer.Ordinal);
            var currentIssues = new Dictionary<string, (string Kind, FileRow? File, string Detail)>(StringComparer.Ordinal);
            foreach (var expected in baseline.Values)
            {
                if (!currentByPath.TryGetValue(expected.Path, out var actual)) currentIssues[expected.Path] = ("deleted", null, "Không tìm thấy tệp ở vị trí cũ. Tệp có thể đã bị xóa hoặc chuyển sang nơi khác.");
                else if (!string.Equals(expected.Hash, actual.Hash, StringComparison.OrdinalIgnoreCase)) currentIssues[expected.Path] = ("modified", actual, "Mã SHA-256 hiện tại khác với mốc gốc.");
            }
            foreach (var actual in current.Where(file => !baseline.ContainsKey(file.Path))) currentIssues[actual.Path] = ("added", actual, "Tập tin chưa có trong mốc đối chiếu.");
            var renameSources = new Dictionary<string, string>(StringComparer.Ordinal);
            var deletedFiles = baseline.Values.Where(file => !currentByPath.ContainsKey(file.Path)).ToList();
            var addedFiles = current.Where(file => !baseline.ContainsKey(file.Path)).ToList();
            foreach (var added in addedFiles)
            {
                // A single-file scan only supplies an alternate path after verifying its identity.
                // For a folder, never infer a move from equal content alone.
                var renamedFrom = singleFile ? deletedFiles.SingleOrDefault()
                    : deletedFiles.FirstOrDefault(file => added.TrackingId != null && file.TrackingId == added.TrackingId);
                if (renamedFrom is null) continue;
                renameSources[added.Path] = renamedFrom.Path;
                var moved = !string.Equals(Path.GetDirectoryName(renamedFrom.Path), Path.GetDirectoryName(added.Path), StringComparison.OrdinalIgnoreCase);
                var renamed = Path.GetFileName(renamedFrom.Path) != Path.GetFileName(added.Path);
                var description = moved ? (renamed ? "Tệp đã di chuyển và đổi tên" : "Tệp đã di chuyển") : "Tệp đã đổi tên";
                if (renamedFrom.Hash != added.Hash) description += " và nội dung cũng đã thay đổi";
                currentIssues[added.Path] = (moved ? "moved" : "renamed", added, $"{description} từ {renamedFrom.Path} đến {added.Path}.");
                currentIssues.Remove(renamedFrom.Path);
                deletedFiles.Remove(renamedFrom);
            }

            var openAlerts = new Dictionary<string, (long Id, string Kind, string? Hash, bool Dismissed)>(StringComparer.Ordinal);
            var alertsRead = connection.CreateCommand(); alertsRead.Transaction = transaction; alertsRead.CommandText = "SELECT id,path,kind,current_hash,dismissed_at IS NOT NULL FROM alerts WHERE folder_id=$id AND resolved_at IS NULL AND acknowledged_at IS NULL"; alertsRead.Parameters.AddWithValue("$id", folderId);
            await using (var reader = await alertsRead.ExecuteReaderAsync()) while (await reader.ReadAsync()) openAlerts[reader.GetString(1)] = (reader.GetInt64(0), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), Convert.ToInt32(reader.GetValue(4)) != 0);

            var now = Now(); var newAlerts = 0;
            foreach (var old in openAlerts)
            {
                if (!currentIssues.TryGetValue(old.Key, out var issue) || issue.Kind != old.Value.Kind || (old.Value.Dismissed && !string.Equals(old.Value.Hash, issue.File?.Hash, StringComparison.OrdinalIgnoreCase)))
                {
                    var close = connection.CreateCommand(); close.Transaction = transaction; close.CommandText = "UPDATE alerts SET resolved_at=$at WHERE id=$id"; close.Parameters.AddWithValue("$at", now); close.Parameters.AddWithValue("$id", old.Value.Id); await close.ExecuteNonQueryAsync();
                    if (!currentIssues.ContainsKey(old.Key) && baseline.TryGetValue(old.Key, out var restored) && currentByPath.GetValueOrDefault(old.Key)?.Hash == restored.Hash)
                        await InsertEventAsync(connection, transaction, folderId, old.Key, "restored", "Tập tin đã trở lại trạng thái khớp với mốc gốc.", now);
                }
            }
            foreach (var (path, issue) in currentIssues)
            {
                if (openAlerts.TryGetValue(path, out var old) && old.Kind == issue.Kind)
                {
                    if (old.Dismissed && !string.Equals(old.Hash, issue.File?.Hash, StringComparison.OrdinalIgnoreCase)) { /* a new state deserves a fresh alert */ }
                    else
                    {
                        var update = connection.CreateCommand(); update.Transaction = transaction; update.CommandText = "UPDATE alerts SET current_hash=$hash,detail=$detail WHERE id=$id";
                        update.Parameters.AddWithValue("$hash", issue.File?.Hash is null ? DBNull.Value : issue.File.Hash); update.Parameters.AddWithValue("$detail", issue.Detail); update.Parameters.AddWithValue("$id", old.Id); await update.ExecuteNonQueryAsync();
                        if (!string.Equals(old.Hash, issue.File?.Hash, StringComparison.OrdinalIgnoreCase))
                            await InsertEventAsync(connection, transaction, folderId, path, issue.Kind, "Tập tin tiếp tục bị thay đổi.", Now());
                        continue;
                    }
                }
                var add = connection.CreateCommand(); add.Transaction = transaction;
                add.CommandText = "INSERT INTO alerts(folder_id,path,kind,occurred_at,detail,old_hash,current_hash,previous_path) VALUES($folder,$path,$kind,$at,$detail,$oldHash,$hash,$previousPath)";
                var oldHash = renameSources.TryGetValue(path, out var renamedPath) && baseline.TryGetValue(renamedPath, out var renamedBaseline)
                    ? renamedBaseline.Hash
                    : baseline.TryGetValue(path, out var originalBaseline) ? originalBaseline.Hash : null;
                add.Parameters.AddWithValue("$folder", folderId); add.Parameters.AddWithValue("$path", path); add.Parameters.AddWithValue("$kind", issue.Kind); add.Parameters.AddWithValue("$at", now); add.Parameters.AddWithValue("$detail", issue.Detail); add.Parameters.AddWithValue("$oldHash", oldHash is null ? DBNull.Value : oldHash); add.Parameters.AddWithValue("$hash", issue.File?.Hash is null ? DBNull.Value : issue.File.Hash); add.Parameters.AddWithValue("$previousPath", renameSources.GetValueOrDefault(path) is { } oldPath ? oldPath : DBNull.Value);
                await add.ExecuteNonQueryAsync();
                await InsertEventAsync(connection, transaction, folderId, path, issue.Kind, issue.Detail, now);
                newAlerts++;
            }

            var clearObserved = connection.CreateCommand(); clearObserved.Transaction = transaction; clearObserved.CommandText = "DELETE FROM observed_files WHERE folder_id=$id"; clearObserved.Parameters.AddWithValue("$id", folderId); await clearObserved.ExecuteNonQueryAsync();
            foreach (var actual in current)
            {
                var previous = renameSources.GetValueOrDefault(actual.Path);
                var status = currentIssues.TryGetValue(actual.Path, out var issue) ? issue.Kind : "intact";
                await InsertFileAsync(connection, transaction, "observed_files", folderId, actual, status, now, previous);
                if (actual.TrackingId != null && baseline.TryGetValue(previous ?? actual.Path, out var expected) && actual.TrackingId != expected.TrackingId)
                {
                    // Office can replace the file on save. Track the new ID without trusting new content.
                    var track = connection.CreateCommand(); track.Transaction = transaction;
                    track.CommandText = "UPDATE files SET tracking_id=$key WHERE folder_id=$id AND path=$path";
                    track.Parameters.AddWithValue("$key", actual.TrackingId);
                    track.Parameters.AddWithValue("$id", folderId); track.Parameters.AddWithValue("$path", expected.Path);
                    await track.ExecuteNonQueryAsync();
                }
            }
            await UpdateFolderScanAsync(connection, transaction, folderId, now, null);
            await InsertEventAsync(connection, transaction, folderId, root, scanKind, $"Hoàn tất quét · {current.Count} tập tin · {newAlerts} cảnh báo mới.", now);
            await transaction.CommitAsync(); return new(current.Count, newAlerts, now);
        }
        finally { _writeGate.Release(); }
    }

    private static async Task InsertFileAsync(SqliteConnection connection, SqliteTransaction transaction, string table, int folderId, FileRow file, string status, string now, string? previousPath = null)
    {
        var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = table == "files"
            ? "INSERT INTO files(folder_id,path,hash,size,modified_at,tracking_id) VALUES($id,$path,$hash,$size,$modified,$extra)"
            : "INSERT INTO observed_files(folder_id,path,hash,size,modified_at,status,last_seen,previous_path) VALUES($id,$path,$hash,$size,$modified,$status,$seen,$extra)";
        command.Parameters.AddWithValue("$extra", (object?)(table == "files" ? file.TrackingId : previousPath) ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", folderId); command.Parameters.AddWithValue("$path", file.Path); command.Parameters.AddWithValue("$hash", file.Hash); command.Parameters.AddWithValue("$size", file.Size); command.Parameters.AddWithValue("$modified", file.ModifiedAt);
        if (table != "files") { command.Parameters.AddWithValue("$status", status); command.Parameters.AddWithValue("$seen", now); }
        await command.ExecuteNonQueryAsync();
    }

    private static async Task UpdateFolderScanAsync(SqliteConnection connection, SqliteTransaction transaction, int id, string at, string? error)
    {
        var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = "UPDATE folders SET last_scanned_at=$at,scan_error=$error WHERE id=$id";
        command.Parameters.AddWithValue("$at", at); command.Parameters.AddWithValue("$error", error is null ? DBNull.Value : error); command.Parameters.AddWithValue("$id", id); await command.ExecuteNonQueryAsync();
    }

    private static async Task InsertEventAsync(SqliteConnection connection, SqliteTransaction transaction, int folderId, string path, string kind, string detail, string at)
    {
        var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = "INSERT INTO events(folder_id,path,folder_path,kind,occurred_at,detail) VALUES($folder,$path,(SELECT path FROM folders WHERE id=$folder),$kind,$at,$detail)";
        command.Parameters.AddWithValue("$folder", folderId); command.Parameters.AddWithValue("$path", path); command.Parameters.AddWithValue("$kind", kind); command.Parameters.AddWithValue("$at", at); command.Parameters.AddWithValue("$detail", detail); await command.ExecuteNonQueryAsync();
    }

    public async Task<List<EventDto>> EventsAsync(int limit)
    {
        var result = new List<EventDto>(); await using var connection = Open(); await connection.OpenAsync();
        var command = connection.CreateCommand(); command.CommandText = "SELECT e.id,e.folder_id,e.path,e.kind,e.occurred_at,e.detail,e.folder_path FROM events e ORDER BY e.id DESC LIMIT $limit"; command.Parameters.AddWithValue("$limit", limit);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) result.Add(new(reader.GetInt64(0), reader.IsDBNull(1) ? 0 : reader.GetInt32(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? "" : reader.GetString(5), reader.IsDBNull(6) ? "" : reader.GetString(6)));
        return result;
    }

    public async Task<List<AlertDto>> AlertsAsync(int limit = 1000)
    {
        var result = new List<AlertDto>(); await using var connection = Open(); await connection.OpenAsync();
        var command = connection.CreateCommand(); command.CommandText = "SELECT a.id,a.folder_id,f.path,a.path,a.kind,a.occurred_at,a.detail,COALESCE(a.old_hash,b.hash),a.current_hash,a.previous_path FROM alerts a JOIN folders f ON f.id=a.folder_id LEFT JOIN files b ON b.folder_id=a.folder_id AND b.path=a.path WHERE a.acknowledged_at IS NULL AND a.dismissed_at IS NULL AND a.resolved_at IS NULL ORDER BY a.id DESC LIMIT $limit"; command.Parameters.AddWithValue("$limit", limit);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var kind = reader.GetString(4);
            var severity = kind is "deleted" or "modified" ? "high" : "medium";
            result.Add(new(reader.GetInt64(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3), kind, reader.GetString(5), reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8), severity, reader.IsDBNull(9) ? null : reader.GetString(9)));
        }
        return result;
    }

    public async Task<AlertDto?> AlertAsync(long id)
    {
        var alerts = await AlertsAsync(int.MaxValue);
        return alerts.FirstOrDefault(alert => alert.Id == id);
    }

    public async Task<int> OpenAlertCountAsync()
    {
        await using var connection = Open(); await connection.OpenAsync();
        var command = connection.CreateCommand(); command.CommandText = "SELECT COUNT(*) FROM alerts WHERE acknowledged_at IS NULL AND dismissed_at IS NULL AND resolved_at IS NULL";
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public async Task<int?> AcknowledgeAlertAsync(long id, string? currentHash, FileRow? currentFile, bool followOutside)
    {
        await _writeGate.WaitAsync();
        try
        {
            await using var connection = Open(); await connection.OpenAsync(); await using var transaction = connection.BeginTransaction();
            var query = connection.CreateCommand(); query.Transaction = transaction; query.CommandText = "SELECT folder_id,path,previous_path FROM alerts WHERE id=$id AND acknowledged_at IS NULL AND dismissed_at IS NULL AND resolved_at IS NULL"; query.Parameters.AddWithValue("$id", id);
            int folderId; string path; string? previousPath;
            await using (var reader = await query.ExecuteReaderAsync())
            {
                if (!await reader.ReadAsync()) throw new InvalidOperationException("Cảnh báo đã được xử lý hoặc không còn tồn tại.");
                folderId = reader.GetInt32(0); path = reader.GetString(1); previousPath = reader.IsDBNull(2) ? null : reader.GetString(2);
            }
            var now = Now();
            int? newId = null;
            if (previousPath is not null)
            {
                if (currentFile is null) throw new InvalidOperationException("Tệp đã đổi vị trí lần nữa. Hãy quét lại.");
                if (followOutside)
                {
                    // The original directory stays registered. Only the moved file follows it out.
                    var register = connection.CreateCommand(); register.Transaction = transaction;
                    register.CommandText = """
                        INSERT INTO folders(path,added_at,last_scanned_at,include_subdirectories,ignore_temporary,is_paused,is_file)
                        SELECT $path,$now,$now,0,ignore_temporary,is_paused,1 FROM folders WHERE id=$id
                        RETURNING id
                        """;
                    register.Parameters.AddWithValue("$path", path); register.Parameters.AddWithValue("$now", now);
                    register.Parameters.AddWithValue("$id", folderId);
                    newId = Convert.ToInt32(await register.ExecuteScalarAsync());
                }
                var move = connection.CreateCommand(); move.Transaction = transaction;
                move.CommandText = """
                    UPDATE folders SET path=$path WHERE id=$folder AND is_file=1 AND path=$previous;
                    UPDATE files SET folder_id=$target,path=$path,tracking_id=$key WHERE folder_id=$folder AND path=$previous;
                    UPDATE observed_files SET folder_id=$target,previous_path=NULL,
                        status=CASE WHEN hash=(SELECT hash FROM files WHERE folder_id=$target AND path=$path)
                            THEN 'intact' ELSE 'modified' END
                    WHERE folder_id=$folder AND path=$path;
                    """;
                move.Parameters.AddWithValue("$folder", folderId); move.Parameters.AddWithValue("$path", path);
                move.Parameters.AddWithValue("$target", newId ?? folderId);
                move.Parameters.AddWithValue("$previous", previousPath);
                move.Parameters.AddWithValue("$key", (object?)currentFile.TrackingId ?? DBNull.Value);
                try { await move.ExecuteNonQueryAsync(); }
                catch (SqliteException error) when (error.SqliteErrorCode == 19)
                { throw new InvalidOperationException("Đường dẫn mới đã được giám sát. Hãy kiểm tra danh sách vị trí."); }
            }
            else if (currentFile is null)
            {
                foreach (var table in new[] { "files", "observed_files" })
                {
                    var remove = connection.CreateCommand(); remove.Transaction = transaction; remove.CommandText = $"DELETE FROM {table} WHERE folder_id=$folder AND path=$path";
                    remove.Parameters.AddWithValue("$folder", folderId); remove.Parameters.AddWithValue("$path", path); await remove.ExecuteNonQueryAsync();
                }
            }
            else
            {
                var upsert = connection.CreateCommand(); upsert.Transaction = transaction; upsert.CommandText = "INSERT INTO files(folder_id,path,hash,size,modified_at,tracking_id) VALUES($folder,$path,$hash,$size,$modified,$key) ON CONFLICT(folder_id,path) DO UPDATE SET hash=excluded.hash,size=excluded.size,modified_at=excluded.modified_at,tracking_id=excluded.tracking_id";
                upsert.Parameters.AddWithValue("$key", (object?)currentFile.TrackingId ?? DBNull.Value);
                upsert.Parameters.AddWithValue("$folder", folderId); upsert.Parameters.AddWithValue("$path", path); upsert.Parameters.AddWithValue("$hash", currentFile.Hash); upsert.Parameters.AddWithValue("$size", currentFile.Size); upsert.Parameters.AddWithValue("$modified", currentFile.ModifiedAt); await upsert.ExecuteNonQueryAsync();
                var observed = connection.CreateCommand(); observed.Transaction = transaction;
                observed.CommandText = "INSERT INTO observed_files(folder_id,path,hash,size,modified_at,status,last_seen) VALUES($folder,$path,$hash,$size,$modified,'intact',$seen) ON CONFLICT(folder_id,path) DO UPDATE SET hash=excluded.hash,size=excluded.size,modified_at=excluded.modified_at,status='intact',last_seen=excluded.last_seen";
                observed.Parameters.AddWithValue("$folder", folderId); observed.Parameters.AddWithValue("$path", path); observed.Parameters.AddWithValue("$hash", currentFile.Hash); observed.Parameters.AddWithValue("$size", currentFile.Size); observed.Parameters.AddWithValue("$modified", currentFile.ModifiedAt); observed.Parameters.AddWithValue("$seen", now); await observed.ExecuteNonQueryAsync();
            }
            var ack = connection.CreateCommand(); ack.Transaction = transaction; ack.CommandText = "UPDATE alerts SET acknowledged_at=$at,resolved_at=$at,current_hash=$hash WHERE id=$id"; ack.Parameters.AddWithValue("$at", now); ack.Parameters.AddWithValue("$hash", currentHash is null ? DBNull.Value : currentHash); ack.Parameters.AddWithValue("$id", id); await ack.ExecuteNonQueryAsync();
            var detail = previousPath is not null ? $"Đã cập nhật đường dẫn từ {previousPath} đến {path}. Giữ nguyên mốc SHA-256."
                : currentFile is null ? "Cảnh báo đã xác nhận; tập tin không còn tồn tại trong mốc chuẩn." : "Cảnh báo đã xác nhận; mã SHA-256 hiện tại được đặt làm mốc mới.";
            await InsertEventAsync(connection, transaction, folderId, path, "acknowledged", detail, now);
            await transaction.CommitAsync();
            return newId;
        }
        finally { _writeGate.Release(); }
    }

    public async Task DismissAlertAsync(long id)
    {
        await _writeGate.WaitAsync();
        try
        {
            await using var connection = Open(); await connection.OpenAsync(); await using var transaction = connection.BeginTransaction();
            var query = connection.CreateCommand(); query.Transaction = transaction; query.CommandText = "SELECT folder_id,path FROM alerts WHERE id=$id AND acknowledged_at IS NULL AND dismissed_at IS NULL AND resolved_at IS NULL"; query.Parameters.AddWithValue("$id", id);
            int folderId; string path;
            await using (var reader = await query.ExecuteReaderAsync())
            {
                if (!await reader.ReadAsync()) throw new InvalidOperationException("Cảnh báo đã được xử lý hoặc không còn tồn tại.");
                folderId = reader.GetInt32(0); path = reader.GetString(1);
            }
            var now = Now();
            var dismiss = connection.CreateCommand(); dismiss.Transaction = transaction; dismiss.CommandText = "UPDATE alerts SET dismissed_at=$at WHERE id=$id"; dismiss.Parameters.AddWithValue("$at", now); dismiss.Parameters.AddWithValue("$id", id); await dismiss.ExecuteNonQueryAsync();
            await InsertEventAsync(connection, transaction, folderId, path, "alert_dismissed", "Cảnh báo được đánh dấu đã xử lý; baseline SHA-256 được giữ nguyên.", now);
            await transaction.CommitAsync();
        }
        finally { _writeGate.Release(); }
    }

    public async Task<object> DashboardAsync()
    {
        var folders = await FoldersAsync(); var files = await FilesAsync(); var alertCount = await OpenAlertCountAsync();
        var statusEvents = await EventsAsync(8);
        return new { folders, files = files.Count(file => file.Status != "deleted"), safe = files.Count(file => file.Status == "intact"),
            emptyWordFiles = files.Count(file => file.Status == "empty"), alerts = alertCount, unreadAlerts = alertCount, latestEvents = statusEvents };
    }

    public async Task ClearEventsAsync()
    {
        await using var connection = Open(); await connection.OpenAsync(); await using var transaction = connection.BeginTransaction();
        var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = "DELETE FROM events"; await command.ExecuteNonQueryAsync();
        var audit = connection.CreateCommand(); audit.Transaction = transaction; audit.CommandText = "INSERT INTO events(folder_id,path,kind,occurred_at,detail) VALUES(NULL,'','history_cleared',$at,'Đã xóa nhật ký hoạt động cũ.')";
        audit.Parameters.AddWithValue("$at", Now()); await audit.ExecuteNonQueryAsync(); await transaction.CommitAsync();
    }

    public async Task<string> CreateBackupAsync()
    {
        var backupDirectory = Path.Combine(_dataPath, "backups"); Directory.CreateDirectory(backupDirectory);
        var target = Path.Combine(backupDirectory, $"fileguard-{DateTime.Now:yyyyMMdd-HHmmss}.db");
        await RecordGlobalEventAsync("database_backup", "Đã tạo bản sao lưu database SQLite.", target);
        await using var source = Open(); await source.OpenAsync();
        await using var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = target }.ToString());
        await destination.OpenAsync(); source.BackupDatabase(destination); return target;
    }

    public async Task<byte[]> ExportEventsCsvAsync()
    {
        var rows = await EventsAsync(int.MaxValue); var csv = new StringBuilder();
        csv.AppendLine("Id,ThoiGian,SuKien,DuongDanTapTin,ThuMucGiamSat,ChiTiet");
        foreach (var row in rows) csv.AppendLine(string.Join(',', new[] { row.Id.ToString(), row.OccurredAt, row.Kind, row.Path, row.FolderPath, row.Detail }.Select(Csv)));
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
    }

    public async Task RecordScanFailureAsync(int folderId, string path, string message)
    {
        await using var connection = Open(); await connection.OpenAsync(); await using var transaction = connection.BeginTransaction();
        await UpdateFolderScanAsync(connection, transaction, folderId, Now(), message);
        await InsertEventAsync(connection, transaction, folderId, path, "scan_error", message, Now());
        await transaction.CommitAsync();
    }

    public static string Now() => DateTimeOffset.Now.ToString("O");
    public static string NormalizeExtensions(string? value)
    {
        var extensions = (value ?? "").Split(new[] { ',', ';', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item.Trim())
            .Select(item => item.StartsWith('.') ? item : $".{item}")
            .Where(item => item.Length > 1 && item.Skip(1).All(character => char.IsLetterOrDigit(character) || character is '.' or '_' or '-'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase);
        return string.Join(',', extensions);
    }

    public static HashSet<string> ParseExtensions(string? value) => NormalizeExtensions(value)
        .Split(',', StringSplitOptions.RemoveEmptyEntries)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool IsIgnoredExtension(string path, IReadOnlySet<string> extensions) => extensions.Contains(Path.GetExtension(path));
    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
}

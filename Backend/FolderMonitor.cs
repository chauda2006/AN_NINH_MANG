using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace FileGuard;

public sealed partial class FolderMonitor : BackgroundService
{
    private readonly FileGuardStore _store;
    private readonly ConcurrentDictionary<int, FileSystemWatcher> _watchers = new();
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _debounce = new();
    private readonly ConcurrentDictionary<int, RenamedEventArgs> _renameHints = new();
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private volatile bool _watcherEnabled = true;
    private HashSet<string> _ignoredExtensions = FileGuardStore.ParseExtensions(".tmp,.log");
    private DateTimeOffset _lastAutomaticScan = DateTimeOffset.Now;

    public FolderMonitor(FileGuardStore store) => _store = store;

    public async Task RestoreAsync()
    {
        var settings = await _store.SettingsAsync();
        _watcherEnabled = settings.RealTimeMonitoring;
        _ignoredExtensions = FileGuardStore.ParseExtensions(settings.IgnoredExtensions);
        var folders = await _store.FoldersAsync();
        foreach (var folder in folders) if (!folder.IsPaused && _watcherEnabled) TryStartWatcher(folder);
        if (settings.ScanOnStartup) await ScanAllAsync("startup_scan");
    }

    public async Task<ScanResult> AddFolderAsync(int id, string path, bool recursive, bool ignoreTemporary)
    {
        if (_watcherEnabled && await _store.FolderAsync(id) is { } folder) TryStartWatcher(folder);
        try { return await ScanAsync(id, path, true, recursive, "baseline_scan", folderAdded: true, ignoreTemporary); }
        catch { Stop(id); throw; }
    }

    public async Task<ScanResult> ScanFolderAsync(int id, string path, bool baseline = false)
    {
        var folder = await _store.FolderAsync(id);
        if (folder is null) throw new DirectoryNotFoundException("Thư mục không còn trong danh sách giám sát.");
        if (folder.IsPaused) throw new InvalidOperationException("Thư mục đang tạm dừng giám sát.");
        return await ScanAsync(id, path, baseline, folder.IncludeSubdirectories, baseline ? "baseline_scan" : "manual_scan", ignoreTemporary: folder.IgnoreTemporary);
    }

    public async Task<ScanBatchResult> ScanAllAsync(string scanKind = "manual_scan")
    {
        var results = new List<ScanResult>(); var failures = new List<string>();
        foreach (var folder in await _store.FoldersAsync())
        {
            if (folder.IsPaused) continue;
            try { results.Add(await ScanAsync(folder.Id, folder.Path, false, folder.IncludeSubdirectories, scanKind, ignoreTemporary: folder.IgnoreTemporary)); }
            catch (Exception error)
            {
                var message = FriendlyError(error);
                failures.Add($"{folder.Path}: {message}");
            }
        }
        return new(results.Count, failures.Count, results.Sum(result => result.NewAlerts), DateTimeOffset.Now.ToString("O"), failures);
    }

    public async Task ReconfigureAsync(SettingsDto settings)
    {
        _watcherEnabled = settings.RealTimeMonitoring;
        _ignoredExtensions = FileGuardStore.ParseExtensions(settings.IgnoredExtensions);
        foreach (var watcher in _watchers.Values) watcher.Dispose();
        _watchers.Clear();
        if (_watcherEnabled)
            foreach (var folder in await _store.FoldersAsync()) if (!folder.IsPaused) TryStartWatcher(folder);
    }

    public async Task SetPausedAsync(int id, bool paused)
    {
        if (!await _store.SetFolderPausedAsync(id, paused)) throw new InvalidOperationException("Thư mục không còn trong danh sách giám sát.");
        if (paused) { Stop(id); return; }
        var folder = await _store.FolderAsync(id);
        if (folder is null) return;
        if (_watcherEnabled) TryStartWatcher(folder);
        await ScanAsync(id, folder.Path, false, folder.IncludeSubdirectories, "manual_scan", ignoreTemporary: folder.IgnoreTemporary);
    }

    public async Task AcknowledgeAlertAsync(long alertId)
    {
        FolderDto? rescan = null;
        await _scanGate.WaitAsync();
        try
        {
            var alert = await _store.AlertAsync(alertId)
                ?? throw new InvalidOperationException("Cảnh báo không còn hoạt động hoặc đã được xác nhận.");
            var folder = await _store.FolderAsync(alert.FolderId)
                ?? throw new InvalidOperationException("Vị trí không còn được giám sát.");
            var current = File.Exists(alert.Path) ? await ReadFileAsync(alert.Path, true) : null;
            var followOutside = false;
            if (alert.PreviousPath is { } previous)
            {
                var tracked = (await _store.FilesAsync(folder.Id)).FirstOrDefault(f => f.Path == alert.Path && f.PreviousPath == previous);
                if (current is null || tracked is null || current.Path != alert.Path ||
                    (tracked.TrackingId != null && current.TrackingId != tracked.TrackingId) ||
                    (tracked.TrackingId == null && current.Hash != alert.CurrentHash) ||
                    (!previous.Equals(alert.Path, StringComparison.OrdinalIgnoreCase) && File.Exists(previous)))
                    throw new InvalidOperationException("Vị trí tệp đã thay đổi. Hãy quét lại trước khi xác nhận.");
                followOutside = !folder.IsFile && !Covers(folder, alert.Path);
                if ((folder.IsFile || followOutside) && (await _store.FoldersAsync()).Any(f => f.Id != folder.Id && f.Path.Equals(alert.Path, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("Đường dẫn mới đã được giám sát riêng.");
                rescan = folder.IsFile ? folder with { Path = alert.Path } : folder;
            }
            else if ((alert.Kind == "deleted") != (current is null))
                throw new InvalidOperationException("Trạng thái tệp đã thay đổi. Hãy quét lại.");

            var newId = await _store.AcknowledgeAlertAsync(alertId, current?.Hash, current, followOutside);
            if (newId != null) rescan = await _store.FolderAsync(newId.Value);
            if (rescan is { IsFile: true, IsPaused: false } && _watcherEnabled) TryStartWatcher(rescan);
        }
        finally { _scanGate.Release(); }
        if (rescan is { IsPaused: false }) await ScanFolderAsync(rescan.Id, rescan.Path);
    }

    public async Task LocateAsync(long alertId, string path)
    {
        var alert = await _store.AlertAsync(alertId);
        if (alert?.Kind != "deleted" || await _store.FolderAsync(alert.FolderId) is not { IsFile: true } folder)
            throw new InvalidOperationException("Cảnh báo không còn áp dụng cho tệp này.");
        await ScanAsync(folder.Id, folder.Path, false, false, "manual_scan", selected: (alertId, Path.GetFullPath(path)));
    }

    public async Task DismissAlertAsync(long alertId) => await _store.DismissAlertAsync(alertId);

    private static bool Covers(FolderDto folder, string path)
    {
        var relative = Path.GetRelativePath(folder.Path, path);
        return !Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && (folder.IncludeSubdirectories || !relative.Contains(Path.DirectorySeparatorChar));
    }

    public void Stop(int id)
    {
        _renameHints.TryRemove(id, out _);
        if (_watchers.TryRemove(id, out var watcher)) watcher.Dispose();
        if (_debounce.TryRemove(id, out var token)) token.Cancel();
    }

    private bool TryStartWatcher(FolderDto folder)
    {
        var id = folder.Id;
        var path = folder.Path;
        var directory = folder.IsFile ? Path.GetDirectoryName(path)! : path;
        var recursive = !folder.IsFile && folder.IncludeSubdirectories;
        if (!Directory.Exists(directory)) return false;
        try
        {
            Stop(id);
            var watcher = new FileSystemWatcher(directory)
            {
                // Word có thể lưu bằng cách đổi tên một tệp tạm thành tệp gốc.
                Filter = folder.IsFile ? Path.GetFileName(path) : "*",
                IncludeSubdirectories = recursive,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 32 * 1024,
                EnableRaisingEvents = false
            };
            FileSystemEventHandler changed = (_, _) => QueueReconcile(id, path, recursive);
            RenamedEventHandler renamed = (_, e) =>
            {
                if (folder.IsFile && e.OldFullPath.Equals(path, StringComparison.OrdinalIgnoreCase)) _renameHints[id] = e;
                QueueReconcile(id, path, recursive);
            };
            watcher.Created += changed;
            watcher.Changed += changed;
            watcher.Deleted += changed;
            watcher.Renamed += renamed;
            watcher.Error += (_, _) => QueueReconcile(id, path, recursive);
            watcher.EnableRaisingEvents = true;
            _watchers[id] = watcher;
            return true;
        }
        catch (Exception error)
        {
            _ = _store.RecordScanFailureAsync(id, path, FriendlyError(error));
            return false;
        }
    }

    private void QueueReconcile(int id, string path, bool recursive)
    {
        var next = new CancellationTokenSource();
        _debounce.AddOrUpdate(id, next, (_, old) => { old.Cancel(); return next; });
        _ = ReconcileAfterDelayAsync(id, path, recursive, next.Token);
    }

    private async Task ReconcileAfterDelayAsync(int id, string path, bool recursive, CancellationToken token)
    {
        try
        {
            await Task.Delay(650, token);
            if (_watchers.ContainsKey(id)) await ScanAsync(id, path, false, recursive, "realtime_scan");
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            try { await _store.RecordScanFailureAsync(id, path, FriendlyError(error)); } catch { }
        }
    }

    private async Task<FileRow> ReadFileAsync(string path, bool resolveCase = false)
    {
        var word = Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                    64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                string hash;
                if (word)
                {
                    using var copy = new MemoryStream();
                    await stream.CopyToAsync(copy);
                    var bytes = copy.ToArray();
                    hash = Convert.ToHexString(SHA256.HashData(bytes));
                    WordDiff.Save(_store.DataPath, hash, bytes);
                }
                else hash = Convert.ToHexString(await SHA256.HashDataAsync(stream));
                if (resolveCase && WindowsFileIdentity.FinalPath(stream.SafeFileHandle) is { } canonical &&
                    canonical.Equals(path, StringComparison.OrdinalIgnoreCase)) path = canonical;
                var info = new FileInfo(path);
                return new(path, hash, info.Length, info.LastWriteTimeUtc.ToString("O"), WindowsFileIdentity.Key(stream.SafeFileHandle));
            }
            catch (IOException e) when (word && attempt < 3 && (e.HResult & 0xffff) is 32 or 33)
            {
                // Word có thể khóa tệp trong khi lưu rồi mở khóa mà không phát thêm sự kiện.
                await Task.Delay(250 << attempt);
            }
        }
    }

    private async Task<ScanResult> ScanAsync(int id, string root, bool baseline, bool recursive, string scanKind,
        bool folderAdded = false, bool ignoreTemporary = true, (long AlertId, string Path)? selected = null)
    {
        await _scanGate.WaitAsync();
        try
        {
            var folder = await _store.FolderAsync(id) ?? throw new InvalidOperationException("Vị trí không còn được giám sát.");
            root = folder.Path; // A queued event can outlive a path change.
            if (!folder.IsFile && !Directory.Exists(root)) throw new DirectoryNotFoundException("Thư mục không tồn tại hoặc đã bị ngắt kết nối.");
            if (folder.IsPaused && !folderAdded) throw new InvalidOperationException("Đang tạm dừng giám sát.");
            ignoreTemporary = folder.IgnoreTemporary;
            var ignoredExtensions = new HashSet<string>(_ignoredExtensions, StringComparer.OrdinalIgnoreCase);
            if (ignoreTemporary) ignoredExtensions.UnionWith(new[] { ".tmp", ".temp", ".bak", ".swp", ".part" });
            ignoredExtensions.UnionWith(new[] { ".suo", ".wsuo" }); // file trạng thái của Visual Studio
            ignoredExtensions.Remove(FileProtection.Suffix);
            var files = new List<FileRow>();
            var unreadable = 0;
            var known = await _store.FilesAsync(id);
            var search = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            var single = folder.IsFile ? known.SingleOrDefault() : null;
            var candidate = root;
            if (selected != null && (single?.Status != "deleted" || File.Exists(root) ||
                (await _store.AlertAsync(selected.Value.AlertId))?.FolderId != id))
                throw new InvalidOperationException("Tệp đã thay đổi trạng thái. Hãy quét lại.");
            if (folder.IsFile && !baseline && single != null && !File.Exists(root))
            {
                _renameHints.TryRemove(id, out var hint);
                candidate = selected?.Path ?? WindowsFileIdentity.Locate(single.Path, single.TrackingId)
                    ?? (single.PreviousPath != null && File.Exists(single.Path) ? single.Path : hint?.FullPath ?? root);
            }
            IEnumerable<string> paths = folder.IsFile ? [candidate] : Directory.EnumerateFiles(root, "*", search);
            foreach (var path in paths)
            {
                if (Path.GetFileName(path).StartsWith("~$") || Path.GetFileName(path).StartsWith(".fileguard-stage-", StringComparison.OrdinalIgnoreCase) || IsFileGuardDatabase(path) || ignoredExtensions.Contains(Path.GetExtension(path)))
                {
                    if (folder.IsFile) throw new InvalidOperationException("Tệp này thuộc danh sách bỏ qua. Hãy kiểm tra Cài đặt.");
                    continue;
                }
                try
                {
                    var file = await ReadFileAsync(path, folder.IsFile && !baseline);
                    if (selected != null && file.Hash != single!.BaselineHash)
                        throw new InvalidOperationException("Tệp đã chọn không khớp mã SHA-256 gốc. Chưa thay đổi đường dẫn.");
                    if (folder.IsFile && path != root && selected == null && single != null && single.PreviousPath == null &&
                        (single.TrackingId != null ? file.TrackingId != single.TrackingId : file.Hash != single.Hash)) continue;
                    files.Add(file);
                }
                catch (IOException error) when (folder.IsFile && !baseline && selected == null && error is FileNotFoundException or DirectoryNotFoundException)
                {
                    // Vẫn giữ đăng ký theo đường dẫn để phát hiện khi tệp được tạo lại.
                }
                catch (Exception error) when (!folder.IsFile && error is (IOException or UnauthorizedAccessException))
                {
                    // File bị khóa: giữ trạng thái đã biết, không coi là đã xóa, vẫn quét các file khác.
                    unreadable++;
                    var last = known.FirstOrDefault(f => f.Path == path && f.Status != "deleted");
                    if (last is not null) files.Add(new(path, last.Hash, last.Size, last.ModifiedAt, last.TrackingId));
                }
            }
            if (!baseline && !folder.IsFile)
            {
                // Only follow the exact missing file. Never enumerate a destination directory.
                var seen = files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var ids = files.Select(f => f.TrackingId).Where(key => key != null).ToHashSet();
                foreach (var last in known)
                {
                    var origin = last.PreviousPath ?? last.Path;
                    if (last.TrackingId == null || ids.Contains(last.TrackingId) || seen.Contains(origin)
                        || !Covers(folder, origin) || ignoredExtensions.Contains(Path.GetExtension(origin))) continue;
                    var destination = WindowsFileIdentity.Locate(last.Path, last.TrackingId);
                    if (destination == null || seen.Contains(destination) || Covers(folder, destination)
                        || IsFileGuardDatabase(destination) || ignoredExtensions.Contains(Path.GetExtension(destination))) continue;
                    var relocated = await ReadFileAsync(destination);
                    if (relocated.TrackingId != last.TrackingId) continue;
                    files.Add(relocated);
                    seen.Add(destination);
                }
            }
            var result = baseline
                ? await _store.ApplyBaselineAsync(id, root, files, folderAdded)
                : await _store.ApplyScanAsync(id, root, files, ignoredExtensions, scanKind, recursive, folder.IsFile);
            if (folder.IsFile && _watcherEnabled && !folder.IsPaused)
            {
                var activePath = files.FirstOrDefault()?.Path ?? root;
                if (!_watchers.TryGetValue(id, out var watcher) || Path.Combine(watcher.Path, watcher.Filter) != activePath)
                    TryStartWatcher(folder with { Path = activePath });
            }
            if (unreadable > 0) await _store.RecordScanFailureAsync(id, root, $"Không đọc được {unreadable} tập tin do đang bị khóa.");
            return result;
        }
        catch (Exception error)
        {
            try { await _store.RecordScanFailureAsync(id, root, FriendlyError(error)); } catch { }
            throw;
        }
        finally { _scanGate.Release(); }
    }

    private bool IsFileGuardDatabase(string filePath)
    {
        try
        {
            var relative = Path.GetRelativePath(_store.DataPath, filePath);
            return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private static string FriendlyError(Exception error) => error switch
    {
        DirectoryNotFoundException => "Thư mục không tồn tại hoặc đã bị ngắt kết nối.",
        UnauthorizedAccessException => "Không đủ quyền đọc một phần thư mục hoặc tập tin.",
        IOException => "Không thể đọc tập tin do đang bị khóa, ngắt kết nối hoặc lỗi ổ đĩa.",
        _ => error.Message
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var settings = await _store.SettingsAsync();
                if (settings.ScanIntervalMinutes <= 0) continue;
                if (DateTimeOffset.Now - _lastAutomaticScan < TimeSpan.FromMinutes(settings.ScanIntervalMinutes)) continue;
                _lastAutomaticScan = DateTimeOffset.Now;
                await ScanAllAsync("automatic_scan");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch { /* A later tick retries; individual scan failures are persisted by ScanAllAsync. */ }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var id in _watchers.Keys) Stop(id);
        await base.StopAsync(cancellationToken);
    }
}

public sealed record ScanBatchResult(int ScannedFolders, int FailedFolders, int NewAlerts, string ScannedAt, IReadOnlyList<string> Errors);

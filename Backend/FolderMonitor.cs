using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace FileGuard;

public sealed class FolderMonitor : BackgroundService
{
    private readonly FileGuardStore _store;
    private readonly ConcurrentDictionary<int, FileSystemWatcher> _watchers = new();
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _debounce = new();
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
        foreach (var folder in folders) if (!folder.IsPaused && _watcherEnabled) TryStartWatcher(folder.Id, folder.Path, folder.IncludeSubdirectories);
        if (settings.ScanOnStartup) await ScanAllAsync("startup_scan");
    }

    public async Task<ScanResult> AddFolderAsync(int id, string path, bool recursive, bool ignoreTemporary)
    {
        if (_watcherEnabled) TryStartWatcher(id, path, recursive);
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
            foreach (var folder in await _store.FoldersAsync()) if (!folder.IsPaused) TryStartWatcher(folder.Id, folder.Path, folder.IncludeSubdirectories);
    }

    public async Task SetPausedAsync(int id, bool paused)
    {
        if (!await _store.SetFolderPausedAsync(id, paused)) throw new InvalidOperationException("Thư mục không còn trong danh sách giám sát.");
        if (paused) { Stop(id); return; }
        var folder = await _store.FolderAsync(id);
        if (folder is null) return;
        if (_watcherEnabled) TryStartWatcher(id, folder.Path, folder.IncludeSubdirectories);
        await ScanAsync(id, folder.Path, false, folder.IncludeSubdirectories, "manual_scan", ignoreTemporary: folder.IgnoreTemporary);
    }

    public async Task AcknowledgeAlertAsync(long alertId)
    {
        var alert = await _store.AlertAsync(alertId);
        if (alert is null) throw new InvalidOperationException("Cảnh báo không còn hoạt động hoặc đã được xác nhận.");
        FileRow? current = null;
        if (File.Exists(alert.Path))
        {
            var info = new FileInfo(alert.Path);
            using var stream = new FileStream(alert.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream));
            info.Refresh();
            current = new(alert.Path, hash, info.Length, info.LastWriteTimeUtc.ToString("O"));
        }
        await _store.AcknowledgeAlertAsync(alertId, current?.Hash, current);
    }

    public async Task DismissAlertAsync(long alertId) => await _store.DismissAlertAsync(alertId);

    public void Stop(int id)
    {
        if (_watchers.TryRemove(id, out var watcher)) watcher.Dispose();
        if (_debounce.TryRemove(id, out var token)) token.Cancel();
    }

    private bool TryStartWatcher(int id, string path, bool recursive)
    {
        if (!Directory.Exists(path)) return false;
        try
        {
            Stop(id);
            var watcher = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = recursive,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 32 * 1024,
                EnableRaisingEvents = false
            };
            FileSystemEventHandler changed = (_, _) => QueueReconcile(id, path, recursive);
            RenamedEventHandler renamed = (_, _) => QueueReconcile(id, path, recursive);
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

    private async Task<ScanResult> ScanAsync(int id, string root, bool baseline, bool recursive, string scanKind, bool folderAdded = false, bool ignoreTemporary = true)
    {
        await _scanGate.WaitAsync();
        try
        {
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Thư mục không tồn tại hoặc đã bị ngắt kết nối.");
            var folder = await _store.FolderAsync(id);
            if (folder?.IsPaused == true && !folderAdded) throw new InvalidOperationException("Thư mục đang tạm dừng giám sát.");
            if (folder is not null) ignoreTemporary = folder.IgnoreTemporary;
            var ignoredExtensions = new HashSet<string>(_ignoredExtensions, StringComparer.OrdinalIgnoreCase);
            if (ignoreTemporary) ignoredExtensions.UnionWith(new[] { ".tmp", ".temp", ".bak", ".swp", ".part" });
            ignoredExtensions.UnionWith(new[] { ".suo", ".wsuo" }); // file trạng thái của Visual Studio
            var files = new List<FileRow>();
            var unreadable = 0;
            var known = await _store.FilesAsync(id);
            var search = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            foreach (var path in Directory.EnumerateFiles(root, "*", search))
            {
                if (Path.GetFileName(path).StartsWith("~$") || IsFileGuardDatabase(path) || ignoredExtensions.Contains(Path.GetExtension(path))) continue;
                try
                {
                var info = new FileInfo(path);
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1024 * 64, FileOptions.Asynchronous | FileOptions.SequentialScan);
                string hash;
                if (Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase))
                {
                    using var copy = new MemoryStream();
                    await stream.CopyToAsync(copy);
                    var bytes = copy.ToArray();
                    hash = Convert.ToHexString(SHA256.HashData(bytes));
                    WordDiff.Save(_store.DataPath, hash, bytes);
                }
                else hash = Convert.ToHexString(await SHA256.HashDataAsync(stream));
                info.Refresh();
                files.Add(new(path, hash, info.Length, info.LastWriteTimeUtc.ToString("O")));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // File bị khóa: giữ trạng thái đã biết, không coi là đã xóa, vẫn quét các file khác.
                    unreadable++;
                    var last = known.FirstOrDefault(f => f.Path == path && f.Status != "deleted");
                    if (last is not null) files.Add(new(path, last.Hash, last.Size, last.ModifiedAt));
                }
            }
            var result = baseline
                ? await _store.ApplyBaselineAsync(id, root, files, folderAdded)
                : await _store.ApplyScanAsync(id, root, files, ignoredExtensions, scanKind, recursive);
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

using System.Security.Cryptography;

namespace FileGuard;

public sealed partial class FolderMonitor
{
    // Called only after interactive confirmation in the Windows password dialog.
    // An unregistered file can only be unlocked, never locked.
    internal async Task<string> ChangeProtectionAsync(string path, int? folderId, string? expectedHash, char[] password)
    {
        await _scanGate.WaitAsync();
        try
        {
            path = Path.GetFullPath(path);
            var unlock = FileProtection.IsLocked(path);
            var destination = FileProtection.Destination(path);
            if (!OperatingSystem.IsWindows() || IsFileGuardDatabase(path) || !File.Exists(path)
                || Path.GetFileName(path).StartsWith("~$") || path.StartsWith(@"\\", StringComparison.Ordinal))
                throw new InvalidOperationException("Hãy chọn một tệp cục bộ đang có trên máy.");
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new InvalidOperationException($"Đã có tệp hoặc thư mục cùng tên. Không ghi đè {destination}");
            var known = await _store.FilesAsync();
            var affected = known.Where(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase)).ToArray();
            if ((!unlock || folderId.HasValue) && !affected.Any(f => f.FolderId == folderId && f.Hash == expectedHash))
                throw new InvalidOperationException("Tệp đã thay đổi. Hãy quét và chọn lại tệp.");
            if (affected.Any(f => f.PreviousPath != null || f.Status is "deleted" or "pending") ||
                known.Any(f => f.Path.Equals(destination, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(f.PreviousPath, destination, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Vui lòng xử lý cảnh báo đường dẫn trước khi khóa hoặc mở khóa.");
            if (!unlock && !affected.All(f => f.Hash == expectedHash))
                throw new InvalidOperationException("Hãy quét lại các vị trí đang theo dõi tệp này.");
            var directory = Path.GetDirectoryName(path)!;
            var stage = Path.Combine(directory, $".fileguard-stage-{Guid.NewGuid():N}.part");
            var rollback = Path.Combine(directory, $".fileguard-stage-{Guid.NewGuid():N}.part");
            var staged = false;
            try
            {
                string inputHash, outputHash;
                using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (WindowsFileIdentity.Key(source.SafeFileHandle) == null ||
                        !string.Equals(WindowsFileIdentity.FinalPath(source.SafeFileHandle), path, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Không thể xác minh đường dẫn duy nhất của tệp. Hãy dùng tệp thường trên ổ cục bộ.");
                    using (var temp = new FileStream(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                    {
                        staged = true;
                        (inputHash, outputHash) = FileProtection.Prepare(source, temp, unlock, password, expectedHash);
                    }
                    if (WindowsFileIdentity.FinalPath(source.SafeFileHandle) is not { } actual ||
                        !actual.Equals(path, StringComparison.OrdinalIgnoreCase)) throw new IOException("Đường dẫn đã thay đổi.");
                }
                // Reserve the destination without clobbering an existing file. ReplaceFile
                // carries over the original ACL and keeps a rollback copy until SQLite commits.
                File.Move(path, destination);
                try
                {
                    File.Replace(stage, destination, rollback);
                    staged = false;
                    using var old = File.OpenRead(rollback);
                    if (Convert.ToHexString(SHA256.HashData(old)) != inputHash)
                        throw new IOException("Tệp đã thay đổi khi đang xử lý.");
                    using var verified = File.OpenRead(destination);
                    if (Convert.ToHexString(SHA256.HashData(verified)) != outputHash)
                        throw new IOException("Không thể kiểm tra tệp đã ghi.");
                    var row = new FileRow(destination, outputHash, verified.Length,
                        File.GetLastWriteTimeUtc(destination).ToString("O"), WindowsFileIdentity.Key(verified.SafeFileHandle));
                    await _store.RecordProtectionAsync(affected, row, inputHash, unlock, password);
                }
                catch
                {
                    if (File.Exists(rollback))
                    {
                        File.Move(rollback, path);
                        if (!staged) File.Delete(destination);
                    }
                    else if (File.Exists(destination)) File.Move(destination, path);
                    throw;
                }
                try
                {
                    File.Delete(rollback);
                    if (!unlock && Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var hash in affected.Select(f => f.BaselineHash).Append(inputHash).Distinct())
                            if (_store.SnapshotPath(hash) is { } snapshot && File.Exists(snapshot)) File.Delete(snapshot);
                    }
                    if (unlock && affected.Length != 0 && Path.GetExtension(destination).Equals(".docx", StringComparison.OrdinalIgnoreCase))
                        await ReadFileAsync(destination);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException($"Đã tạo {destination} nhưng chưa hoàn tất xử lý tệp tạm hoặc bộ nhớ đệm. Có thể còn dữ liệu chưa mã hóa. {error.Message}");
                }
                finally
                {
                    foreach (var file in affected)
                    {
                        if (_watcherEnabled && await _store.FolderAsync(file.FolderId) is { IsFile: true, IsPaused: false } folder)
                            TryStartWatcher(folder);
                    }
                }
                return destination;
            }
            finally { if (staged) File.Delete(stage); }
        }
        finally { _scanGate.Release(); }
    }
}

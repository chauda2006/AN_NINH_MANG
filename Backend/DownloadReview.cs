using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FileGuard;

internal sealed record DownloadMatch(string Id, int FolderId, string Original, string Download, long Size, DateTime Modified);
internal sealed record DownloadRequest(string Id, string? OriginalHash = null, string? DownloadHash = null);
internal sealed record DownloadComparison(string OriginalHash, string DownloadHash, long OriginalSize,
    DateTime OriginalModified, List<DocChange>? Changes);

public sealed partial class FolderMonitor
{
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex NumberedCopy = new(@" ?\([1-9][0-9]*\)$", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Incomplete = new(PathComparer)
        { ".crdownload", ".download", ".partial", ".part", ".tmp", ".temp", ".fguard" };

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token,
        [MarshalAs(UnmanagedType.LPWStr)] out string path);

    private static string DownloadsFolder()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        if (OperatingSystem.IsWindows() && SHGetKnownFolderPath(in id, 0, IntPtr.Zero, out var path) == 0)
            return path;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    internal string DownloadDirectory { get; set; } = DownloadsFolder();

    private static string DownloadId(FileDto original, FileInfo file)
    {
        // Ignore one version only. A new download reusing its path must appear again.
        var key = $"{original.Path}\0{file.FullName}\0{file.CreationTimeUtc.Ticks}\0{file.LastWriteTimeUtc.Ticks}\0{file.Length}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    internal async Task<List<DownloadMatch>> FindDownloadsAsync()
    {
        var active = (await _store.FoldersAsync()).Where(f => !f.IsPaused).ToDictionary(f => f.Id);
        if (active.Count == 0) return [];
        var files = (await _store.FilesAsync())
            .Where(f => active.ContainsKey(f.FolderId) && f.BaselineHash != null &&
                f.Status is "intact" or "modified" or "empty" && f.PreviousPath == null &&
                !Incomplete.Contains(Path.GetExtension(f.Path)) && !f.Path.StartsWith(@"\\", StringComparison.Ordinal))
            .OrderBy(f => active[f.FolderId].AddedAt, StringComparer.Ordinal)
            .DistinctBy(f => f.Path, PathComparer).ToList();
        if (files.Count == 0) return [];
        var byName = files.ToLookup(f => Path.GetFileName(f.Path), PathComparer);
        var dismissed = await _store.DismissedDownloadsAsync();
        var found = new List<DownloadMatch>();
        var dirs = files.Select(f => Path.GetDirectoryName(f.Path)!).Append(DownloadDirectory).Distinct(PathComparer);
        foreach (var dir in dirs)
        {
            if (dir.StartsWith(@"\\", StringComparison.Ordinal) || IsFileGuardDatabase(dir)) continue;
            try
            {
                var downloads = PathComparer.Equals(dir, DownloadDirectory);
                // Outside Downloads only numbered siblings can be matches.
                foreach (var candidate in new DirectoryInfo(dir).EnumerateFiles(downloads ? "*" : "*(*)*"))
                {
                    if (candidate.Name.StartsWith("~$") || candidate.Length == 0 ||
                        (candidate.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.Offline)) != 0 ||
                        Incomplete.Contains(candidate.Extension)) continue;
                    var stem = Path.GetFileNameWithoutExtension(candidate.Name);
                    var plain = NumberedCopy.Replace(stem, "") + candidate.Extension;
                    if (!downloads && plain == candidate.Name) continue;
                    var matches = byName[plain];
                    if (downloads && plain != candidate.Name) matches = matches.Concat(byName[candidate.Name]);
                    foreach (var original in matches)
                    {
                        if (PathComparer.Equals(candidate.FullName, original.Path) ||
                            (!downloads && !PathComparer.Equals(Path.GetDirectoryName(original.Path), dir))) continue;
                        var folder = active[original.FolderId];
                        if (DateTimeOffset.TryParse(folder.AddedAt, out var start) &&
                            candidate.CreationTimeUtc < start.UtcDateTime && candidate.LastWriteTimeUtc < start.UtcDateTime) continue;
                        var id = DownloadId(original, candidate);
                        if (dismissed.Contains(id) || !File.Exists(original.Path) || IsFileGuardDatabase(candidate.FullName)) continue;
                        try
                        {
                            // An unfinished download normally still has a writer.
                            using var input = OpenReviewFile(candidate.FullName);
                            found.Add(new(id, original.FolderId, original.Path, candidate.FullName, candidate.Length, candidate.LastWriteTimeUtc));
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Retry offline directories next poll. */ }
        }
        return found.OrderByDescending(d => d.Modified).ThenBy(d => d.Original, PathComparer).ToList();
    }

    private static FileStream OpenReviewFile(string path, bool replacing = false)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            replacing ? FileShare.Read | FileShare.Delete : FileShare.Read);
        if (OperatingSystem.IsWindows() && WindowsFileIdentity.Key(stream.SafeFileHandle) != null &&
            PathComparer.Equals(WindowsFileIdentity.FinalPath(stream.SafeFileHandle), path)) return stream;
        stream.Dispose();
        throw new IOException("Không thể xác minh tệp cục bộ.");
    }

    private static InvalidOperationException StaleDownload() =>
        new("Tệp đã thay đổi hoặc không còn được giám sát. Hãy đóng cửa sổ này và so sánh lại.");

    // Never accept an arbitrary filesystem path from the client.
    private async Task<DownloadMatch> ResolveDownloadAsync(string id) =>
        (await FindDownloadsAsync()).FirstOrDefault(item => item.Id == id) ?? throw StaleDownload();

    internal async Task IgnoreDownloadAsync(string id) =>
        await _store.DismissDownloadAsync(await ResolveDownloadAsync(id));

    private static async Task<string> ReviewHashAsync(Stream stream) =>
        Convert.ToHexString(await SHA256.HashDataAsync(stream));

    internal async Task<DownloadComparison> CompareDownloadAsync(string id)
    {
        var match = await ResolveDownloadAsync(id);
        using var original = OpenReviewFile(match.Original);
        using var download = OpenReviewFile(match.Download);
        var before = await ReviewHashAsync(original);
        var after = await ReviewHashAsync(download);
        List<DocChange>? changes = null;
        if (before != after && match.Original.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
            && WordDiff.Read(original) is { } a && WordDiff.Read(download) is { } b)
            changes = WordDiff.Compare(a, b);
        return new(before, after, original.Length, File.GetLastWriteTimeUtc(match.Original), changes);
    }

    internal async Task ReplaceDownloadAsync(DownloadRequest request)
    {
        DownloadMatch match;
        await _scanGate.WaitAsync();
        try
        {
            match = await ResolveDownloadAsync(request.Id);
            using var original = OpenReviewFile(match.Original, replacing: true);
            using var download = OpenReviewFile(match.Download);
            if (request.OriginalHash == request.DownloadHash ||
                await ReviewHashAsync(original) != request.OriginalHash ||
                await ReviewHashAsync(download) != request.DownloadHash) throw StaleDownload();

            var directory = Path.GetDirectoryName(match.Original)!;
            var stage = Path.Combine(directory, $".fileguard-stage-{Guid.NewGuid():N}.part");
            var backup = Path.Combine(directory, $".fileguard-stage-{Guid.NewGuid():N}.part");
            // Keep the downloaded file (including Windows stream metadata) in place.
            File.Copy(match.Download, stage);
            try
            {
                using (var check = OpenReviewFile(stage))
                    if (await ReviewHashAsync(check) != request.DownloadHash) throw StaleDownload();
                if (await _store.FolderAsync(match.FolderId) is not { IsPaused: false } ||
                    !PathComparer.Equals(WindowsFileIdentity.FinalPath(original.SafeFileHandle), match.Original))
                    throw StaleDownload();
                File.Replace(stage, match.Original, backup);
                try
                {
                    using var previous = OpenReviewFile(backup);
                    using var updated = OpenReviewFile(match.Original);
                    if (await ReviewHashAsync(previous) != request.OriginalHash ||
                        await ReviewHashAsync(updated) != request.DownloadHash) throw StaleDownload();
                }
                catch
                {
                    File.Replace(backup, match.Original, null);
                    throw;
                }
                try { File.Delete(backup); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException($"Đã thay tệp. Không xóa được bản tạm chứa nội dung cũ tại {backup}. Hãy quét lại.", error);
                }
                try { await _store.DismissDownloadAsync(match); }
                catch (Microsoft.Data.Sqlite.SqliteException error)
                {
                    throw new InvalidOperationException("Đã thay tệp nhưng chưa ghi nhận được thao tác. Hãy quét lại.", error);
                }
            }
            finally { if (File.Exists(stage)) File.Delete(stage); }
        }
        finally { _scanGate.Release(); }
        // Regular scans preserve the previous SHA-256 baseline and generate a modification alert.
        try { await ScanFolderAsync(match.FolderId, match.Original); }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Đã thay tệp, nhưng chưa quét lại được. Hãy chọn Quét toàn bộ.", ex);
        }
    }
}

namespace FileGuard;

public sealed record AddFolderRequest(string Path, bool? IncludeSubdirectories = null, bool IgnoreTemporary = true, bool IsFile = false);
public sealed record PauseFolderRequest(bool Paused);
public sealed record LocateFileRequest(string Path);
public sealed record FolderDto(int Id, string Path, string AddedAt, int FileCount, string? LastScannedAt, bool IncludeSubdirectories, bool IgnoreTemporary, bool IsPaused, string? ScanError, bool IsFile);
public sealed record FileRow(string Path, string Hash, long Size, string ModifiedAt, string? TrackingId = null);
public sealed record FileDto(int FolderId, string FolderPath, string Path, string Hash, string? BaselineHash, long Size, string ModifiedAt, string Status, string LastCheckedAt,
    string? PreviousPath, [property: System.Text.Json.Serialization.JsonIgnore] string? TrackingId)
{
    public bool IsLocked => FileProtection.IsLocked(Path);
}
public sealed record EventDto(long Id, int FolderId, string Path, string Kind, string OccurredAt, string Detail, string FolderPath);
public sealed record AlertDto(long Id, int FolderId, string FolderPath, string Path, string Kind, string OccurredAt, string Detail, string? OldHash, string? CurrentHash, string Severity, string? PreviousPath);
public sealed record SettingsDto(int ScanIntervalMinutes, bool IncludeSubdirectories, bool ScanOnStartup, bool RealTimeMonitoring, string IgnoredExtensions);
public sealed record SaveSettingsRequest(int ScanIntervalMinutes, bool IncludeSubdirectories, bool ScanOnStartup, bool RealTimeMonitoring, string IgnoredExtensions);
public sealed record ScanResult(int FileCount, int NewAlerts, string ScannedAt);
public sealed record FolderDialogResult(string? Path, bool Cancelled);

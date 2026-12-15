using System.Security.Cryptography;

namespace FileGuard;

internal sealed record CompareHashRequest(int FolderId, string Path, string? ExpectedHash);
internal sealed record HashComparison(string CurrentHash, string ExpectedHash, string? OtherPath, bool? MatchesBaseline)
{
    public bool Matches => CurrentHash == ExpectedHash;

    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);

    internal static async Task<HashComparison> CheckAsync(FileDto file, string? expected, string? otherPath,
        CancellationToken cancellation = default)
    {
        if (otherPath == null)
        {
            expected = expected?.Trim().ToUpperInvariant();
            if (expected is not { Length: 64 } || !expected.All(char.IsAsciiHexDigit))
                throw new ArgumentException("Mã SHA-256 phải có đúng 64 ký tự gồm 0–9 và A–F.");
        }
        // Always hash the bytes on disk, even if no monitoring scan has run since the file changed.
        await using var current = Open(file.Path);
        if (otherPath != null)
        {
            await using var other = Open(otherPath);
            if (string.Equals(file.Path, otherPath, StringComparison.OrdinalIgnoreCase) ||
                (WindowsFileIdentity.FinalPath(current.SafeFileHandle) is { } path &&
                 string.Equals(path, WindowsFileIdentity.FinalPath(other.SafeFileHandle), StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Bạn vừa chọn chính tệp đang giám sát. Hãy chọn bản đã nhận.");
            expected = Convert.ToHexString(await SHA256.HashDataAsync(other, cancellation));
        }
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(current, cancellation));
        return new(hash, expected!, otherPath, file.BaselineHash == null ? null : file.BaselineHash == hash);
    }
}

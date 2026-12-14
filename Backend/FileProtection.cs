using System.Security.Cryptography;

namespace FileGuard;

// One authenticated envelope per document. Version 1 fixes all algorithm parameters.
internal static class FileProtection
{
    private static ReadOnlySpan<byte> Magic => "FGUARD01"u8;
    private const int SaltSize = 16, NonceSize = 12, TagSize = 16, Iterations = 600_000;
    private const int Header = 8 + SaltSize + NonceSize, Overhead = Header + TagSize;
    public const int MaxBytes = 128 * 1024 * 1024;
    public const string Suffix = ".fguard";

    public static bool IsLocked(string path) => path.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase);

    private static AesGcm Cipher(ReadOnlySpan<char> password, ReadOnlySpan<byte> header)
    {
        Span<byte> key = stackalloc byte[32];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(password, header.Slice(8, SaltSize), key, Iterations, HashAlgorithmName.SHA256);
            return new AesGcm(key, TagSize);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static byte[] Encrypt(ReadOnlySpan<byte> clear, ReadOnlySpan<char> password, bool snapshot = false)
    {
        var output = new byte[Overhead + clear.Length];
        var header = output.AsSpan(0, Header);
        (snapshot ? "FGTEXT01"u8 : Magic).CopyTo(header);
        RandomNumberGenerator.Fill(header[8..]);
        using var cipher = Cipher(password, header);
        cipher.Encrypt(header[^NonceSize..], clear, output.AsSpan(Overhead), output.AsSpan(Header, TagSize), header);
        return output;
    }

    private static byte[] Decrypt(ReadOnlySpan<byte> input, ReadOnlySpan<char> password, bool snapshot = false)
    {
        if (input.Length < Overhead || !input.StartsWith(snapshot ? "FGTEXT01"u8 : Magic))
            throw new InvalidDataException("Đây không phải tệp FileGuard hợp lệ hoặc tiêu đề đã bị hỏng.");
        var header = input[..Header];
        var clear = new byte[input.Length - Overhead];
        using var cipher = Cipher(password, header);
        cipher.Decrypt(header[^NonceSize..], input[Overhead..], input.Slice(Header, TagSize), clear, header);
        return clear;
    }

    internal static byte[] ProtectBaseline(byte[] text, char[] password) => Encrypt(text, password, snapshot: true);
    internal static byte[] ReadBaseline(byte[] text, char[] password) => Decrypt(text, password, snapshot: true);

    public static string Destination(string path)
    {
        if (!IsLocked(path)) return path + Suffix;
        var target = path[..^Suffix.Length];
        var name = Path.GetFileName(target);
        if (string.IsNullOrWhiteSpace(name) || name.EndsWith('.') || name.EndsWith(' ') || IsLocked(target))
            throw new InvalidDataException("Tên tệp không hợp lệ. Hãy đổi thành tên gốc kèm đuôi .fguard.");
        return target;
    }

    // The caller owns the temporary file. No source file is changed during verification.
    public static (string InputHash, string OutputHash) Prepare(FileStream source, FileStream stage,
        bool unlock, ReadOnlySpan<char> password, string? expectedHash)
    {
        if (password.Length is < 12 or > 128 || password.IsWhiteSpace())
            throw new InvalidOperationException("Mật khẩu tệp cần từ 12 đến 128 ký tự.");
        if (source.Length > MaxBytes + (unlock ? Overhead : 0))
            throw new InvalidOperationException("Phiên bản này hỗ trợ tệp tối đa 128 MiB.");
        var input = new byte[(int)source.Length];
        byte[]? output = null;
        try
        {
            source.ReadExactly(input);
            var inputHash = Convert.ToHexString(SHA256.HashData(input));
            if (expectedHash != null && inputHash != expectedHash)
                throw new InvalidOperationException("Tệp vừa thay đổi. Hãy quét lại rồi thử lại.");
            if (!unlock && input.AsSpan().StartsWith(Magic))
                throw new InvalidDataException("Tệp đã được khóa. Hãy khôi phục đuôi .fguard để mở khóa.");
            output = unlock ? Decrypt(input, password) : Encrypt(input, password);
            var outputHash = Convert.ToHexString(SHA256.HashData(output));
            stage.Write(output);
            stage.Flush(flushToDisk: true);
            stage.Position = 0;
            stage.ReadExactly(output);
            if (stage.Length != output.Length || Convert.ToHexString(SHA256.HashData(output)) != outputHash)
                throw new IOException("Tệp ghi ra không khớp. Tệp gốc được giữ nguyên.");
            if (!unlock)
            {
                var check = Decrypt(output, password);
                try
                {
                    if (!CryptographicOperations.FixedTimeEquals(input, check))
                        throw new CryptographicException("Không thể xác minh bản mã.");
                }
                finally { CryptographicOperations.ZeroMemory(check); }
            }
            return (inputHash, outputHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(input);
            if (output != null) CryptographicOperations.ZeroMemory(output);
        }
    }
}

using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FileGuard;

// Query metadata only. No permanent handle that could interfere with Office saves.
internal static class WindowsFileIdentity
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Information
    {
        public uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Descriptor
    {
        public uint Size, Type;
        public ulong Id, Reserved;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Information info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    private static extern SafeFileHandle OpenFileById(SafeFileHandle volumeHint, ref Descriptor descriptor,
        uint access, FileShare share, IntPtr security, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder buffer, uint length, uint flags);

    public static string? Key(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows() || !GetFileInformationByHandle(handle, out var info)
            || info.Links != 1 || (info.IndexHigh | info.IndexLow) == 0) return null;
        // Include creation time to guard against reuse of a deleted file's ID.
        return $"{info.Volume:X8}:{info.IndexHigh:X8}{info.IndexLow:X8}:{info.CreatedHigh:X8}{info.CreatedLow:X8}";
    }

    public static string? FinalPath(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var buffer = new StringBuilder(512);
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length >= buffer.Capacity && length <= 32768)
        {
            buffer.EnsureCapacity((int)length + 1);
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        }
        if (length == 0 || length >= buffer.Capacity) return null;
        var path = buffer.ToString();
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + path[8..];
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    public static string? Locate(string oldPath, string? key)
    {
        if (!OperatingSystem.IsWindows() || key is null || key.Split(':') is not [_, var index, _]
            || !ulong.TryParse(index, System.Globalization.NumberStyles.HexNumber, null, out var id)) return null;
        var root = Path.GetPathRoot(oldPath);
        if (root == null || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        using var hint = CreateFileW(root, 0, share, IntPtr.Zero, FileMode.Open, 0x02000000, IntPtr.Zero);
        if (hint.IsInvalid) return null;
        var descriptor = new Descriptor { Size = (uint)Marshal.SizeOf<Descriptor>(), Id = id };
        using var handle = OpenFileById(hint, ref descriptor, 0, share, IntPtr.Zero, 0);
        if (handle.IsInvalid || Key(handle) != key) return null;
        var path = FinalPath(handle);
        if (path == null || !Path.IsPathFullyQualified(path) ||
            path.Contains(@"\$RECYCLE.BIN\", StringComparison.OrdinalIgnoreCase)) return null;
        return File.Exists(path) ? path : null;
    }
}

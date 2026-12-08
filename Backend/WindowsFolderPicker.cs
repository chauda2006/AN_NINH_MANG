using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace FileGuard;

public static class WindowsFolderPicker
{
    private const uint BrowseForDirectories = 0x0001;
    private const uint NewDialogStyle = 0x0040;
    private const uint EditBox = 0x0010;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BrowseInfo
    {
        public IntPtr Owner;
        public IntPtr Root;
        public IntPtr DisplayName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Title;
        public uint Flags;
        public IntPtr Callback;
        public IntPtr Parameter;
        public int Image;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHBrowseForFolder(ref BrowseInfo browseInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHGetPathFromIDList(IntPtr itemIdList, StringBuilder path);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr memory);

    public static Task<FolderDialogResult> OpenAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows()) return Task.FromResult(new FolderDialogResult(null, true));
        var completion = new TaskCompletionSource<FolderDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            IntPtr displayName = IntPtr.Zero;
            IntPtr itemId = IntPtr.Zero;
            try
            {
                displayName = Marshal.AllocHGlobal(1024);
                var info = new BrowseInfo
                {
                    Owner = IntPtr.Zero,
                    Root = IntPtr.Zero,
                    DisplayName = displayName,
                    Title = "Chọn thư mục cần giám sát bằng FileGuard",
                    Flags = BrowseForDirectories | NewDialogStyle | EditBox,
                    Callback = IntPtr.Zero,
                    Parameter = IntPtr.Zero,
                    Image = 0
                };
                itemId = SHBrowseForFolder(ref info);
                if (itemId == IntPtr.Zero)
                {
                    completion.TrySetResult(new(null, true));
                    return;
                }
                var path = new StringBuilder(32768);
                completion.TrySetResult(SHGetPathFromIDList(itemId, path)
                    ? new(path.ToString(), false)
                    : new(null, true));
            }
            catch (Exception error) { completion.TrySetException(error); }
            finally
            {
                if (itemId != IntPtr.Zero) CoTaskMemFree(itemId);
                if (displayName != IntPtr.Zero) Marshal.FreeHGlobal(displayName);
            }
        }) { IsBackground = true, Name = "FileGuard Windows folder picker" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(cancellationToken);
    }

    public static bool IsLocalRequest(IPAddress? address) => address is not null && IPAddress.IsLoopback(address);
}

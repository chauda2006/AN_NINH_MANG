using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace FileGuard.Desktop;

internal static class ExplorerAssociation
{
    private const string ProgId = "FileGuard.EncryptedFile";
    private const string Classes = @"Software\Classes\";

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    // Register only our private extension for this Windows user. Explorer's
    // explicit "Open with" choice takes precedence and is never edited.
    internal static void Register()
    {
        var exe = Environment.ProcessPath;
        if (exe == null || !Path.GetFileName(exe).Equals("FileGuard.exe", StringComparison.OrdinalIgnoreCase)
            || File.Exists(Path.ChangeExtension(exe, ".dll")) || exe.StartsWith(@"\\", StringComparison.Ordinal))
            return;

        try
        {
            const string extension = FileProtection.Suffix;
            using var existing = Registry.ClassesRoot.OpenSubKey(extension);
            var handler = existing?.GetValue(null) as string;
            var changed = false;
            void Set(string key, string name, string value)
            {
                using var current = Registry.CurrentUser.OpenSubKey(Classes + key);
                if (current?.GetValue(name) as string == value) return;
                using var writable = Registry.CurrentUser.CreateSubKey(Classes + key);
                writable.SetValue(name, value, RegistryValueKind.String);
                changed = true;
            }

            Set(ProgId, "", "Tệp FileGuard đã mã hóa");
            Set(ProgId + @"\DefaultIcon", "", $"\"{exe}\",0");
            Set(ProgId + @"\shell\open\command", "", $"\"{exe}\" \"%1\"");
            Set(extension + @"\OpenWithProgids", ProgId, "");
            if (string.IsNullOrEmpty(handler)) Set(extension, "", ProgId);

            const int associationsChanged = 0x08000000;
            if (changed) SHChangeNotify(associationsChanged, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Managed PCs can disallow changes. The in-app picker still works.
            System.Diagnostics.Trace.TraceWarning(error.Message);
        }
    }
}

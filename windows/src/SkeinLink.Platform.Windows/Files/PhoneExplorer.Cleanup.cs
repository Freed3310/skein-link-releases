using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Windows.Storage.Provider;

namespace SkeinLink.Platform.Windows.Files;

public sealed unsafe partial class PhoneExplorer
{
    private const uint IoReparseTagMountPoint = 0xA0000003;
    private const uint IoReparseTagSymlink = 0xA000000C;

    public static string BuildSyncRootId(string dataDirectory)
    {
        using var user = WindowsIdentity.GetCurrent();
        return $"SkeinLink!{user.User}!{Path.GetFileName(dataDirectory)}";
    }

    public static void UnregisterStaleSyncRoot(string dataDirectory)
    {
        try
        {
            StorageProviderSyncRootManager.Unregister(BuildSyncRootId(dataDirectory));
        }
        catch (Exception ex)
        {
            if (ex.HResult != unchecked((int)0x80070490))
                System.Diagnostics.Trace.TraceWarning("UnregisterStaleSyncRoot: {0:X}", ex.HResult);
        }
    }

    public static (bool RemovedRoot, int RetainedCount, string? Reason) CleanOldExplorerRoot(string rootPath)
    {
        if (!Directory.Exists(rootPath)) return (false, 0, null);
        if (IsSymlinkOrJunction(rootPath))
            return (false, 1, $"skipped_symlink_root:{Path.GetFileName(rootPath)}");

        int retained = 0;
        string? firstReason = null;
        CleanOldTreeBottomUp(rootPath, ref retained, ref firstReason);

        if (retained > 0)
            return (false, retained, firstReason);

        try
        {
            if (Directory.EnumerateFileSystemEntries(rootPath).Any())
                return (false, 1, $"non_empty_root:{Path.GetFileName(rootPath)}");
            Directory.Delete(rootPath, recursive: false);
            return (true, 0, null);
        }
        catch (Exception ex)
        {
            return (false, 1, $"root_delete_failed:{Path.GetFileName(rootPath)}:{ex.HResult:X}");
        }
    }

    private static void CleanOldTreeBottomUp(string directory, ref int retained, ref string? firstReason)
    {
        IEnumerable<string> children;
        try { children = Directory.EnumerateFileSystemEntries(directory).ToList(); }
        catch (Exception ex)
        {
            retained++;
            firstReason ??= $"enum_failed:{Path.GetFileName(directory)}:{ex.HResult:X}";
            return;
        }

        foreach (var entry in children)
        {
            if (IsSymlinkOrJunction(entry))
            {
                retained++;
                firstReason ??= $"skipped_link:{Path.GetFileName(entry)}";
                continue;
            }

            if (Directory.Exists(entry))
            {
                CleanOldTreeBottomUp(entry, ref retained, ref firstReason);
                if (!TryRemoveEmptyOrInSyncDir(entry))
                {
                    retained++;
                    firstReason ??= $"retained_dir:{Path.GetFileName(entry)}";
                }
            }
            else if (File.Exists(entry))
            {
                if (!TryRemoveAnyInSyncPlaceholder(entry))
                {
                    retained++;
                    firstReason ??= $"retained_user_or_dirty_file:{Path.GetFileName(entry)}";
                }
            }
        }
    }

    private static bool TryRemoveAnyInSyncPlaceholder(string path)
    {
        using var handle = CreateFileW(path, 0x10080, 0, 0, 3, 0x02200000, 0);
        if (handle.IsInvalid) return false;
        var info = new BasicInfo();
        if (CfGetPlaceholderInfo(handle, 0, &info, sizeof(BasicInfo), out _) != 0)
            return false;
        if (info.InSync != 1 || info.Pin == 1 || info.Length != sizeof(int))
            return false;
        int flags = 0x11; // FILE_DISPOSITION_DELETE | FILE_DISPOSITION_IGNORE_READONLY_ATTRIBUTE
        return SetFileInformationByHandle(handle, 21, &flags, sizeof(int));
    }

    private static bool TryRemoveEmptyOrInSyncDir(string path)
    {
        try
        {
            if (Directory.EnumerateFileSystemEntries(path).Any()) return false;
            Directory.Delete(path, recursive: false);
            return true;
        }
        catch
        {
            return TryRemoveAnyInSyncPlaceholder(path);
        }
    }

    private static bool IsSymlinkOrJunction(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) == 0) return false;
            var find = FindFirstFileW(path.TrimEnd('\\'), out var data);
            if (find == new nint(-1)) return true; // Fail closed.
            try
            {
                return data.Reserved0 is IoReparseTagSymlink or IoReparseTagMountPoint;
            }
            finally
            {
                FindClose(find);
            }
        }
        catch
        {
            return true; // Fail closed on access errors.
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Win32FindData
    {
        public uint FileAttributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint FileSizeHigh, FileSizeLow, Reserved0, Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string FileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string AlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindFirstFileW(string fileName, out Win32FindData data);
    [DllImport("kernel32.dll")]
    private static extern bool FindClose(nint handle);
}

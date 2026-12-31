using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SkeinLink.Platform.Windows.Files;

public static class WindowsShellFileActions
{
    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);

    public static string GetDefaultDownloadsDirectory()
    {
        try
        {
            if (SHGetKnownFolderPath(DownloadsFolderId, 0, IntPtr.Zero, out var ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    var path = Marshal.PtrToStringUni(ptr);
                    if (!string.IsNullOrWhiteSpace(path)) return path;
                }
                finally
                {
                    Marshal.FreeCoTaskMem(ptr);
                }
            }
        }
        catch { }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    public static string GetDefaultPicturesSkeinLinkDirectory()
    {
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrWhiteSpace(pictures))
        {
            pictures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures");
        }
        return Path.Combine(pictures, "Skein Link");
    }

    public static string ResolveReceiveDirectory(string? selectedDirectory, bool createSkeinLinkSubfolder)
    {
        string baseDir = !string.IsNullOrWhiteSpace(selectedDirectory) && Directory.Exists(selectedDirectory)
            ? selectedDirectory
            : GetDefaultDownloadsDirectory();

        if (!createSkeinLinkSubfolder ||
            string.Equals(Path.GetFileName(baseDir.TrimEnd('\\', '/')), "Skein Link", StringComparison.OrdinalIgnoreCase))
            return baseDir;
        string target = Path.Combine(baseDir, "Skein Link");
        Directory.CreateDirectory(target);
        return target;
    }

    public static void OpenFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Win32Exception)
        {
            RevealInExplorer(path);
        }
        catch { }
    }

    public static void RevealInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{path}\"",
                    UseShellExecute = true
                });
            }
            else
            {
                string? parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{parent}\"",
                        UseShellExecute = true
                    });
                }
            }
        }
        catch { }
    }
}

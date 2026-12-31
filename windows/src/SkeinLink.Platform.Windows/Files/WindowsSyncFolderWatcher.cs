using SkeinLink.Core.Files;

namespace SkeinLink.Platform.Windows.Files;

public sealed class WindowsSyncFolderWatcher : ISyncFolderWatcher
{
    private readonly FileSystemWatcher _watcher;
    private readonly string _trashPrefix;

    public event Action<bool>? Changed;

    public WindowsSyncFolderWatcher(string directory)
    {
        _trashPrefix = Path.GetFullPath(Path.Combine(directory, SyncFolderConstants.TrashFolderName))
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        _watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                           NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024,
            EnableRaisingEvents = true
        };
        _watcher.Created += OnFsEvent;
        _watcher.Changed += OnFsEvent;
        _watcher.Deleted += OnFsEvent;
        _watcher.Renamed += OnRenamed;
        _watcher.Error += OnError;
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e)
    {
        if (ShouldIgnore(e.FullPath)) return;
        Changed?.Invoke(false);
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        if (ShouldIgnore(e.FullPath) && ShouldIgnore(e.OldFullPath)) return;
        Changed?.Invoke(false);
    }

    private void OnError(object sender, ErrorEventArgs e)
    {
        Changed?.Invoke(true);
    }

    private bool ShouldIgnore(string fullPath)
    {
        try
        {
            string normalized = Path.GetFullPath(fullPath);
            if (normalized.StartsWith(_trashPrefix, StringComparison.OrdinalIgnoreCase)) return true;
            if (normalized.EndsWith(".skeintmp", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _watcher.EnableRaisingEvents = false;
        _watcher.Created -= OnFsEvent;
        _watcher.Changed -= OnFsEvent;
        _watcher.Deleted -= OnFsEvent;
        _watcher.Renamed -= OnRenamed;
        _watcher.Error -= OnError;
        _watcher.Dispose();
    }
}

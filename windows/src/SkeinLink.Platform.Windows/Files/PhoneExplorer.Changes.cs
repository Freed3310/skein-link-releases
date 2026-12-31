using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Platform.Windows.Files;

public sealed partial class PhoneExplorer
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly ConcurrentDictionary<string, string> _populated = new(Paths);
    private sealed record Change(long Time, string? Original, int Key, bool Deleted);
    private readonly ConcurrentDictionary<string, Change> _created = new(Paths);
    private Func<Message.StorageMutationRequest, CancellationToken, Task>? _mutate;
    private Func<string, FileStream, string, CancellationToken, Task>? _stage;
    private FileSystemWatcher? _watcher;
    private volatile bool _lostEvents;
    private Task _worker = Task.CompletedTask;

    private volatile bool _offline;

    public void SetOffline(bool offline)
    {
        _offline = offline;
        if (!offline) return;
        _created.Clear();
        foreach (var item in _releaseAt)
            _releaseAt.TryUpdate(item.Key, Environment.TickCount64, item.Value);
    }

    public async Task VerifyResumeAsync(string entryId, CancellationToken ct)
    {
        var node = _nodes.Values.Single(n => n.Entry.EntryId == entryId);
        var chain = new Stack<StorageEntry>();
        while (true)
        {
            chain.Push(node.Entry);
            var parent = Path.GetDirectoryName(node.Path)!;
            if (Paths.Equals(parent, Folder)) break;
            if (!_nodes.TryGetValue(FindKey(parent), out node)) throw new IOException("Missing parent");
        }
        string directory = "";
        foreach (var expected in chain)
        {
            VerifyCurrent(await ListAsync(directory, ct), expected);
            directory = expected.EntryId;
        }
    }

    private void Watch(Func<string, FileStream, CancellationToken, Task> upload, Action<string?>? status)
    {
        _watcher = new FileSystemWatcher(Folder)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024
        };
        _watcher.Created += QueueFile;
        _watcher.Renamed += QueueFile;
        _watcher.Changed += QueueFile;
        _watcher.Deleted += QueueFile;
        _watcher.Error += (_, _) =>
        {
            _lostEvents = true;
            status?.Invoke("writeError");
        };
        _watcher.EnableRaisingEvents = true;
        _worker = Task.Run(() => MonitorAsync(upload, status, _stop.Token));
    }

    private void QueueFile(object sender, FileSystemEventArgs change)
    {
        if (_offline) return;
        var path = change.FullPath;
        var old = (change as RenamedEventArgs)?.OldFullPath;
        var deleted = change.ChangeType == WatcherChangeTypes.Deleted;
        if (old != null && _created.TryRemove(old, out var previous)) old = previous.Original ?? old;
        int moved = change.ChangeType == WatcherChangeTypes.Created ? PlaceholderKey(path) : 0;
        if (moved != 0 &&
            _nodes.TryGetValue(moved, out var original) && !Paths.Equals(original.Path, path) &&
            !Path.Exists(original.Path))
            old = original.Path;
        if (old != null) _created.TryRemove(old, out _);
        if (!_populated.ContainsKey(Path.GetDirectoryName(path)!) && old == null) return;
        int key = FindKey(old ?? path);
        if (key == 0) key = FindKey(path);
        if (deleted && (key == 0 || Path.Exists(path) || _created.Values.Any(c => c.Key == key && c.Original != null))) return;
        if (!deleted && old == null)
        {
            if (Directory.Exists(path))
            {
                if (key != 0 || change.ChangeType != WatcherChangeTypes.Created) return;
            }
            else if (!IsCandidate(path, key)) return;
        }
        if (change.ChangeType == WatcherChangeTypes.Changed && (key == 0 || Directory.Exists(path))) return;
        if (key == 0 && (Path.GetFileName(path).StartsWith("~$", StringComparison.Ordinal) ||
            Path.GetExtension(path).ToLowerInvariant() is ".tmp" or ".part" or ".crdownload")) return;
        var next = new Change(Environment.TickCount64, old, key, deleted);
        _created.AddOrUpdate(path, next, (_, prior) => next with
        {
            Original = old ?? prior.Original,
            Key = old != null || prior.Key == 0 ? key : prior.Key
        });
    }

    private int FindKey(string path) => _nodes.FirstOrDefault(p => Paths.Equals(p.Value.Path, path)).Key;

    private static bool IsCandidate(string path, int key = 0)
    {
        try
        {
            if (key != 0 && IsDirty(path, key)) return true;
            return (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint |
                FileAttributes.System | FileAttributes.Temporary)) == 0;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }

    private async Task MonitorAsync(Func<string, FileStream, CancellationToken, Task> upload,
        Action<string?>? status, CancellationToken ct)
    {
        long nextRefresh = 0;
        bool failed = false;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                if (_offline) continue;
                foreach (var pair in _created.ToArray().OrderBy(p => p.Key.Length))
                {
                    if (Environment.TickCount64 - pair.Value.Time < 1100 || !_created.TryRemove(pair)) continue;
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (pair.Value.Key != 0 && !_nodes.ContainsKey(pair.Value.Key)) continue;
                        if (pair.Value.Original == null && !pair.Value.Deleted &&
                            !Directory.Exists(pair.Key) && !IsCandidate(pair.Key, pair.Value.Key)) continue;
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeout.CancelAfter(TimeSpan.FromMinutes(15));
                        status?.Invoke("sending");
                        await ApplyChangeAsync(pair.Key, pair.Value, upload, timeout.Token);
                        status?.Invoke(failed ? "writeError" : null);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        if (pair.Value.Deleted && !Path.Exists(pair.Key)) ForgetTree(pair.Key);
                        failed = true;
                        System.Diagnostics.Trace.TraceError("Explorer write: {0}", ex.HResult);
                        status?.Invoke("writeError");
                    }
                }
                if (!_created.IsEmpty || _populated.IsEmpty || Environment.TickCount64 < nextRefresh) continue;
                nextRefresh = Environment.TickCount64 + 5000;
                var visible = await Task.Run(() => ExplorerItems(false)).WaitAsync(ct);
                foreach (var path in visible)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeout.CancelAfter(TimeSpan.FromSeconds(15));
                        await RefreshDirectoryAsync(path, timeout.Token);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        System.Diagnostics.Trace.TraceWarning("Explorer refresh: {0}", ex.HResult);
                    }
                }
            }
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
    }

    private async Task SendNewFileAsync(string path, int key, Func<string, FileStream, CancellationToken, Task> upload, CancellationToken ct)
    {
        string parent = Path.GetDirectoryName(path)!;
        if (!_populated.TryGetValue(parent, out var directory)) return;
        FileStream source;
        for (;;)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsCandidate(path, key)) return;
            try
            {
                source = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 65536, false);
                break;
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32)
            {
                await Task.Delay(500, ct);
            }
        }
        using (source)
        {
            if (!IsLocalFile(source) || !IsCandidate(path, key)) throw new IOException("Unexpected source");
            var name = Path.GetFileName(path);
            var before = await ListAsync(directory, ct);
            if (_durableUpload != null && TryResolveDirectoryPath(parent, out var volumeId, out var parentRel))
            {
                StorageEntry? originalEntry = null;
                if (key != 0)
                {
                    if (!_nodes.TryGetValue(key, out var original) || original.Entry.IsDirectory)
                        throw new IOException("Unknown original");
                    VerifyCurrent(before, original.Entry);
                    originalEntry = original.Entry;
                }
                await _durableUpload(volumeId, parentRel, directory, source, originalEntry, ct);
            }
            else if (key != 0)
            {
                if (!_nodes.TryGetValue(key, out var original) || _stage == null || original.Entry.IsDirectory)
                    throw new IOException("Unknown original");
                VerifyCurrent(before, original.Entry);
                string temp = $"skein-{Guid.NewGuid():N}.tmp";
                await _stage(directory, source, temp, ct);
                var staged = (await ListAsync(directory, ct)).Single(e => e.Name == temp && e.SizeBytes == source.Length);
                var version = $"{original.Entry.SizeBytes}:{original.Entry.ModifiedAt}";
                try
                {
                    await MutateAsync("replace", [original.Entry.EntryId, staged.EntryId], version, ct);
                }
                catch
                {
                    try { await MutateAsync("delete", [staged.EntryId], "", CancellationToken.None); } catch { }
                    throw;
                }
            }
            else
            {
                if (before.Any(e => Paths.Equals(e.Name, name))) throw new IOException("Name conflict");
                await upload(directory, source, ct);
            }
            var after = await ListAsync(directory, ct);
            var saved = after.SingleOrDefault(e => !e.IsDirectory && e.Name == name && e.SizeBytes == source.Length);
            if (saved == null) throw new IOException("File not found after upload");
            ct.ThrowIfCancellationRequested();
            if (key == 0) Adopt(source, saved);
            else FinishReplacement(source, key, saved);
        }
    }

    private HashSet<string> ExplorerItems(bool selected)
    {
        var paths = new HashSet<string>(Paths);
        dynamic? shell = null, windows = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
            windows = shell!.Windows();
            int count = windows.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic? window = windows.Item(i);
                if (window == null) continue;
                try
                {
                    string url = window.LocationURL;
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsFile ||
                        !_populated.ContainsKey(uri.LocalPath)) continue;
                    if (!selected) paths.Add(uri.LocalPath);
                    else
                    {
                        dynamic document = window.Document;
                        dynamic selection = document.SelectedItems();
                        try
                        {
                            int total = selection.Count;
                            for (int j = 0; j < total; j++)
                            {
                                dynamic item = selection.Item(j);
                                try { paths.Add((string)item.Path); }
                                finally { Marshal.ReleaseComObject(item); }
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(selection);
                            Marshal.ReleaseComObject(document);
                        }
                    }
                }
                finally { Marshal.ReleaseComObject(window); }
            }
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Explorer windows: {0}", ex.HResult); }
        finally
        {
            if (windows != null) Marshal.ReleaseComObject(windows);
            if (shell != null) Marshal.ReleaseComObject(shell);
        }
        return paths;
    }

    public async Task RefreshDirectoryAsync(string path, CancellationToken ct)
    {
        if (!_populated.TryGetValue(path, out var directory)) return;
        var entries = await ListAsync(directory, ct);
        ct.ThrowIfCancellationRequested();
        var missing = entries.ToDictionary(e => e.Name, Paths);
        foreach (var (key, node) in _nodes)
        {
            if (!Paths.Equals(Path.GetDirectoryName(node.Path), path)) continue;
            var old = node.Entry;
            if (missing.TryGetValue(old.Name, out var current) && current.EntryId == old.EntryId &&
                current.IsDirectory == old.IsDirectory && (old.IsDirectory ||
                (current.ModifiedAt == old.ModifiedAt && current.SizeBytes == old.SizeBytes)))
            {
                missing.Remove(old.Name);
                continue;
            }
            if (node.Reading is { IsCompleted: false }) continue;
            if (old.IsDirectory)
            {
                foreach (var child in _nodes.OrderByDescending(x => x.Value.Path.Length))
                    if (child.Value.Path.StartsWith(node.Path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        && RemoveOwnedPlaceholder(child.Value.Path, child.Key))
                    {
                        _nodes.TryRemove(child.Key, out _);
                        _populated.TryRemove(child.Value.Path, out _);
                    }
            }
            if (RemoveOwnedPlaceholder(node.Path, key))
            {
                _nodes.TryRemove(key, out _);
                _populated.TryRemove(node.Path, out _);
            }
        }
        AddChildren(path, missing.Values.Where(e => !Path.Exists(Path.Combine(path, e.Name))).ToList());
    }
}

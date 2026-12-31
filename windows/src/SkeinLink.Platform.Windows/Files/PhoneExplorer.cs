using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Principal;
using SkeinLink.Core.Protocol;
using Windows.Storage;
using Windows.Storage.Provider;

namespace SkeinLink.Platform.Windows.Files;

public sealed partial class PhoneExplorer : IDisposable
{
    public delegate Task Download(StorageEntry entry, Action<Stream> deliver, Action<long> progress, CancellationToken ct);
    public delegate Task DurableDownload(string volumeId, string relativePath, StorageEntry entry,
        Action<Stream> deliver, Action<long> progress, CancellationToken explicitCancel, CancellationToken ct);
    public delegate Task DurableUpload(string volumeId, string parentRelativePath, string directoryId,
        FileStream source, StorageEntry? originalIfReplace, CancellationToken ct);
    public delegate Task DurableTreeUpload(string volumeId, string parentRelativePath, string directoryId,
        string localFolderPath, Action<string, StorageEntry> adoptFolder, Action<FileStream, StorageEntry> adoptFile, CancellationToken ct);

    private readonly string _id;
    public string Folder { get; }
    private readonly Func<string, int, CancellationToken, Task<Message.StorageListResponse>> _list;
    private readonly Download _read;
    private DurableDownload? _durableRead;
    private DurableUpload? _durableUpload;
    private DurableTreeUpload? _durableTree;
    private readonly CancellationTokenSource _stop;
    private readonly ConcurrentDictionary<int, Node> _nodes = new();
    private readonly ConcurrentDictionary<long, (CancellationTokenSource Op, CancellationTokenSource Explicit)> _requests = new();
    private readonly SemaphoreSlim _slots = new(2);
    private int _next;
    private long _connection;
    private bool _registered, _disposed;
    private readonly Fetch _fetch, _populate, _cancel, _closed;

    private sealed record Node(string Path, StorageEntry Entry)
    {
        public readonly object Gate = new();
        public Task? Reading;
        public bool Attempted;
    }

    private Action<string>? _log;

    private PhoneExplorer(string directory, Func<string, int, CancellationToken, Task<Message.StorageListResponse>> list,
        Download read, CancellationToken token)
    {
        using var user = WindowsIdentity.GetCurrent();
        _id = $"SkeinLink!{user.User}!{Path.GetFileName(directory)}";
        Folder = Path.Combine(directory, "Explorer", Guid.NewGuid().ToString("N"));
        _list = list;
        _read = read;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        unsafe
        {
            _fetch = (info, args) => Handle(info, args, false);
            _populate = (info, args) => Handle(info, args, true);
            _closed = (info, _) =>
            {
                if (info->IdentityLength != sizeof(int)) return;
                int key = *info->Identity;
                // Extend the lifetime only if the copy still exists.
                if (_releaseAt.TryGetValue(key, out long previous))
                    _releaseAt.TryUpdate(key, Environment.TickCount64 + CopyLifetimeMs, previous);
            };
            _cancel = (info, _) =>
            {
                if (_requests.TryGetValue(info->Request, out var request))
                {
                    try { request.Explicit.Cancel(); } catch (ObjectDisposedException) { }
                    try { request.Op.Cancel(); } catch (ObjectDisposedException) { }
                }
            };
        }
    }

    public static async Task<PhoneExplorer> OpenAsync(string directory, string name,
        Func<string, int, CancellationToken, Task<Message.StorageListResponse>> list,
        Download read, CancellationToken token,
        Func<string, FileStream, CancellationToken, Task>? upload = null, Action<string?>? status = null,
        Func<StorageEntry, CancellationToken, Task<byte[]>>? thumbnail = null,
        Func<Message.StorageMutationRequest, CancellationToken, Task>? mutate = null,
        Func<string, FileStream, string, CancellationToken, Task>? stage = null,
        DurableDownload? durableRead = null,
        DurableUpload? durableUpload = null,
        DurableTreeUpload? durableTree = null,
        Action<string>? log = null)
    {
        var mount = new PhoneExplorer(directory, list, read, token)
        {
            _mutate = mutate,
            _stage = stage,
            _durableRead = durableRead,
            _durableUpload = durableUpload,
            _durableTree = durableTree,
            _log = log
        };
        try
        {
            mount._log?.Invoke($"OpenAsync create dir={mount.Folder}");
            Directory.CreateDirectory(mount.Folder);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            mount._log?.Invoke("OpenAsync ListAsync root start");
            var roots = await mount.ListAsync("", timeout.Token).ConfigureAwait(false);
            mount._log?.Invoke($"OpenAsync ListAsync root count={roots.Count}");
            if (roots.Count == 0) throw new IOException("Phone storage not available");
            var folder = await StorageFolder.GetFolderFromPathAsync(mount.Folder);
            token.ThrowIfCancellationRequested();
            mount._log?.Invoke($"OpenAsync Register id={mount._id}");
            StorageProviderSyncRootManager.Register(new StorageProviderSyncRootInfo
            {
                Id = mount._id, Path = folder, DisplayNameResource = name,
                IconResource = Path.Combine(Environment.SystemDirectory, "ddores.dll") + ",10",
                HydrationPolicy = StorageProviderHydrationPolicy.Full,
                InSyncPolicy = StorageProviderInSyncPolicy.FileLastWriteTime,
                PopulationPolicy = StorageProviderPopulationPolicy.Full,
                Version = "1.0"
            });
            mount._registered = true;
            if (thumbnail != null) mount.RegisterThumbnails(thumbnail);
            mount._log?.Invoke("OpenAsync Connect");
            mount.Connect();
            var initial = new Operation();
            mount.Populate(ref initial, mount.Folder, roots);
            if (upload != null || durableUpload != null)
                mount.Watch(upload ?? ((_, _, _) => Task.CompletedTask), status);
            mount._expiry = Task.Run(() => mount.ExpireCopiesAsync(mount._stop.Token));
            mount._log?.Invoke($"OpenAsync ready folder={mount.Folder}");
            return mount;
        }
        catch (Exception ex)
        {
            mount._log?.Invoke($"OpenAsync failed: {ex.GetType().Name} HR=0x{ex.HResult:X8} {ex.Message}");
            mount.Dispose();
            throw;
        }
    }

    private async Task<List<StorageEntry>> ListAsync(string directory, CancellationToken ct)
    {
        var entries = new List<StorageEntry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int offset = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = await _list(directory, offset, ct).ConfigureAwait(false);
            if (page.Error != null || page.DirectoryId != directory || page.Offset != offset || page.TotalCount > 100000)
                throw new IOException(page.Error ?? "Invalid directory page");
            foreach (var item in page.Entries)
            {
                if (directory.Length == 0 && !item.EntryId.StartsWith("volume-", StringComparison.Ordinal)) continue;
                if (item.Name.Length is 0 or > 255 || item.Name.TrimEnd(' ', '.') != item.Name ||
                    item.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !names.Add(item.Name)) continue;
                if (item.Name.EndsWith(".skeinpart", StringComparison.OrdinalIgnoreCase)) continue;
                if (item.EntryId.Length == 0 || item.SizeBytes < 0) continue;
                entries.Add(item);
            }
            offset += 250; // Android filters inaccessible children after slicing.
            if (offset >= page.TotalCount) return entries;
        }
    }

    private Task ReadAsync(Node node, Operation operation, CancellationToken explicitCancel, CancellationToken ct)
    {
        Task task;
        lock (node.Gate)
        {
            if (node.Reading is { IsCompleted: false }) return node.Reading;
            if (node.Attempted) throw new IOException("Already requested on this connection");
            long size = node.Entry.SizeBytes;
            if (size <= 0 || (_durableRead == null && size > new DriveInfo(Path.GetPathRoot(Folder)!).AvailableFreeSpace / 2))
                throw new IOException("Insufficient space for phone file");
            node.Attempted = true;
            if (_durableRead != null)
            {
                var (volumeId, relativePath) = ResolveStablePath(node);
                task = _durableRead(volumeId, relativePath, node.Entry,
                    stream => Deliver(operation, stream, size, ct),
                    done => CfReportProviderProgress(operation.Connection, operation.Transfer, size, done),
                    explicitCancel, ct);
            }
            else
            {
                task = _read(node.Entry, stream => Deliver(operation, stream, size, ct),
                    done => CfReportProviderProgress(operation.Connection, operation.Transfer, size, done), ct);
            }
            node.Reading = task;
        }
        if (_durableRead == null) return task;
        return AwaitDurableReadAsync(node, task);
    }

    private async Task AwaitDurableReadAsync(Node node, Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
            if (!_stop.IsCancellationRequested)
            {
                lock (node.Gate)
                {
                    if (ReferenceEquals(node.Reading, task))
                    {
                        node.Reading = null;
                        node.Attempted = false;
                    }
                }
            }
            throw;
        }
    }

    private (string VolumeId, string RelativePath) ResolveStablePath(Node node)
    {
        var segments = new Stack<string>();
        var current = node;
        while (true)
        {
            var parent = Path.GetDirectoryName(current.Path)!;
            if (Paths.Equals(parent, Folder))
                return (current.Entry.EntryId, string.Join('/', segments));
            segments.Push(current.Entry.Name);
            if (!_nodes.TryGetValue(FindKey(parent), out var next))
                throw new IOException("Missing parent node");
            current = next;
        }
    }

    internal bool TryResolveDirectoryPath(string localDirectoryPath, out string volumeId, out string relativePath)
    {
        volumeId = "";
        relativePath = "";
        int key = FindKey(localDirectoryPath);
        if (key == 0 || !_nodes.TryGetValue(key, out var node)) return false;
        try
        {
            (volumeId, relativePath) = ResolveStablePath(node);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task RefreshRemoteDirectoryAsync(string volumeId, string relativePath, CancellationToken ct)
    {
        foreach (var (localPath, _) in _populated)
        {
            if (TryResolveDirectoryPath(localPath, out var v, out var rel) &&
                string.Equals(v, volumeId, StringComparison.Ordinal) &&
                string.Equals(rel, relativePath.Replace('\\', '/').Trim('/'), StringComparison.OrdinalIgnoreCase))
            {
                await RefreshDirectoryAsync(localPath, ct).ConfigureAwait(false);
                return;
            }
        }
    }

    private static unsafe void Deliver(Operation operation, Stream stream, long size, CancellationToken ct)
    {
        if (stream.Length != size) throw new IOException("File size changed");
        var buffer = new byte[1024 * 1024];
        for (long offset = 0; offset < size; offset += buffer.Length)
        {
            ct.ThrowIfCancellationRequested();
            int length = (int)Math.Min(buffer.Length, size - offset);
            stream.ReadExactly(buffer, 0, length);
            fixed (byte* bytes = buffer)
            {
                var data = new TransferData { Size = sizeof(TransferData), Buffer = bytes, Offset = offset, Length = length };
                Marshal.ThrowExceptionForHR(CfExecute(ref operation, ref data));
            }
        }
    }

    [DllImport("cldapi.dll")]
    private static extern int CfReportProviderProgress(long connection, long transfer, long total, long completed);

    private unsafe void Handle(CallbackInfo* info, FetchParameters* request, bool directory)
    {
        var op = new Operation
        {
            Size = sizeof(Operation), Type = directory ? 4 : 0,
            Connection = info->Connection, Transfer = info->Transfer, Request = info->Request
        };
        using var explicitCancel = new CancellationTokenSource();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, explicitCancel.Token);
        timeout.CancelAfter(directory ? TimeSpan.FromSeconds(45) : TimeSpan.FromMinutes(15));
        _requests[op.Request] = (timeout, explicitCancel);
        bool entered = false;
        try
        {
            var ct = timeout.Token;
            var key = info->IdentityLength == sizeof(int) ? *info->Identity : 0;
            if (!_nodes.TryGetValue(key, out var node) && (key != 0 || !directory || info->FileId != info->RootFileId))
                throw new IOException("Unknown placeholder");
            if (!directory && info->Process != 0)
            {
                var image = Marshal.PtrToStringUni(Marshal.ReadIntPtr(info->Process, 8));
                if (Path.GetFileName(image)?.ToLowerInvariant() is "searchindexer.exe" or "searchprotocolhost.exe"
                    or "searchfilterhost.exe" or "dllhost.exe" or "prevhost.exe" or "msmpeng.exe")
                    throw new IOException("Background read");
            }
            if (!directory && HasPreview(node!.Entry) && (request->Flags & 2) == 0 &&
                !Task.Run(() => ExplorerItems(true).Any(p => Paths.Equals(p, node.Path) ||
                    node.Path.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    .WaitAsync(TimeSpan.FromSeconds(2), ct).GetAwaiter().GetResult())
                throw new IOException("Unselected preview item");
            _slots.Wait(ct);
            entered = true;
            if (directory)
            {
                var items = ListAsync(node?.Entry.EntryId ?? "", ct).GetAwaiter().GetResult();
                ct.ThrowIfCancellationRequested();
                Populate(ref op, node?.Path ?? Folder, items);
                if (node != null) _populated[node.Path] = node.Entry.EntryId;
            }
            else
            {
                ReadAsync(node!, op, explicitCancel.Token, ct).GetAwaiter().GetResult();
                ScheduleRelease(key);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Explorer operation {0}: {1}", op.Type, ex.HResult);
            var failure = new TransferData { Size = sizeof(TransferData), Status = unchecked((int)0xC0000001) };
            if (!directory) { failure.Offset = request->Offset; failure.Length = request->Length; }
            CfExecute(ref op, ref failure);
        }
        finally
        {
            if (entered) _slots.Release();
            _requests.TryRemove(op.Request, out _);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _log?.Invoke($"Dispose start folder={Folder} conn={_connection} reg={_registered}");
        try
        {
            if (_classCookie != 0)
            {
                try { CoRevokeClassObject(_classCookie); } catch { }
                _classCookie = 0;
            }
            try { _watcher?.Dispose(); } catch { }
            try { _stop.Cancel(); } catch { }
            _log?.Invoke("Dispose waiting worker/expiry");
            try { _worker.Wait(TimeSpan.FromSeconds(3)); } catch { }
            try { _expiry.Wait(TimeSpan.FromSeconds(3)); } catch { }
            if (_connection != 0)
            {
                _log?.Invoke("Dispose CfDisconnectSyncRoot start");
                int hr = CfDisconnectSyncRoot(_connection);
                _connection = 0;
                _log?.Invoke($"Dispose CfDisconnectSyncRoot hr=0x{hr:X8}");
            }
            if (_registered)
            {
                _log?.Invoke($"Dispose RemoveOwnedPlaceholder count={_nodes.Count}");
                foreach (var pair in _nodes.OrderByDescending(p => p.Value.Path.Length))
                    RemoveOwnedPlaceholder(pair.Value.Path, pair.Key);
                _log?.Invoke($"Dispose Unregister id={_id}");
                try { StorageProviderSyncRootManager.Unregister(_id); }
                catch (Exception ex) { _log?.Invoke($"Dispose Unregister failed: 0x{ex.HResult:X8} {ex.Message}"); }
                _registered = false;
            }
            TryRemoveEmpty(Folder);
            _log?.Invoke("Dispose done");
        }
        finally
        {
            try { _stop.Dispose(); } catch { }
            GC.KeepAlive(this);
        }
    }

    private void TryRemoveEmpty(string path)
    {
        try { Directory.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke($"Retained Explorer folder {Path.GetFileName(path)}: {ex.GetType().Name} 0x{ex.HResult:X8}");
            System.Diagnostics.Trace.TraceWarning("Retained Explorer folder: {0}", ex.HResult);
        }
    }
}

using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Files;

public enum FileBrowserSortField
{
    Name,
    Size,
    Modified
}

public enum MediaKind
{
    All,
    Photos,
    Videos,
    Albums
}

public sealed record PendingBrowserTransfer(
    string RequestId,
    string TransferId,
    StorageEntry Entry,
    Message.StorageDownloadRequest Message);

public sealed class FileBrowserStore
{
    public const int PageSize = 250;
    public const int MaxThumbnailConcurrency = 8;
    public const int MaxCachedThumbnails = 300;
    public const string MediaAllDirectoryId = "media:all";
    public const string MediaAlbumsDirectoryId = "media:albums";

    private readonly object _lock = new();
    private readonly List<List<FileBrowserLocation>> _history = [[new("", "Storage")]];
    private int _historyIndex;

    private List<StorageEntry> _entries = [];
    private List<StorageEntry> _sortedEntries = [];
    private List<StorageEntry> _filteredEntries = [];
    private List<StorageEntry> _rootEntries = [];
    private List<StorageEntry> _shortcutEntries = [];
    private StorageEntry? _shortcutRootEntry;
    private readonly HashSet<string> _selectedIds = new(StringComparer.Ordinal);
    private string? _lastSelectedEntryId;
    private List<string> _copiedIds = [];
    private string? _lastDownloadedName;

    private static readonly HashSet<string> CuratedShortcutNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "download", "downloads", "dcim", "music", "documents", "pictures", "movies"
    };

    private string _searchQuery = "";
    private MediaKind _mediaKind = MediaKind.All;
    private FileBrowserSortField _sortField = FileBrowserSortField.Name;
    private bool _sortAscending = true;
    private int _totalCount;
    private int _nextPageOffset;
    private bool _isLoading;
    private bool _isMutating;
    private bool _isPreviewLoading;
    private string? _error;

    private readonly Dictionary<string, byte[]> _thumbnails = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _thumbnailLru = new();
    private readonly Dictionary<string, LinkedListNode<string>> _thumbnailNodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _pendingThumbnails = new(StringComparer.Ordinal);
    private readonly List<StorageEntry> _queuedThumbnails = [];
    private bool _didRecoverThumbnailIndex;

    private string? _pendingListRequestId;
    private string? _pendingSidebarRequestId;
    private string? _pendingMutationRequestId;
    private string? _pendingPreviewRequestId;
    private string? _pendingPreviewTransferId;
    private readonly HashSet<string> _activeDownloadTransferIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _pendingDownloadRequestToTransfer = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _pendingDownloadNames = new(StringComparer.Ordinal);

    private bool _didStartSidebarPreload;
    private bool _pendingPhotoOpen;
    private bool _pendingAlbumsOpen;
    private List<FileBrowserLocation>? _pendingPath;
    private HistoryAction? _pendingHistoryAction;
    private FileBrowserPathRecovery? _pathRecovery;
    private HistoryAction? _recoveryHistoryAction;
    private bool _didRecoverPath;
    private int _pendingListOffset;
    private int _pendingListLimit = PageSize;
    private bool _hasDataConnection;

    private enum HistoryActionKind { Push, Move, Replace }
    private readonly record struct HistoryAction(HistoryActionKind Kind, int Index = 0);

    public event Action? Changed;
    public event Action<string, byte[]>? ThumbnailReady;

    public static long CaptureDate(StorageEntry entry) => entry.TakenAt > 0 ? entry.TakenAt : entry.ModifiedAt;

    public IReadOnlyList<StorageEntry> Entries { get { lock (_lock) return _entries.ToList(); } }
    public IReadOnlyList<StorageEntry> SortedEntries { get { lock (_lock) return _sortedEntries.ToList(); } }
    public IReadOnlyList<StorageEntry> FilteredEntries { get { lock (_lock) return _filteredEntries.ToList(); } }
    public IReadOnlyList<StorageEntry> RootEntries { get { lock (_lock) return _rootEntries.ToList(); } }
    public IReadOnlyList<StorageEntry> ShortcutEntries { get { lock (_lock) return _shortcutEntries.ToList(); } }
    public IReadOnlyList<FileBrowserLocation> Locations { get { lock (_lock) return _history[_historyIndex].ToList(); } }
    public FileBrowserLocation CurrentLocation { get { lock (_lock) return _history[_historyIndex][^1]; } }
    public IReadOnlySet<string> SelectedEntryIds { get { lock (_lock) return _selectedIds.ToHashSet(StringComparer.Ordinal); } }
    public IReadOnlyList<string> CopiedEntryIds { get { lock (_lock) return _copiedIds.ToList(); } }
    public IReadOnlySet<string> ActiveDownloadTransferIds { get { lock (_lock) return _activeDownloadTransferIds.ToHashSet(StringComparer.Ordinal); } }
    public string? LastDownloadedName { get { lock (_lock) return _lastDownloadedName; } }
    public bool IsPendingPhotoOpen { get { lock (_lock) return _pendingPhotoOpen; } }
    public int TotalCount { get { lock (_lock) return _totalCount; } }
    public bool IsLoadingRoot { get { lock (_lock) return _isLoading && _pendingPath is { Count: 1 } && _pendingPath[0].Id == ""; } }
    public bool IsLoading { get { lock (_lock) return _isLoading; } }
    public bool IsMutating { get { lock (_lock) return _isMutating; } }
    public bool IsPreviewLoading { get { lock (_lock) return _isPreviewLoading; } }
    public string? Error { get { lock (_lock) return _error; } }
    public bool CanGoBack { get { lock (_lock) return _historyIndex > 0; } }
    public bool CanGoForward { get { lock (_lock) return _historyIndex + 1 < _history.Count; } }
    public bool HasMore { get { lock (_lock) return _nextPageOffset < _totalCount; } }
    public FileBrowserSortField SortField { get { lock (_lock) return _sortField; } }
    public bool SortAscending { get { lock (_lock) return _sortAscending; } }
    public bool IsMediaDirectory { get { lock (_lock) return IsMediaDirectoryLocked(); } }
    public bool IsAlbumDirectory { get { lock (_lock) return IsAlbumDirectoryLocked(); } }
    public bool IsAlbumsIndex { get { lock (_lock) return _history[_historyIndex][^1].Id == MediaAlbumsDirectoryId; } }
    public MediaKind SelectedMediaKind { get { lock (_lock) return IsAlbumDirectoryLocked() ? MediaKind.Albums : _mediaKind; } }
    public string SearchQuery
    {
        get { lock (_lock) return _searchQuery; }
        set
        {
            bool changed;
            lock (_lock)
            {
                changed = _searchQuery != value;
                _searchQuery = value ?? "";
                if (changed) RefreshFilteredLocked();
            }
            if (changed) RaiseChanged();
        }
    }
    public MediaKind MediaKind
    {
        get { lock (_lock) return _mediaKind; }
        set
        {
            bool changed;
            lock (_lock)
            {
                changed = _mediaKind != value;
                _mediaKind = value;
                if (changed) RefreshFilteredLocked();
            }
            if (changed) RaiseChanged();
        }
    }

    public byte[]? GetThumbnail(string entryId)
    {
        lock (_lock) return _thumbnails.GetValueOrDefault(entryId);
    }

    public void SetSort(FileBrowserSortField field, bool ascending)
    {
        lock (_lock)
        {
            _sortField = field;
            _sortAscending = ascending;
            SortEntriesLocked();
            RefreshFilteredLocked();
        }
        RaiseChanged();
    }

    public void SetSelection(IEnumerable<string> entryIds)
    {
        lock (_lock)
        {
            _selectedIds.Clear();
            foreach (var id in entryIds) _selectedIds.Add(id);
            _lastSelectedEntryId = _selectedIds.Count == 1 ? _selectedIds.First() : null;
        }
        RaiseChanged();
    }

    public void Select(StorageEntry entry, bool ctrl = false, bool shift = false)
    {
        lock (_lock)
        {
            if (shift && _lastSelectedEntryId is not null)
            {
                int anchorIndex = _filteredEntries.FindIndex(e => e.EntryId == _lastSelectedEntryId);
                int entryIndex = _filteredEntries.FindIndex(e => e.EntryId == entry.EntryId);
                if (anchorIndex >= 0 && entryIndex >= 0)
                {
                    int start = Math.Min(anchorIndex, entryIndex);
                    int end = Math.Max(anchorIndex, entryIndex);
                    for (int i = start; i <= end; i++) _selectedIds.Add(_filteredEntries[i].EntryId);
                    goto SelectedDone;
                }
            }
            if (ctrl)
            {
                if (!_selectedIds.Add(entry.EntryId)) _selectedIds.Remove(entry.EntryId);
                _lastSelectedEntryId = entry.EntryId;
            }
            else
            {
                _selectedIds.Clear();
                _selectedIds.Add(entry.EntryId);
                _lastSelectedEntryId = entry.EntryId;
            }
        SelectedDone:;
        }
        RaiseChanged();
    }

    public void ClearSelection()
    {
        bool changed;
        lock (_lock)
        {
            changed = _selectedIds.Count > 0 || _lastSelectedEntryId is not null;
            _selectedIds.Clear();
            _lastSelectedEntryId = null;
        }
        if (changed) RaiseChanged();
    }

    public void ToggleSelection(string entryId)
    {
        lock (_lock)
        {
            if (!_selectedIds.Add(entryId)) _selectedIds.Remove(entryId);
            _lastSelectedEntryId = entryId;
        }
        RaiseChanged();
    }

    public void CopySelection()
    {
        lock (_lock)
        {
            if (_selectedIds.Count > 0) _copiedIds = _selectedIds.ToList();
        }
        RaiseChanged();
    }

    public void DataConnectionChanged(bool available)
    {
        bool changed = false;
        lock (_lock)
        {
            if (available == _hasDataConnection) return;
            _hasDataConnection = available;
            if (!available)
            {
                if (_isLoading || _isMutating) _error = "connection_required";
                _activeDownloadTransferIds.Clear();
                _pendingDownloadRequestToTransfer.Clear();
                _pendingDownloadNames.Clear();
                _pendingPreviewRequestId = null;
                _pendingPreviewTransferId = null;
                _isPreviewLoading = false;
                InvalidatePendingLocked();
                changed = true;
            }
        }
        if (changed) RaiseChanged();
    }

    public void InvalidatePendingRequests()
    {
        lock (_lock) InvalidatePendingLocked();
        RaiseChanged();
    }

    public Message.StorageListRequest InitialRequest()
    {
        Message.StorageListRequest req;
        lock (_lock)
        {
            req = CreateListRequestLocked("", [new("", "Storage")], new(HistoryActionKind.Replace));
        }
        RaiseChanged();
        return req;
    }

    public Message.StorageListRequest FilesSectionRequest()
    {
        Message.StorageListRequest req;
        lock (_lock)
        {
            _mediaKind = MediaKind.All;
            _pendingPhotoOpen = false;
            _pendingAlbumsOpen = false;
            req = CreateListRequestLocked("", [new("", "Storage")], new(HistoryActionKind.Replace));
        }
        RaiseChanged();
        return req;
    }

    public Message.StorageListRequest? PhotoSectionRequest()
    {
        Message.StorageListRequest? req = null;
        lock (_lock)
        {
            _mediaKind = MediaKind.All;
            _pendingAlbumsOpen = false;
            var currentId = _history[_historyIndex][^1].Id;
            if (currentId == MediaAllDirectoryId)
            {
                if (_entries.Count > 0 && _error is null) return null;
                if (_isLoading) return null;
                req = CreateListRequestLocked(MediaAllDirectoryId, _history[_historyIndex].ToList(), new(HistoryActionKind.Replace));
            }
            else
            {
                var mediaRoot = _rootEntries.FirstOrDefault(e => e.EntryId == MediaAllDirectoryId);
                if (mediaRoot is not null)
                {
                    if (_isLoading)
                    {
                        _pendingPhotoOpen = true;
                        return null;
                    }
                    _pendingPhotoOpen = false;
                    req = RootEntryRequestLocked(mediaRoot);
                }
                else
                {
                    _pendingPhotoOpen = true;
                    if (!_isLoading)
                        req = CreateListRequestLocked("", [new("", "Storage")], new(HistoryActionKind.Replace));
                }
            }
        }
        RaiseChanged();
        return req;
    }

    public Message.StorageListRequest? RefreshPhotoSectionRequest()
    {
        Message.StorageListRequest? req = null;
        lock (_lock)
        {
            if (_isLoading || _isMutating) return null;
            _thumbnails.Clear();
            _thumbnailLru.Clear();
            _thumbnailNodes.Clear();
            _mediaKind = MediaKind.All;
            if (_history[_historyIndex][^1].Id == MediaAllDirectoryId)
                req = CreateListRequestLocked(MediaAllDirectoryId, _history[_historyIndex].ToList(), new(HistoryActionKind.Replace));
            else
                req = PhotoSectionRequestLocked();
        }
        RaiseChanged();
        return req;
    }

    public Message.StorageListRequest? SelectMediaKindRequest(MediaKind kind)
    {
        Message.StorageListRequest? req = null;
        lock (_lock)
        {
            _mediaKind = kind;
            RefreshFilteredLocked();
            var currentId = _history[_historyIndex][^1].Id;
            if (kind == MediaKind.Albums)
            {
                if (!IsAlbumDirectoryLocked())
                {
                    var albums = _entries.FirstOrDefault(e => e.EntryId == MediaAlbumsDirectoryId);
                    if (albums is not null) req = OpenRequestLocked(albums);
                }
            }
            else if (currentId != MediaAllDirectoryId)
            {
                var mediaRoot = _rootEntries.FirstOrDefault(e => e.EntryId == MediaAllDirectoryId);
                if (mediaRoot is not null) req = RootEntryRequestLocked(mediaRoot);
            }
        }
        RaiseChanged();
        return req;
    }

    public Message.StorageListRequest? OpenRequest(StorageEntry entry)
    {
        Message.StorageListRequest? req;
        lock (_lock) req = OpenRequestLocked(entry);
        if (req is not null) RaiseChanged();
        return req;
    }

    public Message.StorageListRequest? SidebarRequest(StorageEntry entry)
    {
        Message.StorageListRequest? req;
        lock (_lock)
        {
            if (_rootEntries.Any(e => e.EntryId == entry.EntryId))
            {
                _pendingAlbumsOpen = entry.EntryId == MediaAllDirectoryId && _mediaKind == MediaKind.Albums;
                req = RootEntryRequestLocked(entry);
                if (req is null) _pendingAlbumsOpen = false;
            }
            else
            {
                _pendingAlbumsOpen = false;
                if (_shortcutRootEntry is null)
                {
                    req = OpenRequestLocked(entry);
                }
                else
                {
                    if (_isLoading || _isMutating || entry.EntryId == _history[_historyIndex][^1].Id) return null;
                    var path = new List<FileBrowserLocation>
                    {
                        new("", "Storage"),
                        new(_shortcutRootEntry.EntryId, _shortcutRootEntry.Name),
                        new(entry.EntryId, entry.Name)
                    };
                    req = CreateListRequestLocked(entry.EntryId, path, new(HistoryActionKind.Push));
                }
            }
        }
        if (req is not null) RaiseChanged();
        return req;
    }

    public Message.StorageListRequest? BreadcrumbRequest(int index)
    {
        Message.StorageListRequest? req;
        lock (_lock)
        {
            var current = _history[_historyIndex];
            if (index < 0 || index >= current.Count - 1 || _isLoading || _isMutating) return null;
            var path = current.Take(index + 1).ToList();
            req = CreateListRequestLocked(path[^1].Id, path, new(HistoryActionKind.Push));
        }
        if (req is not null) RaiseChanged();
        return req;
    }

    public Message.StorageListRequest? BackRequest()
    {
        Message.StorageListRequest? req;
        lock (_lock)
        {
            if (_historyIndex <= 0 || _isLoading || _isMutating) return null;
            int idx = _historyIndex - 1;
            var path = _history[idx].ToList();
            req = CreateListRequestLocked(path[^1].Id, path, new(HistoryActionKind.Move, idx));
        }
        if (req is not null) RaiseChanged();
        return req;
    }

    public Message.StorageListRequest? ForwardRequest()
    {
        Message.StorageListRequest? req;
        lock (_lock)
        {
            if (_historyIndex + 1 >= _history.Count || _isLoading || _isMutating) return null;
            int idx = _historyIndex + 1;
            var path = _history[idx].ToList();
            req = CreateListRequestLocked(path[^1].Id, path, new(HistoryActionKind.Move, idx));
        }
        if (req is not null) RaiseChanged();
        return req;
    }

    public Message.StorageListRequest? ReloadRequest()
    {
        Message.StorageListRequest? req;
        lock (_lock)
        {
            if (_isLoading || _isMutating) return null;
            var path = _history[_historyIndex].ToList();
            req = CreateListRequestLocked(path[^1].Id, path, new(HistoryActionKind.Replace));
        }
        if (req is not null) RaiseChanged();
        return req;
    }

    public Message.StorageListRequest? NextPageRequest()
    {
        Message.StorageListRequest? req;
        lock (_lock)
        {
            if (_isLoading || _isMutating || _nextPageOffset >= _totalCount) return null;
            var id = Guid.NewGuid().ToString("D");
            _pendingListRequestId = id;
            _pendingListOffset = _nextPageOffset;
            _pendingListLimit = PageSize;
            _pendingPath = null;
            _pendingHistoryAction = null;
            _isLoading = true;
            _error = null;
            req = new Message.StorageListRequest(id, _history[_historyIndex][^1].Id, _nextPageOffset, PageSize);
        }
        RaiseChanged();
        return req;
    }

    public Message.StorageListRequest? ReconnectRequest()
    {
        lock (_lock)
        {
            if (!_hasDataConnection || _isLoading || _isMutating) return null;
            var path = _history[_historyIndex].ToList();
            return CreateListRequestLocked(path[^1].Id, path, new(HistoryActionKind.Replace));
        }
    }

    public (Message.StorageListRequest? NextList, IReadOnlyList<Message.StorageThumbnailRequest> Thumbnails, Message.StorageListRequest? SidebarPreload)
        ApplyListResponse(Message.StorageListResponse resp)
    {
        Message.StorageListRequest? nextList = null;
        List<Message.StorageThumbnailRequest> thumbs = [];
        Message.StorageListRequest? sidebar = null;
        bool changed = false;

        lock (_lock)
        {
            if (resp.RequestId == _pendingSidebarRequestId)
            {
                _pendingSidebarRequestId = null;
                if (resp.Error is null && resp.Offset == 0)
                {
                    CacheShortcutsLocked(resp.Entries);
                    changed = true;
                }
                else
                {
                    _didStartSidebarPreload = false;
                }
            }
            else if (resp.RequestId == _pendingListRequestId && resp.Offset == _pendingListOffset)
            {
                changed = true;
                if (resp.Error == "entry_not_found" && !_didRecoverPath)
                {
                    var path = _pendingPath ?? (_pendingListOffset > 0 ? _history[_historyIndex].ToList() : null);
                    if (path is { Count: > 1 })
                    {
                        _didRecoverPath = true;
                        _pathRecovery = new FileBrowserPathRecovery(path);
                        _recoveryHistoryAction = _pendingHistoryAction ?? new(HistoryActionKind.Replace);
                        _pendingSidebarRequestId = null;
                        _rootEntries.Clear();
                        _shortcutEntries.Clear();
                        _shortcutRootEntry = null;
                        _didStartSidebarPreload = false;
                        nextList = CreateRecoveryListRequestLocked("", 0);
                        goto Done;
                    }
                }

                if (resp.Error is not null)
                {
                    _pathRecovery = null;
                    _recoveryHistoryAction = null;
                    _pendingListRequestId = null;
                    _pendingPath = null;
                    _pendingHistoryAction = null;
                    _pendingAlbumsOpen = false;
                    _isLoading = false;
                    _error = resp.Error;
                    if (resp.Offset == 0 && _entries.Count == 0) _totalCount = 0;
                    goto Done;
                }

                if (_pathRecovery is not null)
                {
                    if (string.IsNullOrEmpty(resp.DirectoryId))
                    {
                        if (resp.Offset == 0) _rootEntries = resp.Entries.Where(e => e.IsDirectory).ToList();
                        else _rootEntries.AddRange(resp.Entries.Where(e => e.IsDirectory));
                    }
                    var step = _pathRecovery.Consume(resp.Entries, resp.Offset, resp.TotalCount, _pendingListLimit);
                    switch (step)
                    {
                        case FileBrowserPathRecoveryStep.List listStep:
                            nextList = CreateRecoveryListRequestLocked(listStep.DirectoryId, listStep.Offset);
                            break;
                        case FileBrowserPathRecoveryStep.Finish fin:
                            var action = _recoveryHistoryAction ?? new(HistoryActionKind.Replace);
                            _pathRecovery = null;
                            _recoveryHistoryAction = null;
                            nextList = CreateListRequestLocked(fin.Path[^1].Id, fin.Path.ToList(), action, preserveRecovery: true);
                            break;
                    }
                    goto Done;
                }

                _pendingListRequestId = null;
                _isLoading = false;
                _error = null;
                _didRecoverPath = false;

                if (_pendingPath is not null && _pendingHistoryAction is { } act)
                {
                    var normalizedPath = _pendingPath.ToList();
                    if (normalizedPath.Count > 0 && !string.IsNullOrEmpty(resp.DirectoryName))
                    {
                        normalizedPath[^1] = normalizedPath[^1] with { Name = resp.DirectoryName };
                    }
                    switch (act.Kind)
                    {
                        case HistoryActionKind.Push:
                            if (_historyIndex + 1 < _history.Count)
                                _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
                            _history.Add(normalizedPath);
                            _historyIndex = _history.Count - 1;
                            break;
                        case HistoryActionKind.Move:
                            _historyIndex = Math.Clamp(act.Index, 0, _history.Count - 1);
                            _history[_historyIndex] = normalizedPath;
                            break;
                        case HistoryActionKind.Replace:
                            _history[_historyIndex] = normalizedPath;
                            break;
                    }
                    _pendingPath = null;
                    _pendingHistoryAction = null;
                    _selectedIds.Clear();
                    _lastSelectedEntryId = null;
                }

                if (string.IsNullOrEmpty(resp.DirectoryId))
                {
                    if (resp.Offset == 0) _rootEntries = resp.Entries.Where(e => e.IsDirectory).ToList();
                    else _rootEntries.AddRange(resp.Entries.Where(e => e.IsDirectory));
                }
                else if (_history[_historyIndex].Count == 2 && !IsMediaDirectoryLocked())
                {
                    _shortcutRootEntry = _rootEntries.FirstOrDefault(e => e.EntryId == _history[_historyIndex][^1].Id);
                    CacheShortcutsLocked(resp.Entries);
                }

                if (resp.Offset == 0)
                {
                    _entries = resp.Entries.ToList();
                    _didRecoverThumbnailIndex = false;
                }
                else
                {
                    var existing = _entries.Select(e => e.EntryId).ToHashSet(StringComparer.Ordinal);
                    foreach (var entry in resp.Entries)
                    {
                        if (existing.Add(entry.EntryId)) _entries.Add(entry);
                    }
                }

                _totalCount = resp.TotalCount;
                _nextPageOffset = resp.Offset + resp.Entries.Count;
                SortEntriesLocked();
                RefreshFilteredLocked();

                if (_pendingPhotoOpen)
                {
                    var mediaRoot = _rootEntries.FirstOrDefault(e => e.EntryId == MediaAllDirectoryId);
                    if (mediaRoot is not null)
                    {
                        _pendingPhotoOpen = false;
                        nextList = RootEntryRequestLocked(mediaRoot);
                        goto Done;
                    }
                }

                if (_pendingAlbumsOpen && resp.DirectoryId == MediaAllDirectoryId)
                {
                    var albums = _entries.FirstOrDefault(e => e.EntryId == MediaAlbumsDirectoryId);
                    if (albums is not null)
                    {
                        _pendingAlbumsOpen = false;
                        nextList = OpenRequestLocked(albums);
                        goto Done;
                    }
                }

                if (!_didStartSidebarPreload && _rootEntries.Count > 0)
                {
                    var volume = _rootEntries.FirstOrDefault(e => e.EntryId.StartsWith("volume-", StringComparison.Ordinal));
                    if (volume is not null)
                    {
                        _didStartSidebarPreload = true;
                        _shortcutRootEntry = volume;
                        var sid = Guid.NewGuid().ToString("D");
                        _pendingSidebarRequestId = sid;
                        sidebar = new Message.StorageListRequest(sid, volume.EntryId, 0, PageSize);
                    }
                }

                foreach (var entry in _filteredEntries.Take(36))
                {
                    if (ShouldFetchThumbnailLocked(entry))
                    {
                        var tr = QueueOrCreateThumbnailRequestLocked(entry);
                        if (tr is not null) thumbs.Add(tr);
                    }
                }
            }
        }

    Done:
        if (changed) RaiseChanged();
        return (nextList, thumbs, sidebar);
    }

    public void FailListRequest(string requestId, string error)
    {
        bool changed = false;
        lock (_lock)
        {
            if (requestId == _pendingSidebarRequestId)
            {
                _pendingSidebarRequestId = null;
                _didStartSidebarPreload = false;
            }
            else if (requestId == _pendingListRequestId)
            {
                _pendingListRequestId = null;
                _isLoading = false;
                _error = error;
                changed = true;
            }
        }
        if (changed) RaiseChanged();
    }

    public Message.StorageThumbnailRequest? RequestThumbnail(StorageEntry entry, int maxPixelSize = 256)
    {
        lock (_lock)
        {
            if (!ShouldFetchThumbnailLocked(entry)) return null;
            return QueueOrCreateThumbnailRequestLocked(entry, maxPixelSize);
        }
    }

    public (Message.StorageListRequest? RecoveryReload, Message.StorageThumbnailRequest? NextThumb)
        ApplyThumbnailResult(Message.StorageThumbnailResult result)
    {
        byte[]? readyData = null;
        string? readyEntryId = null;
        Message.StorageListRequest? recoveryReload = null;
        Message.StorageThumbnailRequest? nextThumb = null;

        lock (_lock)
        {
            if (!_pendingThumbnails.Remove(result.RequestId, out var entryId))
                return (null, null);

            if (result.Error == "entry_not_found" && !_didRecoverThumbnailIndex)
            {
                _didRecoverThumbnailIndex = true;
                recoveryReload = CreateListRequestLocked(_history[_historyIndex][^1].Id, _history[_historyIndex].ToList(), new(HistoryActionKind.Replace));
            }
            else if (result.Error is null && result.ImageData.Length > 0)
            {
                PutThumbnailLocked(entryId, result.ImageData);
                readyEntryId = entryId;
                readyData = result.ImageData;
            }

            nextThumb = DequeueNextThumbnailLocked();
        }

        if (readyEntryId is not null && readyData is not null)
            ThumbnailReady?.Invoke(readyEntryId, readyData);
        return (recoveryReload, nextThumb);
    }

    public Message.StorageThumbnailRequest? FailThumbnail(string requestId)
    {
        lock (_lock)
        {
            if (!_pendingThumbnails.Remove(requestId)) return null;
            return DequeueNextThumbnailLocked();
        }
    }

    public bool IsPendingPreview(string transferId)
    {
        lock (_lock) return _pendingPreviewTransferId == transferId;
    }

    public PendingBrowserTransfer? BeginDownload(StorageEntry entry)
    {
        PendingBrowserTransfer transfer;
        lock (_lock)
        {
            var reqId = Guid.NewGuid().ToString("D");
            var transferId = Guid.NewGuid().ToString("D");
            _activeDownloadTransferIds.Add(transferId);
            _pendingDownloadRequestToTransfer[reqId] = transferId;
            _pendingDownloadNames[reqId] = entry.Name;
            _error = null;
            var msg = new Message.StorageDownloadRequest(reqId, transferId, entry.EntryId, PreviewOnly: false, Silent: false);
            transfer = new PendingBrowserTransfer(reqId, transferId, entry, msg);
        }
        RaiseChanged();
        return transfer;
    }

    public PendingBrowserTransfer? BeginPreview(StorageEntry entry)
    {
        PendingBrowserTransfer transfer;
        lock (_lock)
        {
            if (entry.IsDirectory || _isPreviewLoading) return null;
            var reqId = Guid.NewGuid().ToString("D");
            var transferId = Guid.NewGuid().ToString("D");
            _pendingPreviewRequestId = reqId;
            _pendingPreviewTransferId = transferId;
            _isPreviewLoading = true;
            _error = null;
            var msg = new Message.StorageDownloadRequest(reqId, transferId, entry.EntryId, PreviewOnly: true, Silent: false);
            transfer = new PendingBrowserTransfer(reqId, transferId, entry, msg);
        }
        RaiseChanged();
        return transfer;
    }

    public void ApplyDownloadResult(Message.StorageDownloadResult result)
    {
        bool changed = false;
        lock (_lock)
        {
            if (result.TransferId == _pendingPreviewTransferId)
            {
                if (!result.Success)
                {
                    _pendingPreviewRequestId = null;
                    _pendingPreviewTransferId = null;
                    _isPreviewLoading = false;
                    _error = result.Error ?? "download_failed";
                    changed = true;
                }
                goto Done;
            }

            _pendingDownloadRequestToTransfer.Remove(result.RequestId);
            _pendingDownloadNames.TryGetValue(result.RequestId, out var name);
            _pendingDownloadNames.Remove(result.RequestId);
            bool removedTransfer = _activeDownloadTransferIds.Remove(result.TransferId);
            if (removedTransfer || !string.IsNullOrEmpty(name))
            {
                if (result.Success)
                {
                    _error = null;
                    if (!string.IsNullOrEmpty(name)) _lastDownloadedName = name;
                }
                else
                {
                    _error = result.Error ?? "download_failed";
                }
                changed = true;
            }
        }
    Done:
        if (changed) RaiseChanged();
    }

    public void FailDownload(string? requestId, string? transferId, string error)
    {
        lock (_lock)
        {
            if (requestId is not null)
            {
                _pendingDownloadRequestToTransfer.Remove(requestId);
                _pendingDownloadNames.Remove(requestId);
            }
            if (transferId is not null) _activeDownloadTransferIds.Remove(transferId);
            _error = error;
        }
        RaiseChanged();
    }

    public bool CompletePreview(string transferId)
    {
        bool matches;
        lock (_lock)
        {
            matches = _pendingPreviewTransferId == transferId;
            if (matches)
            {
                _pendingPreviewRequestId = null;
                _pendingPreviewTransferId = null;
                _isPreviewLoading = false;
            }
        }
        if (matches) RaiseChanged();
        return matches;
    }

    public void FailPreview(string? requestId, string? transferId, string error)
    {
        bool changed = false;
        lock (_lock)
        {
            if (transferId is null || _pendingPreviewTransferId == transferId ||
                (requestId is not null && _pendingPreviewRequestId == requestId))
            {
                _pendingPreviewRequestId = null;
                _pendingPreviewTransferId = null;
                _isPreviewLoading = false;
                _error = error;
                changed = true;
            }
        }
        if (changed) RaiseChanged();
    }

    public Message.StorageMutationRequest? PasteRequest()
    {
        Message.StorageMutationRequest? req;
        lock (_lock) req = CreateMutationLocked("copy", _copiedIds, _history[_historyIndex][^1].Id, "");
        if (req is not null) RaiseChanged();
        return req;
    }

    public Message.StorageMutationRequest? DuplicateRequest()
    {
        Message.StorageMutationRequest? req;
        lock (_lock) req = CreateMutationLocked("duplicate", _selectedIds.ToList(), "", "");
        if (req is not null) RaiseChanged();
        return req;
    }

    public Message.StorageMutationRequest? DeleteRequest()
    {
        Message.StorageMutationRequest? req;
        lock (_lock) req = CreateMutationLocked("delete", _selectedIds.ToList(), "", "");
        if (req is not null) RaiseChanged();
        return req;
    }

    public Message.StorageMutationRequest? RenameRequest(string newName)
    {
        string trimmed = (newName ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        Message.StorageMutationRequest? req;
        lock (_lock)
        {
            var ids = _selectedIds.Count == 1 ? _selectedIds.ToList() : [];
            req = ids.Count == 0 ? null : CreateMutationLocked("rename", ids, "", trimmed);
        }
        if (req is not null) RaiseChanged();
        return req;
    }

    public Message.StorageListRequest? ApplyMutationResult(Message.StorageMutationResult result)
    {
        Message.StorageListRequest? reload = null;
        bool changed = false;
        lock (_lock)
        {
            if (result.RequestId != _pendingMutationRequestId) return null;
            _pendingMutationRequestId = null;
            _isMutating = false;
            changed = true;
            if (result.Success)
            {
                _error = null;
                _selectedIds.Clear();
                var path = _history[_historyIndex].ToList();
                reload = CreateListRequestLocked(path[^1].Id, path, new(HistoryActionKind.Replace));
            }
            else
            {
                _error = result.Error ?? "mutation_failed";
            }
        }
        if (changed) RaiseChanged();
        return reload;
    }

    public void FailMutation(string requestId, string error)
    {
        bool changed = false;
        lock (_lock)
        {
            if (requestId != _pendingMutationRequestId) return;
            _pendingMutationRequestId = null;
            _isMutating = false;
            _error = error;
            changed = true;
        }
        if (changed) RaiseChanged();
    }

    private Message.StorageMutationRequest? CreateMutationLocked(
        string action, IReadOnlyList<string> entryIds, string destDirId, string newName)
    {
        if (entryIds.Count == 0 || _isMutating || _isLoading) return null;
        var reqId = Guid.NewGuid().ToString("D");
        _pendingMutationRequestId = reqId;
        _isMutating = true;
        _error = null;
        return new Message.StorageMutationRequest(reqId, action, entryIds.ToList(), destDirId, newName);
    }

    private Message.StorageListRequest? OpenRequestLocked(StorageEntry entry)
    {
        if (!entry.IsDirectory || _isLoading || _isMutating || entry.EntryId == _history[_historyIndex][^1].Id)
            return null;
        var current = _history[_historyIndex];
        int existingIndex = current.FindIndex(l => l.Id == entry.EntryId);
        if (existingIndex >= 0)
        {
            var shortened = current.Take(existingIndex + 1).ToList();
            return CreateListRequestLocked(shortened[^1].Id, shortened, new(HistoryActionKind.Push));
        }
        var proposed = current.ToList();
        proposed.Add(new FileBrowserLocation(entry.EntryId, entry.Name));
        return CreateListRequestLocked(entry.EntryId, proposed, new(HistoryActionKind.Push));
    }

    private Message.StorageListRequest? RootEntryRequestLocked(StorageEntry entry)
    {
        if (_isLoading || _isMutating || entry.EntryId == _history[_historyIndex][^1].Id) return null;
        var path = new List<FileBrowserLocation> { new("", "Storage"), new(entry.EntryId, entry.Name) };
        return CreateListRequestLocked(entry.EntryId, path, new(HistoryActionKind.Push));
    }

    private Message.StorageListRequest? PhotoSectionRequestLocked()
    {
        var mediaRoot = _rootEntries.FirstOrDefault(e => e.EntryId == MediaAllDirectoryId);
        if (mediaRoot is not null)
        {
            _pendingPhotoOpen = false;
            return RootEntryRequestLocked(mediaRoot);
        }
        _pendingPhotoOpen = true;
        if (!_isLoading)
            return CreateListRequestLocked("", [new("", "Storage")], new(HistoryActionKind.Replace));
        return null;
    }

    private Message.StorageListRequest CreateListRequestLocked(
        string directoryId,
        List<FileBrowserLocation> proposedPath,
        HistoryAction historyAction,
        bool preserveRecovery = false)
    {
        if (!preserveRecovery)
        {
            _pathRecovery = null;
            _recoveryHistoryAction = null;
            _didRecoverPath = false;
        }
        var reqId = Guid.NewGuid().ToString("D");
        _pendingListRequestId = reqId;
        _pendingPath = proposedPath;
        _pendingHistoryAction = historyAction;
        _pendingListOffset = 0;
        _pendingListLimit = PageSize;
        _isLoading = true;
        _error = null;
        _queuedThumbnails.Clear();
        _pendingThumbnails.Clear();
        return new Message.StorageListRequest(reqId, directoryId, 0, PageSize);
    }

    private Message.StorageListRequest CreateRecoveryListRequestLocked(string directoryId, int offset)
    {
        var reqId = Guid.NewGuid().ToString("D");
        _pendingListRequestId = reqId;
        _pendingListOffset = offset;
        _pendingListLimit = PageSize;
        _isLoading = true;
        return new Message.StorageListRequest(reqId, directoryId, offset, PageSize);
    }

    private void InvalidatePendingLocked()
    {
        _pendingListRequestId = null;
        _pendingSidebarRequestId = null;
        _pendingPath = null;
        _pendingHistoryAction = null;
        _pathRecovery = null;
        _recoveryHistoryAction = null;
        _didRecoverPath = false;
        _pendingPhotoOpen = false;
        _pendingAlbumsOpen = false;
        _didStartSidebarPreload = false;
        _queuedThumbnails.Clear();
        _pendingThumbnails.Clear();
        _pendingMutationRequestId = null;
        _isLoading = false;
        _isMutating = false;
    }

    private bool ShouldFetchThumbnailLocked(StorageEntry entry) =>
        !entry.IsDirectory &&
        (entry.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
         entry.MimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)) &&
        !_thumbnails.ContainsKey(entry.EntryId) &&
        !_pendingThumbnails.ContainsValue(entry.EntryId) &&
        !_queuedThumbnails.Any(e => e.EntryId == entry.EntryId);

    private Message.StorageThumbnailRequest? QueueOrCreateThumbnailRequestLocked(StorageEntry entry, int maxPixelSize = 256)
    {
        if (_pendingThumbnails.Count >= MaxThumbnailConcurrency)
        {
            _queuedThumbnails.Add(entry);
            return null;
        }
        var reqId = Guid.NewGuid().ToString("D");
        _pendingThumbnails[reqId] = entry.EntryId;
        return new Message.StorageThumbnailRequest(reqId, entry.EntryId, maxPixelSize);
    }

    private Message.StorageThumbnailRequest? DequeueNextThumbnailLocked()
    {
        while (_queuedThumbnails.Count > 0 && _pendingThumbnails.Count < MaxThumbnailConcurrency)
        {
            var next = _queuedThumbnails[0];
            _queuedThumbnails.RemoveAt(0);
            if (_thumbnails.ContainsKey(next.EntryId) || _pendingThumbnails.ContainsValue(next.EntryId))
                continue;
            var reqId = Guid.NewGuid().ToString("D");
            _pendingThumbnails[reqId] = next.EntryId;
            return new Message.StorageThumbnailRequest(reqId, next.EntryId, 256);
        }
        return null;
    }

    private void PutThumbnailLocked(string entryId, byte[] data)
    {
        if (_thumbnailNodes.TryGetValue(entryId, out var existing))
        {
            _thumbnailLru.Remove(existing);
            _thumbnailLru.AddFirst(existing);
            _thumbnails[entryId] = data;
            return;
        }
        while (_thumbnailLru.Count >= MaxCachedThumbnails && _thumbnailLru.Last is { } last)
        {
            _thumbnailNodes.Remove(last.Value);
            _thumbnails.Remove(last.Value);
            _thumbnailLru.RemoveLast();
        }
        var node = _thumbnailLru.AddFirst(entryId);
        _thumbnailNodes[entryId] = node;
        _thumbnails[entryId] = data;
    }

    private bool IsMediaDirectoryLocked() =>
        _history[_historyIndex][^1].Id.StartsWith("media:", StringComparison.Ordinal);

    private bool IsAlbumDirectoryLocked()
    {
        var id = _history[_historyIndex][^1].Id;
        return id == MediaAlbumsDirectoryId || id.StartsWith("media:album:", StringComparison.Ordinal);
    }

    private void CacheShortcutsLocked(IReadOnlyList<StorageEntry> candidates)
    {
        _shortcutEntries = candidates
            .Where(e => e.IsDirectory && CuratedShortcutNames.Contains(e.Name))
            .ToList();
    }

    private void SortEntriesLocked()
    {
        bool inMedia = IsMediaDirectoryLocked();
        _sortedEntries = _entries.ToList();
        _sortedEntries.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            if (inMedia)
            {
                long da = CaptureDate(a);
                long db = CaptureDate(b);
                if (da != db) return db.CompareTo(da); // Newest first (matching FileBrowserStore.swift:838-842)
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            }
            int cmp = _sortField switch
            {
                FileBrowserSortField.Size => a.SizeBytes.CompareTo(b.SizeBytes),
                FileBrowserSortField.Modified => a.ModifiedAt.CompareTo(b.ModifiedAt),
                _ => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)
            };
            if (cmp == 0) cmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return _sortAscending ? cmp : -cmp;
        });
    }

    private void RefreshFilteredLocked()
    {
        var query = _searchQuery.Trim();
        bool inMedia = IsMediaDirectoryLocked();
        bool inAlbum = IsAlbumDirectoryLocked();

        _filteredEntries = _sortedEntries.Where(e =>
        {
            if (!string.IsNullOrEmpty(query) && !e.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!inMedia) return true;
            if (inAlbum) return true;
            if (e.IsDirectory) return _mediaKind == MediaKind.Albums;
            return _mediaKind switch
            {
                MediaKind.Photos => e.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase),
                MediaKind.Videos => e.MimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase),
                MediaKind.Albums => false,
                _ => true
            };
        }).ToList();
    }

    private void RaiseChanged() => Changed?.Invoke();
}

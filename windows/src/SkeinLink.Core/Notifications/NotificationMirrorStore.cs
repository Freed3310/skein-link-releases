using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Notifications;

public sealed class NotificationMirrorApp
{
    public string AppId { get; set; } = string.Empty;
    public string AppName { get; set; } = string.Empty;
    public string? IconFileName { get; set; }

    [JsonIgnore]
    public bool HasIcon => !string.IsNullOrEmpty(IconFileName);
}

public static class NotificationActionFlags
{
    public const int Reply = 1;
    public const int MarkRead = 2;
    public const int Archive = 4;
    public const int OpenOnPhone = 8;
    public const int Close = 16;

    public static int Compute(bool canReply, bool canMarkRead, bool canArchive, bool canOpenOnPhone) =>
        (canReply ? Reply : 0) |
        (canMarkRead ? MarkRead : 0) |
        (canArchive ? Archive : 0) |
        (canOpenOnPhone ? OpenOnPhone : 0) |
        (!canMarkRead ? Close : 0);
}

public sealed class NotificationMirrorStore
{
    private readonly object _lock = new();
    private readonly string _catalogPath;
    private readonly string _iconsDirectory;
    private readonly List<NotificationMirrorApp> _knownApps = [];
    private HashSet<string> _disabledAppIds = new(StringComparer.Ordinal);

    private string? _pendingCatalogId;
    private int _pendingPageCount;
    private readonly Dictionary<int, IReadOnlyList<NotificationAppInfo>> _pendingPages = [];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public event Action? Changed;

    public NotificationMirrorStore(string dataDirectory, IEnumerable<string>? initialDisabledAppIds = null)
    {
        Directory.CreateDirectory(dataDirectory);
        _catalogPath = Path.Combine(dataDirectory, "notification-apps.json");
        _iconsDirectory = Path.Combine(dataDirectory, "notif-icons");
        Directory.CreateDirectory(_iconsDirectory);

        if (initialDisabledAppIds is not null)
        {
            _disabledAppIds = new HashSet<string>(
                initialDisabledAppIds.Where(id => !string.IsNullOrWhiteSpace(id)),
                StringComparer.Ordinal);
        }

        Load();
    }

    public IReadOnlyList<NotificationMirrorApp> GetApps()
    {
        lock (_lock)
        {
            return _knownApps
                .OrderBy(a => a.AppName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(a => a.AppId, StringComparer.Ordinal)
                .Select(Clone)
                .ToList();
        }
    }

    public IReadOnlyList<NotificationMirrorApp> Search(string? query)
    {
        var apps = GetApps();
        if (string.IsNullOrWhiteSpace(query)) return apps;
        var needle = query.Trim();
        return apps
            .Where(a => a.AppName.Contains(needle, StringComparison.CurrentCultureIgnoreCase) ||
                        a.AppId.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public string? GetIconFilePath(string appId)
    {
        lock (_lock)
        {
            var app = _knownApps.FirstOrDefault(a => a.AppId == appId);
            if (app is null || string.IsNullOrEmpty(app.IconFileName)) return null;
            var path = Path.Combine(_iconsDirectory, app.IconFileName);
            return File.Exists(path) ? path : null;
        }
    }

    public bool IsEnabled(string appId)
    {
        lock (_lock)
        {
            return !_disabledAppIds.Contains(appId);
        }
    }

    public IReadOnlyList<string> GetDisabledAppIds()
    {
        lock (_lock)
        {
            return _disabledAppIds.OrderBy(id => id, StringComparer.Ordinal).ToList();
        }
    }

    public void ReplaceDisabledAppIds(IEnumerable<string> disabledIds)
    {
        bool changed;
        lock (_lock)
        {
            var next = new HashSet<string>(
                disabledIds.Where(id => !string.IsNullOrWhiteSpace(id)),
                StringComparer.Ordinal);
            changed = !_disabledAppIds.SetEquals(next);
            if (changed) _disabledAppIds = next;
        }
        if (changed) Changed?.Invoke();
    }

    public bool SetEnabled(string appId, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(appId)) return false;
        bool changed;
        lock (_lock)
        {
            changed = enabled ? _disabledAppIds.Remove(appId) : _disabledAppIds.Add(appId);
        }
        if (changed) Changed?.Invoke();
        return changed;
    }

    public void RecordSeen(string appId, string appName)
    {
        if (string.IsNullOrWhiteSpace(appId)) return;
        var resolvedName = string.IsNullOrWhiteSpace(appName) ? appId : appName.Trim();
        bool changed = false;
        lock (_lock)
        {
            var existing = _knownApps.FirstOrDefault(a => a.AppId == appId);
            if (existing is null)
            {
                _knownApps.Add(new NotificationMirrorApp
                {
                    AppId = appId,
                    AppName = resolvedName
                });
                SaveLocked();
                changed = true;
            }
            else if (existing.AppName != resolvedName && resolvedName != appId)
            {
                existing.AppName = resolvedName;
                SaveLocked();
                changed = true;
            }
        }
        if (changed) Changed?.Invoke();
    }

    public bool ApplyCatalogPage(
        string catalogId,
        string deviceName,
        int pageIndex,
        int pageCount,
        IReadOnlyList<NotificationAppInfo> apps)
    {
        if (string.IsNullOrEmpty(catalogId) || string.IsNullOrEmpty(deviceName) ||
            pageCount <= 0 || pageCount > 256 ||
            pageIndex < 0 || pageIndex >= pageCount)
        {
            return false;
        }

        List<NotificationAppInfo>? assembled = null;
        lock (_lock)
        {
            if (_pendingCatalogId != catalogId)
            {
                _pendingCatalogId = catalogId;
                _pendingPageCount = pageCount;
                _pendingPages.Clear();
            }
            if (_pendingPageCount != pageCount) return false;

            _pendingPages[pageIndex] = apps;
            if (_pendingPages.Count < pageCount) return false;

            assembled = new List<NotificationAppInfo>();
            for (int i = 0; i < pageCount; i++)
            {
                if (_pendingPages.TryGetValue(i, out var page))
                {
                    assembled.AddRange(page);
                }
            }
            _pendingCatalogId = null;
            _pendingPageCount = 0;
            _pendingPages.Clear();

            ReplaceCatalogLocked(assembled);
        }

        Changed?.Invoke();
        return true;
    }

    public void ReplaceCatalog(IReadOnlyList<NotificationAppInfo> apps)
    {
        lock (_lock)
        {
            ReplaceCatalogLocked(apps);
        }
        Changed?.Invoke();
    }

    public void Reset()
    {
        lock (_lock)
        {
            _knownApps.Clear();
            _pendingCatalogId = null;
            _pendingPageCount = 0;
            _pendingPages.Clear();
            SaveLocked();
        }
        Changed?.Invoke();
    }

    private void ReplaceCatalogLocked(IReadOnlyList<NotificationAppInfo> incoming)
    {
        var existingById = _knownApps.ToDictionary(a => a.AppId, StringComparer.Ordinal);
        var next = new Dictionary<string, NotificationMirrorApp>(StringComparer.Ordinal);

        foreach (var item in incoming)
        {
            if (string.IsNullOrWhiteSpace(item.AppId)) continue;
            var appName = string.IsNullOrWhiteSpace(item.AppName) ? item.AppId : item.AppName.Trim();
            string? iconFileName = null;
            if (item.IconPng is { Length: > 0 })
            {
                iconFileName = CacheIconBytes(item.IconPng);
            }
            else if (existingById.TryGetValue(item.AppId, out var prev))
            {
                iconFileName = prev.IconFileName;
            }

            next[item.AppId] = new NotificationMirrorApp
            {
                AppId = item.AppId,
                AppName = appName,
                IconFileName = iconFileName
            };
        }

        _knownApps.Clear();
        _knownApps.AddRange(next.Values);
        SaveLocked();
        CleanupUnusedIconsLocked();
    }

    public string CacheIconBytes(byte[] iconPng)
    {
        Directory.CreateDirectory(_iconsDirectory);
        var digest = Convert.ToHexString(SHA256.HashData(iconPng)).ToLowerInvariant();
        var fileName = $"{digest}.png";
        var fullPath = Path.Combine(_iconsDirectory, fileName);
        if (!File.Exists(fullPath))
        {
            var tmp = fullPath + ".tmp";
            File.WriteAllBytes(tmp, iconPng);
            File.Move(tmp, fullPath, overwrite: true);
        }
        return fileName;
    }

    private void CleanupUnusedIconsLocked()
    {
        try
        {
            var referenced = _knownApps
                .Where(a => !string.IsNullOrEmpty(a.IconFileName))
                .Select(a => a.IconFileName!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.GetFiles(_iconsDirectory, "*.png"))
            {
                var name = Path.GetFileName(file);
                if (!referenced.Contains(name))
                {
                    File.Delete(file);
                }
            }
        }
        catch
        {
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_catalogPath)) return;
            var json = File.ReadAllText(_catalogPath);
            var list = JsonSerializer.Deserialize<List<NotificationMirrorApp>>(json, JsonOptions);
            if (list is null) return;
            _knownApps.Clear();
            foreach (var app in list)
            {
                if (string.IsNullOrWhiteSpace(app.AppId)) continue;
                _knownApps.Add(app);
            }
        }
        catch
        {
        }
    }

    private void SaveLocked()
    {
        try
        {
            var tmp = _catalogPath + ".tmp";
            var json = JsonSerializer.Serialize(_knownApps, JsonOptions);
            File.WriteAllText(tmp, json);
            File.Move(tmp, _catalogPath, overwrite: true);
        }
        catch
        {
        }
    }

    private static NotificationMirrorApp Clone(NotificationMirrorApp src) => new()
    {
        AppId = src.AppId,
        AppName = src.AppName,
        IconFileName = src.IconFileName
    };
}

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkeinLink.Core.Updates;

public sealed record AppRelease(
    string Tag,
    string Version,
    Uri ReleasePageUrl,
    string? WindowsAssetName = null,
    Uri? DownloadUrl = null)
{
    public Uri PreferredUrl => DownloadUrl ?? ReleasePageUrl;
}

public enum AppUpdateStatus
{
    Available,
    UpToDate,
    NoWindowsAsset,
    NoPublishedRelease,
    RateLimited,
    Unavailable
}

public sealed record AppUpdateResult(AppUpdateStatus Status, AppRelease? Release = null, long RetryAt = 0)
{
    public static AppUpdateResult Available(AppRelease release) => new(AppUpdateStatus.Available, release);
    public static readonly AppUpdateResult UpToDate = new(AppUpdateStatus.UpToDate);
    public static AppUpdateResult NoWindowsAsset(AppRelease release) => new(AppUpdateStatus.NoWindowsAsset, release);
    public static readonly AppUpdateResult NoPublishedRelease = new(AppUpdateStatus.NoPublishedRelease);
    public static readonly AppUpdateResult Unavailable = new(AppUpdateStatus.Unavailable);
}

public static class GitHubReleases
{
    public static readonly Uri RepositoryUrl = new("https://github.com/Freed3310/skein-link-releases");
    public static readonly Uri ReleasesPageUrl = new("https://github.com/Freed3310/skein-link-releases/releases");
    public static readonly Uri LatestApiUrl = new("https://api.github.com/repos/Freed3310/skein-link-releases/releases/latest");
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    private static readonly Regex SemVerRegex = new(
        @"^[vV]?([0-9]+)\.([0-9]+)\.([0-9]+)(?:\+[0-9A-Za-z.-]+)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HttpClient SharedClient = CreateDefaultClient();

    private static HttpClient CreateDefaultClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        return client;
    }

    public static async Task<AppUpdateResult> CheckAsync(
        string installedVersion,
        HttpClient? httpClient = null,
        Uri? endpoint = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var target = endpoint ?? LatestApiUrl;
        bool allowLoopback = target.IsLoopback;
        var client = httpClient ?? SharedClient;
        using var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("SkeinLink", "1.0"));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? DefaultTimeout);

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            string? Header(string name) =>
                response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
            return EvaluateResponse((int)response.StatusCode, body, installedVersion, allowLoopback,
                Header("X-RateLimit-Remaining"), Header("Retry-After"), Header("X-RateLimit-Reset"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException or InvalidOperationException)
        {
            return AppUpdateResult.Unavailable;
        }
    }

    public static AppUpdateResult EvaluateResponse(
        int statusCode,
        string body,
        string installedVersion,
        bool allowInsecureTestUrls = false,
        string? remaining = null,
        string? retryAfter = null,
        string? reset = null)
    {
        if (statusCode == 429 || (statusCode == 403 &&
            (remaining == "0" || retryAfter != null || body.Contains("rate limit", StringComparison.OrdinalIgnoreCase))))
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long until = int.TryParse(retryAfter, out int delay) && delay > 0 ? now + delay : now + 60;
            if (remaining == "0" && long.TryParse(reset, out long epoch) && epoch > now)
                until = delay > 0 ? Math.Max(until, epoch) : epoch;
            return new AppUpdateResult(AppUpdateStatus.RateLimited, RetryAt: until);
        }
        if (statusCode == 404) return AppUpdateResult.NoPublishedRelease;
        if (statusCode != 200) return AppUpdateResult.Unavailable;
        if (string.IsNullOrWhiteSpace(body)) return AppUpdateResult.Unavailable;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return AppUpdateResult.Unavailable;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return AppUpdateResult.Unavailable;

            if (!root.TryGetProperty("tag_name", out var tagProp) || tagProp.ValueKind != JsonValueKind.String)
                return AppUpdateResult.Unavailable;
            var tag = tagProp.GetString();
            if (string.IsNullOrWhiteSpace(tag)) return AppUpdateResult.Unavailable;

            if (TryGetBool(root, "draft") || TryGetBool(root, "prerelease"))
                return AppUpdateResult.NoPublishedRelease;

            var remoteParts = ParseVersion(tag);
            var installedParts = ParseVersion(installedVersion);
            if (remoteParts is null || installedParts is null) return AppUpdateResult.Unavailable;

            var cleanVersion = NormalizeVersionString(tag);
            var releasePageUrl = BuildReleasePageUrl(root, tag, allowInsecureTestUrls);

            (string Name, Uri Url)? asset = null;
            if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                asset = FindWindowsX64Asset(assetsProp, allowInsecureTestUrls);
            }

            if (asset is null)
            {
                return AppUpdateResult.NoWindowsAsset(new AppRelease(tag, cleanVersion, releasePageUrl));
            }

            var release = new AppRelease(tag, cleanVersion, releasePageUrl, asset.Value.Name, asset.Value.Url);
            int cmp = CompareVersions(installedParts.Value, remoteParts.Value);
            return cmp < 0 ? AppUpdateResult.Available(release) : AppUpdateResult.UpToDate;
        }
    }

    public static (long Major, long Minor, long Patch)? ParseVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;
        var match = SemVerRegex.Match(version.Trim());
        if (!match.Success) return null;
        if (!long.TryParse(match.Groups[1].Value, out var major) ||
            !long.TryParse(match.Groups[2].Value, out var minor) ||
            !long.TryParse(match.Groups[3].Value, out var patch))
        {
            return null;
        }
        return (major, minor, patch);
    }

    public static int CompareVersions(
        (long Major, long Minor, long Patch) left,
        (long Major, long Minor, long Patch) right)
    {
        int c = left.Major.CompareTo(right.Major);
        if (c != 0) return c;
        c = left.Minor.CompareTo(right.Minor);
        if (c != 0) return c;
        return left.Patch.CompareTo(right.Patch);
    }

    private static string NormalizeVersionString(string tag)
    {
        var trimmed = tag.Trim().TrimStart('v', 'V');
        int plus = trimmed.IndexOf('+');
        return plus >= 0 ? trimmed[..plus] : trimmed;
    }

    private static bool TryGetBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.True;

    private static Uri BuildReleasePageUrl(JsonElement root, string tag, bool allowInsecureTestUrls)
    {
        if (root.TryGetProperty("html_url", out var htmlProp) &&
            htmlProp.ValueKind == JsonValueKind.String &&
            Uri.TryCreate(htmlProp.GetString(), UriKind.Absolute, out var parsed) &&
            IsAllowedUrl(parsed, allowInsecureTestUrls))
        {
            return parsed;
        }
        return new Uri($"{ReleasesPageUrl}/tag/{Uri.EscapeDataString(tag)}");
    }

    private static (string Name, Uri Url)? FindWindowsX64Asset(JsonElement assetsElement, bool allowInsecureTestUrls)
    {
        (int Priority, string Name, Uri Url)? best = null;

        foreach (var item in assetsElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            if (item.TryGetProperty("state", out var stateProp) &&
                stateProp.ValueKind == JsonValueKind.String &&
                !string.Equals(stateProp.GetString(), "uploaded", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!item.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String)
                continue;
            var name = nameProp.GetString();
            if (string.IsNullOrWhiteSpace(name)) continue;

            if (!item.TryGetProperty("browser_download_url", out var urlProp) || urlProp.ValueKind != JsonValueKind.String)
                continue;
            if (!Uri.TryCreate(urlProp.GetString(), UriKind.Absolute, out var url) ||
                !IsAllowedUrl(url, allowInsecureTestUrls))
            {
                continue;
            }

            var lower = name.ToLowerInvariant();
            bool isExe = lower.EndsWith(".exe", StringComparison.Ordinal);
            bool isMsi = lower.EndsWith(".msi", StringComparison.Ordinal);
            if (!isExe && !isMsi) continue;

            bool mentionsX64 = lower.Contains("x64", StringComparison.Ordinal) ||
                               lower.Contains("amd64", StringComparison.Ordinal) ||
                               lower.Contains("win64", StringComparison.Ordinal);
            bool mentionsWindows = lower.Contains("windows", StringComparison.Ordinal) ||
                                   lower.Contains("win", StringComparison.Ordinal);
            bool incompatibleArch = lower.Contains("arm64", StringComparison.Ordinal) ||
                                    lower.Contains("aarch64", StringComparison.Ordinal) ||
                                    lower.Contains("win32", StringComparison.Ordinal) ||
                                    lower.Contains("x86", StringComparison.Ordinal) ||
                                    lower.Contains("32bit", StringComparison.Ordinal);
            if (incompatibleArch && !mentionsX64) continue;

            int priority = (isExe, mentionsX64, mentionsWindows) switch
            {
                (true, true, _) => 4,
                (true, false, true) => 3,
                (true, false, false) => 2,
                (false, true, _) => 1,
                _ => 0
            };

            if (best is null || priority > best.Value.Priority)
            {
                best = (priority, name, url);
            }
        }

        return best is null ? null : (best.Value.Name, best.Value.Url);
    }

    public static bool IsAllowedUrl(Uri uri, bool allowInsecureTestUrls)
    {
        if (!uri.IsAbsoluteUri) return false;
        if (allowInsecureTestUrls && uri.IsLoopback &&
            (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return false;
        var host = uri.Host.ToLowerInvariant();
        return host == "github.com" ||
               host.EndsWith(".github.com", StringComparison.Ordinal) ||
               host == "githubusercontent.com" ||
               host.EndsWith(".githubusercontent.com", StringComparison.Ordinal);
    }
}

public sealed class AppUpdateStore
{
    private readonly Func<CancellationToken, Task<AppUpdateResult>> _fetch;
    private readonly object _lock = new();
    private readonly CancellationTokenSource _lifetimeCts = new();
    private bool _started;
    private bool _checking;
    private long _retryAt;

    public AppRelease? Available { get; private set; }
    public AppUpdateResult? Notice { get; private set; }
    public bool CheckingManually { get; private set; }
    public event Action? StateChanged;

    public AppUpdateStore(Func<CancellationToken, Task<AppUpdateResult>> fetch)
    {
        _fetch = fetch ?? throw new ArgumentNullException(nameof(fetch));
    }

    public void CheckOnLaunch()
    {
        lock (_lock)
        {
            if (_started) return;
            _started = true;
        }
        _ = RunCheckAsync(manual: false);
    }

    public void CheckManually()
    {
        _ = RunCheckAsync(manual: true);
    }

    public void DismissNotice()
    {
        bool changed;
        lock (_lock)
        {
            changed = Notice is not null;
            Notice = null;
        }
        if (changed) StateChanged?.Invoke();
    }

    public void Cancel()
    {
        try { _lifetimeCts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task RunCheckAsync(bool manual)
    {
        bool shouldNotifyStart = false;
        CancellationToken ct;
        lock (_lock)
        {
            if (_lifetimeCts.IsCancellationRequested) return;
            if (manual && !CheckingManually)
            {
                CheckingManually = true;
                shouldNotifyStart = true;
            }
            if (_checking)
            {
                if (shouldNotifyStart) goto NotifyOnly;
                return;
            }
            _checking = true;
            ct = _lifetimeCts.Token;
        }

        if (shouldNotifyStart) StateChanged?.Invoke();

        AppUpdateResult result;
        try
        {
            result = _retryAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                ? new AppUpdateResult(AppUpdateStatus.RateLimited, RetryAt: _retryAt)
                : await _fetch(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            lock (_lock)
            {
                CheckingManually = false;
                _checking = false;
            }
            return;
        }
        catch
        {
            result = AppUpdateResult.Unavailable;
        }

        lock (_lock)
        {
            _retryAt = result.RetryAt;
            bool showResult = CheckingManually;
            CheckingManually = false;
            _checking = false;

            if (result.Status == AppUpdateStatus.Available && result.Release is not null)
            {
                Available = result.Release;
                Notice = result;
            }
            else
            {
                if (result.Status is not (AppUpdateStatus.Unavailable or AppUpdateStatus.RateLimited))
                    Available = null;
                if (showResult)
                    Notice = result;
            }
        }
        StateChanged?.Invoke();
        return;

    NotifyOnly:
        StateChanged?.Invoke();
    }
}
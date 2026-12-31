namespace SkeinLink.Core.Security;

public static class LinkHandoffValidator
{
    public const int MaximumUrlLength = 4_096;

    public static bool TryNormalizeUrl(string? raw, out string normalizedUrl)
    {
        normalizedUrl = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var text = raw.Trim();
        if (text.Length > MaximumUrlLength) return false;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
        if (!uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        normalizedUrl = uri.AbsoluteUri;
        return true;
    }
}

public sealed class LinkHandoffGate
{
    private const long MaxAgeMs = 120_000;
    private const long MaxFutureSkewMs = 10_000;
    private const int MaxRememberedIds = 128;

    private readonly object _lock = new();
    private readonly Queue<string> _recentIds = new();
    private readonly HashSet<string> _seenIds = new(StringComparer.Ordinal);

    public bool Accept(string requestId, string rawUrl, long createdAtMs, long nowMs, out string normalizedUrl)
    {
        normalizedUrl = string.Empty;
        if (string.IsNullOrEmpty(requestId) || requestId.Length > 64) return false;
        if (createdAtMs < nowMs - MaxAgeMs || createdAtMs > nowMs + MaxFutureSkewMs) return false;
        if (!LinkHandoffValidator.TryNormalizeUrl(rawUrl, out normalizedUrl)) return false;

        lock (_lock)
        {
            if (_seenIds.Contains(requestId)) return false;
            if (_recentIds.Count >= MaxRememberedIds)
            {
                _seenIds.Remove(_recentIds.Dequeue());
            }
            _recentIds.Enqueue(requestId);
            _seenIds.Add(requestId);
            return true;
        }
    }
}

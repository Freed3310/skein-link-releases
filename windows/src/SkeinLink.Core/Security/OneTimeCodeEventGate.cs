namespace SkeinLink.Core.Security;

public sealed class OneTimeCodeEventGate
{
    public const long MaximumTtlMilliseconds = 5 * 60 * 1_000;
    public const long ClockSkewToleranceMilliseconds = 30 * 1_000;
    private const int MaximumRememberedRequests = 32;

    private readonly object _lock = new();
    private readonly Dictionary<string, long> _requestExpirations = new(StringComparer.Ordinal);

    public bool Accept(string code, string requestId, long createdAtMs, long expiresAtMs, long nowMs)
    {
        lock (_lock)
        {
            foreach (var key in _requestExpirations.Where(kv => kv.Value <= nowMs).Select(kv => kv.Key).ToList())
            {
                _requestExpirations.Remove(key);
            }

            if (!IsValidCode(code) ||
                string.IsNullOrEmpty(requestId) ||
                requestId.Length > 128 ||
                _requestExpirations.ContainsKey(requestId) ||
                _requestExpirations.Count >= MaximumRememberedRequests ||
                expiresAtMs <= createdAtMs ||
                expiresAtMs - createdAtMs > MaximumTtlMilliseconds ||
                createdAtMs > nowMs + ClockSkewToleranceMilliseconds ||
                expiresAtMs <= nowMs - ClockSkewToleranceMilliseconds)
            {
                return false;
            }

            _requestExpirations[requestId] = expiresAtMs;
            return true;
        }
    }

    private static bool IsValidCode(string code)
    {
        if (code.Length is < 4 or > 8) return false;
        bool hasDigit = false;
        foreach (char c in code)
        {
            if (c is >= '0' and <= '9')
            {
                hasDigit = true;
            }
            else if (c is not (>= 'A' and <= 'Z'))
            {
                return false;
            }
        }
        return hasDigit;
    }
}

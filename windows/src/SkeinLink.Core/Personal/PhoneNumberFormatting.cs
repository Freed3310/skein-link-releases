using System.Text;

namespace SkeinLink.Core.Personal;

public static class PhoneNumberFormatting
{
    public static string PhoneIdentity(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        var digits = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (c is >= '0' and <= '9') digits.Append(c);
        }
        var s = digits.ToString();
        return s.Length > 10 ? s[^10..] : s;
    }

    public static bool HasNumber(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var trimmed = raw.Trim();
        if (trimmed == "+") return false;
        foreach (char c in trimmed)
        {
            if (c is >= '0' and <= '9') return true;
        }
        return trimmed.Length > 1 && (trimmed.Contains('*') || trimmed.Contains('#'));
    }

    public static string NormalizeInput(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        var sb = new StringBuilder(raw.Length);
        bool seenPlus = false;
        foreach (char c in raw)
        {
            if (c == '+')
            {
                if (sb.Length == 0 && !seenPlus)
                {
                    sb.Append('+');
                    seenPlus = true;
                }
                continue;
            }
            if (c is (>= '0' and <= '9') or '*' or '#' or ' ' or '-' or '(' or ')')
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    public static string FormatInput(string value)
    {
        var raw = NormalizeInput(value);
        if (raw.StartsWith("+*") || raw.StartsWith("+#")) return raw[1..];
        if (raw.Contains('*') || raw.Contains('#')) return raw;
        var digits = string.Concat(raw.Where(char.IsAsciiDigit));
        if (raw.StartsWith("+7") && digits.Length is > 1 and <= 11)
        {
            var result = new StringBuilder("+7");
            for (int i = 1; i < digits.Length; i++)
            {
                if (i is 1 or 4) result.Append(' ');
                if (i is 7 or 9) result.Append('-');
                result.Append(digits[i]);
            }
            return result.ToString();
        }
        return raw.StartsWith('+') && digits.Length == 11 ? FormatForDisplay("+" + digits) : raw;
    }

    public static string FormatForDisplay(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var trimmed = raw.Trim();
        if (trimmed.Contains('*') || trimmed.Contains('#')) return trimmed;

        var digits = new StringBuilder(trimmed.Length);
        foreach (char c in trimmed)
        {
            if (c is >= '0' and <= '9') digits.Append(c);
        }
        if (digits.Length == 0) return trimmed;

        if (trimmed.Any(c => c is ' ' or '-' or '(' or ')')) return trimmed;

        var d = digits.ToString();
        bool hasPlus = trimmed.StartsWith('+');
        if (hasPlus && d.Length == 11 && d.StartsWith('7'))
        {
            return $"+7 {d[1..4]} {d[4..7]}-{d[7..9]}-{d[9..11]}";
        }
        if (hasPlus && d.Length == 11 && d.StartsWith('1'))
        {
            return $"+1 ({d[1..4]}) {d[4..7]}-{d[7..11]}";
        }
        if (!hasPlus && d.Length == 11 && (d.StartsWith('7') || d.StartsWith('8')))
        {
            return $"+7 {d[1..4]} {d[4..7]}-{d[7..9]}-{d[9..11]}";
        }
        if (hasPlus && d.Length >= 8 && d.Length <= 15)
        {
            int ccLen = d.Length switch
            {
                <= 10 => 1,
                11 => 1,
                12 => 2,
                _ => 3
            };
            var parts = new List<string> { "+" + d[..ccLen] };
            int idx = ccLen;
            while (idx < d.Length)
            {
                int take = Math.Min(idx + 4 >= d.Length ? d.Length - idx : 3, d.Length - idx);
                if (d.Length - idx == 4) take = 2;
                parts.Add(d[idx..(idx + take)]);
                idx += take;
            }
            return string.Join(' ', parts);
        }
        return trimmed;
    }

    public static string DialableNumber(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var trimmed = raw.Trim();
        var sb = new StringBuilder(trimmed.Length);
        foreach (char c in trimmed)
        {
            if (c == '+' && sb.Length == 0) sb.Append('+');
            else if (c is (>= '0' and <= '9') or '*' or '#') sb.Append(c);
        }
        return sb.ToString();
    }
}

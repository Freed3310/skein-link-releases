using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkeinLink.Core.Clipboard;

public static class ClipboardLimits
{
    public const int MaximumClipboardImageBytes = 5 * 1024 * 1024;
    public static readonly int[] AllowedHistoryLimits = [10, 20, 50];
    public const int DefaultHistoryLimit = 20;
}

public enum ClipboardHistorySource
{
    Local,
    Remote
}

public enum ClipboardContentKind
{
    Text,
    Image,
    Code,
    Link,
    Email,
    VerificationCode
}

public abstract record ClipboardContent
{
    public sealed record Text(string Value) : ClipboardContent;

    public sealed record Image(byte[] Data, string MimeType) : ClipboardContent
    {
        public bool Equals(Image? other)
        {
            if (other is null) return false;
            if (ReferenceEquals(this, other)) return true;
            return string.Equals(MimeType, other.MimeType, StringComparison.OrdinalIgnoreCase) &&
                   Data.AsSpan().SequenceEqual(other.Data);
        }

        public override int GetHashCode()
        {
            var hc = new HashCode();
            hc.Add(MimeType, StringComparer.OrdinalIgnoreCase);
            hc.Add(Data.Length);
            int sample = Math.Min(Data.Length, 32);
            for (int i = 0; i < sample; i++) hc.Add(Data[i]);
            return hc.ToHashCode();
        }
    }
}

public static partial class ClipboardContentClassifier
{
    private static readonly Regex[] CodePatterns =
    [
        new(@"\A#!\s*/(?:usr|bin|opt)/[^\n]+\n", RegexOptions.Compiled),
        new(@"(?m)^\s*(?:(?:public|private|protected|internal|static|export|async|suspend|override)\s+)*(?:func|fun|function|def)\s+[\w$]+\s*\(", RegexOptions.Compiled),
        new(@"(?m)^\s*(?:(?:public|private|export|data|sealed|open|final)\s+)*(?:class|struct|enum|interface|object|protocol|extension)\s+\w+[^\n]*[{:](?:\s|$)", RegexOptions.Compiled),
        new(@"(?m)^\s*(?:(?:public|private|export|static)\s+)*(?:const|let|var|val)\s+[\w$]+(?:\s*:\s*[^=\n]+)?\s*=", RegexOptions.Compiled),
        new(@"(?m)^\s*(?:from\s+\w+(?:\.\w+)*\s+import\s+[\w*, ]+|import\s+(?:[\w.*]+(?:\s+as\s+\w+)?|[\w{},* ]+\s+from\s+['""][^'""]+['""]|['""][^'""]+['""]))\s*;?\s*$", RegexOptions.Compiled),
        new(@"(?m)^\s*#\s*(?:include\s*[<\x22]|define\s+\w+\s+)", RegexOptions.Compiled),
        new(@"(?m)^\s*(?:(?:public|private|static|final)\s+)*(?:void|int|float|double|bool|boolean|string|String)\s+\w+\s*\([^\n]*\)\s*\{", RegexOptions.Compiled),
        new(@"\A(?:[\w$]+\.)*[\w$]+\s*\([^\n]*(?:['""]|\{|\[)[\s\S]*\)\s*;?\z", RegexOptions.Compiled),
        new(@"(?m)^\s*(?:if|for|while|switch|catch)\s*\([^\n]+\)\s*\{", RegexOptions.Compiled),
        new(@"(?m)^\s*(?:if|for|while|elif|with)\s+[^\n]+:\s*(?:\n|$)", RegexOptions.Compiled),
        new(@"(?s)\A\s*(?:<!DOCTYPE\s+html[^>]*>\s*)?<([A-Za-z][\w:-]*)(?:\s[^>]*)?>.*</\1\s*>\s*\z", RegexOptions.Compiled),
        new(@"(?s)\A\s*<[A-Za-z][\w:-]*(?:\s[^>]*)?/\s*>\s*\z", RegexOptions.Compiled),
        new(@"(?s)\A\s*[.#][\w-]+[^{}]*\{\s*[\w-]+\s*:[^{}]+;\s*\}\s*\z", RegexOptions.Compiled),
        new(@"(?is)\A\s*(?:SELECT\s+(?:\*|[\w., ]+)\s+FROM\s+\w+[^\n]*;|INSERT\s+INTO\s+\w+\s*[\s\S]+\bVALUES\s*\(|UPDATE\s+\w+\s+SET\s+\w+\s*=|DELETE\s+FROM\s+\w+\s+WHERE\s+|CREATE\s+TABLE\s+\w+\s*\()", RegexOptions.Compiled),
        new(@"(?m)^\s*(?:curl\s+(?:-\S+\s+)*(?:https?://|['""]https?://)|git\s+(?:status|diff|log|clone|checkout|commit|push|pull)\b|(?:npm|pnpm|yarn)\s+(?:run|install|add|test|build)\b)", RegexOptions.Compiled),
    ];

    private static readonly Regex EmailPattern = new(
        @"^[^@\s]+@[^@\s]+\.[^@\s]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static ClipboardContentKind Classify(string text, bool isImage, bool isOneTimeCode)
    {
        if (isImage) return ClipboardContentKind.Image;
        if (isOneTimeCode) return ClipboardContentKind.VerificationCode;

        var value = text.Trim();
        if (value.Length == 0) return ClipboardContentKind.Text;

        if (value.Length <= 16_384 && !value.Contains('\n') && !value.Contains('\r'))
        {
            if (EmailPattern.IsMatch(value))
                return ClipboardContentKind.Email;

            if (value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && value.Length > 7)
                return ClipboardContentKind.Link;

            if (!value.Any(char.IsWhiteSpace) &&
                Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                !string.IsNullOrEmpty(uri.Host) &&
                (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
                 uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                 uri.Scheme.Equals("ftp", StringComparison.OrdinalIgnoreCase)))
            {
                return ClipboardContentKind.Link;
            }
        }

        if (IsProgramCode(value)) return ClipboardContentKind.Code;
        return ClipboardContentKind.Text;
    }

    private static bool IsProgramCode(string value)
    {
        if (value.StartsWith("```", StringComparison.Ordinal) &&
            value.EndsWith("```", StringComparison.Ordinal) &&
            value.Contains('\n'))
        {
            return true;
        }

        if (((value.StartsWith('{') && value.EndsWith('}')) || (value.StartsWith('[') && value.EndsWith(']'))) &&
            value.Length <= 65_536)
        {
            try
            {
                using var _ = JsonDocument.Parse(value);
                return true;
            }
            catch
            {
            }
        }

        var sample = value.Length > 8_192 ? value[..8_192] : value;
        foreach (var pattern in CodePatterns)
        {
            if (pattern.IsMatch(sample)) return true;
        }
        return false;
    }
}

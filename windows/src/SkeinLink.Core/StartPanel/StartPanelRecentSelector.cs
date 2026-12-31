using System.Text;
using SkeinLink.Core.Clipboard;
using SkeinLink.Core.Files;

namespace SkeinLink.Core.StartPanel;

public enum StartPanelRecentKind
{
    CopiedText,
    CopiedImage,
    ReceivedFile
}

public sealed record StartPanelRecentItem(
    string StableId,
    StartPanelRecentKind Kind,
    string SourceId,
    long TimestampMs,
    string SingleLineTitle,
    ClipboardHistorySource? ClipboardSource = null,
    string? FileMimeType = null,
    string? FileLocalPath = null);

public static class StartPanelRecentSelector
{
    public const int DefaultMaxItems = 3;
    private const int MaxSnippetLength = 240;

    public static string MakeClipboardStableId(string eventId) => $"clipboard:{eventId}";
    public static string MakeFileStableId(string transferId) => $"file:{transferId}";

    public static IReadOnlyList<StartPanelRecentItem> Select(
        IReadOnlyList<ClipboardHistoryEntry> clipboardEntries,
        IReadOnlyList<FileTransferItem> fileTransfers,
        StartPanelVisibilityOptions visibility,
        bool isPaired,
        string? currentPeerId,
        long pairEpochMs = 0,
        int maxItems = DefaultMaxItems)
    {
        if (!visibility.Enabled || !isPaired || string.IsNullOrWhiteSpace(currentPeerId) || maxItems <= 0 || !visibility.HasAnyRecentSource)
            return [];

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var merged = new List<StartPanelRecentItem>();

        if (visibility.ShowRecentCopiedText || visibility.ShowRecentCopiedImages)
        {
            foreach (var entry in clipboardEntries)
            {
                if (!(entry.IsImage ? visibility.ShowRecentCopiedImages : visibility.ShowRecentCopiedText)) continue;
                if (!IsEligibleClipboardEntry(entry, currentPeerId, pairEpochMs)) continue;
                string stableId = MakeClipboardStableId(entry.EventId);
                if (!seen.Add(stableId)) continue;
                merged.Add(new StartPanelRecentItem(
                    StableId: stableId,
                    Kind: entry.IsImage ? StartPanelRecentKind.CopiedImage : StartPanelRecentKind.CopiedText,
                    SourceId: entry.EventId,
                    TimestampMs: entry.Timestamp,
                    SingleLineTitle: entry.IsImage ? string.Empty : FormatSingleLineSnippet(entry.Text),
                    ClipboardSource: entry.Source));
            }
        }

        if (visibility.ShowRecentReceivedFiles)
        {
            foreach (var item in fileTransfers)
            {
                if (!IsEligibleReceivedFile(item, currentPeerId, pairEpochMs)) continue;
                string stableId = MakeFileStableId(item.Id);
                if (!seen.Add(stableId)) continue;
                merged.Add(new StartPanelRecentItem(
                    StableId: stableId,
                    Kind: StartPanelRecentKind.ReceivedFile,
                    SourceId: item.Id,
                    TimestampMs: item.Timestamp.ToUnixTimeMilliseconds(),
                    SingleLineTitle: item.FileName.Trim(),
                    FileMimeType: item.MimeType,
                    FileLocalPath: item.LocalPath));
            }
        }

        merged.Sort(static (a, b) =>
        {
            int cmp = b.TimestampMs.CompareTo(a.TimestampMs);
            if (cmp != 0) return cmp;
            return StringComparer.Ordinal.Compare(a.StableId, b.StableId);
        });

        if (merged.Count > maxItems)
            return merged.GetRange(0, maxItems);
        return merged;
    }

    public static ClipboardHistoryEntry? TryResolveClipboardEntry(
        IReadOnlyList<ClipboardHistoryEntry> clipboardEntries,
        string sourceId,
        StartPanelVisibilityOptions visibility,
        bool isPaired,
        string? currentPeerId,
        long pairEpochMs = 0)
    {
        if (!visibility.Enabled || !isPaired || string.IsNullOrWhiteSpace(currentPeerId) || string.IsNullOrEmpty(sourceId))
            return null;

        foreach (var entry in clipboardEntries)
        {
            if (string.Equals(entry.EventId, sourceId, StringComparison.Ordinal) &&
                (entry.IsImage ? visibility.ShowRecentCopiedImages : visibility.ShowRecentCopiedText) &&
                IsEligibleClipboardEntry(entry, currentPeerId, pairEpochMs))
            {
                return entry;
            }
        }
        return null;
    }

    public static FileTransferItem? TryResolveReceivedFile(
        IReadOnlyList<FileTransferItem> fileTransfers,
        string sourceId,
        StartPanelVisibilityOptions visibility,
        bool isPaired,
        string? currentPeerId,
        long pairEpochMs = 0)
    {
        if (!visibility.Enabled || !isPaired || string.IsNullOrWhiteSpace(currentPeerId) || !visibility.ShowRecentReceivedFiles || string.IsNullOrEmpty(sourceId))
            return null;

        foreach (var item in fileTransfers)
        {
            if (string.Equals(item.Id, sourceId, StringComparison.Ordinal) &&
                IsEligibleReceivedFile(item, currentPeerId, pairEpochMs))
            {
                return item;
            }
        }
        return null;
    }

    public static bool IsEligibleClipboardEntry(
        ClipboardHistoryEntry entry,
        string? currentPeerId,
        long pairEpochMs = 0)
    {
        if (string.IsNullOrWhiteSpace(entry.EventId)) return false;
        if (entry.IsOneTimeCode) return false;
        if (entry.ContentKind == ClipboardContentKind.VerificationCode) return false;
        if (entry.EventId.StartsWith("otp:", StringComparison.OrdinalIgnoreCase)) return false;
        if (entry.IsImage ? string.IsNullOrWhiteSpace(entry.ImageFileName) : string.IsNullOrWhiteSpace(entry.Text)) return false;

        if (entry.Source == ClipboardHistorySource.Remote)
        {
            if (!MatchesCurrentPeer(entry.PeerId, currentPeerId, pairEpochMs))
                return false;
        }
        return true;
    }

    public static bool IsEligibleReceivedFile(
        FileTransferItem item,
        string? currentPeerId,
        long pairEpochMs = 0)
    {
        if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.FileName))
            return false;
        if (item.Direction != FileTransferDirection.Received)
            return false;
        if (item.State != FileTransferState.Completed)
            return false;

        if (string.Equals(item.MimeType, SyncFolderConstants.PackageMime, StringComparison.OrdinalIgnoreCase) ||
            item.FileName.EndsWith(SyncFolderConstants.PackageExtension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (item.Id.StartsWith("staged:", StringComparison.OrdinalIgnoreCase) ||
            item.Id.StartsWith("explorer-", StringComparison.OrdinalIgnoreCase) ||
            item.Id.StartsWith("preview:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(item.LocalPath) && IsInternalServicePath(item.LocalPath))
            return false;

        if (!MatchesCurrentPeer(item.PeerId, currentPeerId, pairEpochMs))
            return false;

        return true;
    }

    private static bool MatchesCurrentPeer(
        string? entryPeerId,
        string? currentPeerId,
        long pairEpochMs)
    {
        if (!string.IsNullOrWhiteSpace(entryPeerId))
        {
            return !string.IsNullOrWhiteSpace(currentPeerId) &&
                   string.Equals(entryPeerId, currentPeerId, StringComparison.OrdinalIgnoreCase);
        }

        return pairEpochMs == 0 && !string.IsNullOrWhiteSpace(currentPeerId);
    }

    private static bool IsInternalServicePath(string path)
    {
        string normalized = path.Replace('/', '\\');
        return normalized.Contains(@"\PreviewCache\", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains(@"\MediaImport\Staging\", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains(@"\SyncIncoming\", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains(@"\ExplorerStaging\", StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatSingleLineSnippet(string rawText)
    {
        if (string.IsNullOrEmpty(rawText)) return string.Empty;

        var sb = new StringBuilder(Math.Min(rawText.Length, MaxSnippetLength));
        bool previousSpace = true;
        for (int i = 0; i < rawText.Length && sb.Length < MaxSnippetLength; i++)
        {
            char ch = rawText[i];
            if (ch is '\r' or '\n' or '\t' || char.IsWhiteSpace(ch))
            {
                if (!previousSpace)
                {
                    sb.Append(' ');
                    previousSpace = true;
                }
            }
            else if (!char.IsControl(ch))
            {
                sb.Append(ch);
                previousSpace = false;
            }
        }
        return sb.ToString().Trim();
    }
}

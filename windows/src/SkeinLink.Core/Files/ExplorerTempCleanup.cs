namespace SkeinLink.Core.Files;

public sealed record TempCleanupReport(
    int DeletedStagingFiles,
    int DeletedPreviewFiles,
    int DeletedEmptyDirectories,
    int CleanedOldExplorerRoots,
    int PrunedLedgerEntries,
    int PrunedJournalEntries,
    int RetainedProtectedItems,
    IReadOnlyList<string> RetainedReasons);

public static class ExplorerTempCleanup
{
    public static readonly TimeSpan PreviewRetention = TimeSpan.FromHours(24);
    public static readonly TimeSpan ExplorerRetention = TimeSpan.FromDays(7);
    public static readonly TimeSpan DefaultLedgerRetention = TimeSpan.FromDays(30);
    public static readonly TimeSpan StaleTempFileRetention = TimeSpan.FromMinutes(10);

    public static TempCleanupReport Run(
        string dataDirectory,
        FileTransferLedger uploadLedger,
        ExplorerTransferJournal journal,
        IReadOnlySet<string> activeTransferIds,
        string? activeExplorerFolder = null,
        Func<string, (bool RemovedRoot, int RetainedCount, string? Reason)>? cleanOldExplorerRoot = null,
        TimeProvider? timeProvider = null,
        bool isStartup = false)
    {
        var time = timeProvider ?? TimeProvider.System;
        var now = time.GetUtcNow();
        int deletedStaging = 0;
        int deletedPreview = 0;
        int deletedEmptyDirs = 0;
        int cleanedRoots = 0;
        int retained = 0;
        var reasons = new List<string>();

        var prunedJournal = journal.PruneExpired(activeTransferIds, ExplorerRetention);
        foreach (var expired in prunedJournal)
        {
            if (TrySafeDeleteOwnedFile(expired.RetainedSourcePath, journal.StagingDirectory, reasons, ref retained))
                deletedStaging++;
            if (TrySafeDeleteOwnedFile(expired.StagingPath, Path.Combine(dataDirectory, "PreviewCache"), reasons, ref retained))
                deletedStaging++;
        }

        var prunedLedger = uploadLedger.PruneExpired(activeTransferIds, ExplorerRetention, DefaultLedgerRetention);
        foreach (var expired in prunedLedger)
        {
            if (TrySafeDeleteOwnedFile(expired.TemporaryPath, Path.Combine(dataDirectory, "PreviewCache"), reasons, ref retained))
                deletedStaging++;
        }

        var journalEntries = journal.AllTransfers().ToDictionary(t => t.TransferId, StringComparer.Ordinal);
        var ledgerEntries = uploadLedger.AllEntries().ToDictionary(e => e.TransferId, StringComparer.Ordinal);

        CleanExplorerStaging(
            journal.StagingDirectory,
            journalEntries,
            activeTransferIds,
            now,
            isStartup,
            ref deletedStaging,
            ref retained,
            reasons);

        CleanPreviewCache(
            Path.Combine(dataDirectory, "PreviewCache"),
            ledgerEntries,
            journalEntries,
            activeTransferIds,
            now,
            ref deletedStaging,
            ref deletedPreview,
            ref deletedEmptyDirs,
            ref retained,
            reasons);

        CleanMediaImportStaging(
            Path.Combine(dataDirectory, "MediaImport", "Staging"),
            ledgerEntries,
            activeTransferIds,
            now,
            ref deletedStaging,
            ref deletedEmptyDirs,
            ref retained,
            reasons);

        CleanOrphanedJsonTemps(dataDirectory, now, isStartup, ref deletedStaging, ref retained, reasons);

        var explorerRoot = Path.Combine(dataDirectory, "Explorer");
        if (cleanOldExplorerRoot is not null && Directory.Exists(explorerRoot) && !IsReparsePoint(explorerRoot))
        {
            foreach (var candidate in SafeEnumerateDirectories(explorerRoot))
            {
                if (!string.IsNullOrEmpty(activeExplorerFolder) &&
                    string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(activeExplorerFolder), StringComparison.OrdinalIgnoreCase))
                    continue;
                var outcome = cleanOldExplorerRoot(candidate);
                if (outcome.RemovedRoot) cleanedRoots++;
                if (outcome.RetainedCount > 0)
                {
                    retained += outcome.RetainedCount;
                    if (!string.IsNullOrEmpty(outcome.Reason)) reasons.Add(outcome.Reason);
                }
            }
        }

        return new TempCleanupReport(
            deletedStaging,
            deletedPreview,
            deletedEmptyDirs,
            cleanedRoots,
            prunedLedger.Count,
            prunedJournal.Count,
            retained,
            reasons);
    }

    public static bool TryDeleteEmptyDirectory(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath)) return false;
        try
        {
            if (IsReparsePoint(directoryPath)) return false;
            if (Directory.EnumerateFileSystemEntries(directoryPath).Any()) return false;
            Directory.Delete(directoryPath, recursive: false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TrySafeDeleteRegularFile(string path, List<string> reasons, ref int retained)
    {
        if (!File.Exists(path)) return false;
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                retained++;
                reasons.Add($"skipped_reparse_or_dir:{Path.GetFileName(path)}");
                return false;
            }
            using (var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            retained++;
            reasons.Add($"locked_or_denied:{Path.GetFileName(path)}");
            return false;
        }
    }

    private static void CleanExplorerStaging(
        string stagingDir,
        Dictionary<string, ExplorerTransferRecord> journalEntries,
        IReadOnlySet<string> activeTransferIds,
        DateTimeOffset now,
        bool isStartup,
        ref int deletedStaging,
        ref int retained,
        List<string> reasons)
    {
        if (!Directory.Exists(stagingDir) || IsReparsePoint(stagingDir)) return;
        foreach (var file in SafeEnumerateFiles(stagingDir))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".src.tmp", StringComparison.OrdinalIgnoreCase))
            {
                var id = name[..^".src.tmp".Length];
                if (activeTransferIds.Contains(id)) continue;
                var age = now - new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
                if (isStartup || age >= StaleTempFileRetention)
                {
                    if (TrySafeDeleteRegularFile(file, reasons, ref retained)) deletedStaging++;
                }
                continue;
            }
            if (!name.EndsWith(".src", StringComparison.OrdinalIgnoreCase)) continue;
            var transferId = name[..^".src".Length];
            if (activeTransferIds.Contains(transferId)) continue;
            if (journalEntries.TryGetValue(transferId, out var rec) && rec.IsResumable)
                continue; // Protected resumable upload source!
            if (TrySafeDeleteRegularFile(file, reasons, ref retained)) deletedStaging++;
        }
    }

    private static void CleanPreviewCache(
        string previewCacheDir,
        Dictionary<string, FileTransferLedgerEntry> ledgerEntries,
        Dictionary<string, ExplorerTransferRecord> journalEntries,
        IReadOnlySet<string> activeTransferIds,
        DateTimeOffset now,
        ref int deletedStaging,
        ref int deletedPreview,
        ref int deletedEmptyDirs,
        ref int retained,
        List<string> reasons)
    {
        if (!Directory.Exists(previewCacheDir) || IsReparsePoint(previewCacheDir)) return;
        foreach (var subDir in SafeEnumerateDirectories(previewCacheDir))
        {
            if (IsReparsePoint(subDir))
            {
                retained++;
                reasons.Add($"skipped_reparse_dir:{Path.GetFileName(subDir)}");
                continue;
            }
            string id = Path.GetFileName(subDir);
            if (activeTransferIds.Contains(id)) continue;

            ledgerEntries.TryGetValue(id, out var ledger);
            journalEntries.TryGetValue(id, out var journal);

            bool keepForResume =
                (journal is not null && (journal.IsResumable || (journal.State == ExplorerTransferState.Completed && !journal.DeliveredToExplorer))) ||
                (ledger is { State: FileTransferLedgerState.Partial or FileTransferLedgerState.Publishing });

            if (keepForResume) continue;

            var dirAge = now - new DateTimeOffset(Directory.GetLastWriteTimeUtc(subDir), TimeSpan.Zero);
            bool deleteFiles = false;
            bool isPreview = ledger?.Purpose == BrowserUploadPurpose.Preview;

            if (ledger is { Purpose: BrowserUploadPurpose.Explorer, State: FileTransferLedgerState.Completed or FileTransferLedgerState.Cancelled or FileTransferLedgerState.Failed })
            {
                deleteFiles = true;
            }
            else if (journal is { Direction: ExplorerTransferDirection.AndroidToWindows, State: ExplorerTransferState.Cancelled or ExplorerTransferState.Failed } or
                     { Direction: ExplorerTransferDirection.AndroidToWindows, State: ExplorerTransferState.Completed, DeliveredToExplorer: true })
            {
                deleteFiles = true;
            }
            else if (isPreview && ledger?.State is FileTransferLedgerState.Completed or FileTransferLedgerState.Cancelled or FileTransferLedgerState.Failed)
            {
                deleteFiles = ledger.State != FileTransferLedgerState.Completed || (now - ledger.UpdatedAtUtc) >= PreviewRetention;
            }
            else if (ledger is null && journal is null && dirAge >= PreviewRetention)
            {
                deleteFiles = true;
            }

            if (deleteFiles)
            {
                foreach (var file in SafeEnumerateFiles(subDir))
                {
                    if (TrySafeDeleteRegularFile(file, reasons, ref retained))
                    {
                        if (isPreview) deletedPreview++;
                        else deletedStaging++;
                    }
                }
            }

            if (TryDeleteEmptyDirectory(subDir)) deletedEmptyDirs++;
        }
    }

    private static void CleanMediaImportStaging(
        string mediaStagingDir,
        Dictionary<string, FileTransferLedgerEntry> ledgerEntries,
        IReadOnlySet<string> activeTransferIds,
        DateTimeOffset now,
        ref int deletedStaging,
        ref int deletedEmptyDirs,
        ref int retained,
        List<string> reasons)
    {
        if (!Directory.Exists(mediaStagingDir) || IsReparsePoint(mediaStagingDir)) return;
        foreach (var subDir in SafeEnumerateDirectories(mediaStagingDir))
        {
            if (IsReparsePoint(subDir)) continue;
            string id = Path.GetFileName(subDir);
            if (activeTransferIds.Contains(id)) continue;
            ledgerEntries.TryGetValue(id, out var ledger);
            if (ledger is { State: FileTransferLedgerState.Partial or FileTransferLedgerState.Publishing })
                continue;
            var age = now - new DateTimeOffset(Directory.GetLastWriteTimeUtc(subDir), TimeSpan.Zero);
            if (ledger is { State: FileTransferLedgerState.Cancelled or FileTransferLedgerState.Failed } || age >= PreviewRetention)
            {
                foreach (var file in SafeEnumerateFiles(subDir))
                {
                    if (TrySafeDeleteRegularFile(file, reasons, ref retained)) deletedStaging++;
                }
            }
            if (TryDeleteEmptyDirectory(subDir)) deletedEmptyDirs++;
        }
    }

    private static void CleanOrphanedJsonTemps(
        string dataDirectory,
        DateTimeOffset now,
        bool isStartup,
        ref int deletedStaging,
        ref int retained,
        List<string> reasons)
    {
        if (!Directory.Exists(dataDirectory) || IsReparsePoint(dataDirectory)) return;
        foreach (var file in SafeEnumerateFiles(dataDirectory))
        {
            var name = Path.GetFileName(file);
            if (!name.EndsWith(".json.tmp", StringComparison.OrdinalIgnoreCase)) continue;
            var age = now - new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
            if (isStartup || age >= StaleTempFileRetention)
            {
                if (TrySafeDeleteRegularFile(file, reasons, ref retained)) deletedStaging++;
            }
        }
    }

    private static bool TrySafeDeleteOwnedFile(
        string? filePath,
        string allowedRoot,
        List<string> reasons,
        ref int retained)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;
        string fullFile = Path.GetFullPath(filePath);
        string fullRoot = Path.GetFullPath(allowedRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullFile.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            retained++;
            reasons.Add($"outside_owned_root:{Path.GetFileName(fullFile)}");
            return false;
        }
        bool deleted = TrySafeDeleteRegularFile(fullFile, reasons, ref retained);
        if (deleted) TryDeleteEmptyDirectory(Path.GetDirectoryName(fullFile));
        return deleted;
    }

    public static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string path)
    {
        try { return Directory.EnumerateDirectories(path).ToList(); }
        catch { return []; }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string path)
    {
        try { return Directory.EnumerateFiles(path).ToList(); }
        catch { return []; }
    }
}

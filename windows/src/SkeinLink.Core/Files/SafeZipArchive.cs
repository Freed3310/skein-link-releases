using System.IO.Compression;
using System.Text;

namespace SkeinLink.Core.Files;

public sealed record ZipArchiveLimits(
    int MaximumEntries = 10_000,
    int MaximumDepth = 32,
    ulong MaximumExpandedBytes = 20UL * 1024 * 1024 * 1024,
    ulong MaximumEntryBytes = 8UL * 1024 * 1024 * 1024,
    ulong MaximumCompressionRatio = 1_000);

public sealed class InvalidFolderArchiveException : Exception
{
    public InvalidFolderArchiveException(string message) : base(message) { }
}

public static class SafeZipArchive
{
    private const uint EndSignature = 0x0605_4B50;
    private const uint CentralSignature = 0x0201_4B50;
    private const uint LocalSignature = 0x0403_4B50;

    public static void Validate(string archivePath, ZipArchiveLimits? limits = null)
    {
        limits ??= new ZipArchiveLimits();
        if (!File.Exists(archivePath))
            throw new InvalidFolderArchiveException("Archive file does not exist.");

        byte[] data = File.ReadAllBytes(archivePath);
        Validate(data, limits);
    }

    public static void Validate(ReadOnlySpan<byte> data, ZipArchiveLimits? limits = null)
    {
        limits ??= new ZipArchiveLimits();
        int endOffset = FindEndRecord(data)
            ?? throw new InvalidFolderArchiveException("ZIP end-of-central-directory record not found.");

        ushort disk = Read16(data, endOffset + 4);
        ushort centralDisk = Read16(data, endOffset + 6);
        ushort entriesOnDisk = Read16(data, endOffset + 8);
        ushort entryCount = Read16(data, endOffset + 10);
        uint centralSize = Read32(data, endOffset + 12);
        uint centralOffset = Read32(data, endOffset + 16);

        if (disk != 0 || centralDisk != 0 || entriesOnDisk != entryCount ||
            entryCount == ushort.MaxValue || centralSize == uint.MaxValue || centralOffset == uint.MaxValue ||
            entryCount > limits.MaximumEntries ||
            (ulong)centralOffset + centralSize != (ulong)endOffset)
        {
            throw new InvalidFolderArchiveException("Invalid ZIP central directory metadata.");
        }

        int cursor = (int)centralOffset;
        ulong expandedBytes = 0;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < entryCount; i++)
        {
            if (Read32(data, cursor) != CentralSignature)
                throw new InvalidFolderArchiveException("Invalid central directory entry signature.");

            ushort versionMadeBy = Read16(data, cursor + 4);
            ushort flags = Read16(data, cursor + 8);
            ushort method = Read16(data, cursor + 10);
            ulong compressed = Read32(data, cursor + 20);
            ulong expanded = Read32(data, cursor + 24);
            int nameLength = Read16(data, cursor + 28);
            int extraLength = Read16(data, cursor + 30);
            int commentLength = Read16(data, cursor + 32);
            uint externalAttributes = Read32(data, cursor + 38);
            int localOffset = checked((int)Read32(data, cursor + 42));

            var nameBytes = Slice(data, cursor + 46, nameLength);
            string path;
            try
            {
                path = Encoding.UTF8.GetString(nameBytes);
            }
            catch
            {
                throw new InvalidFolderArchiveException("Entry path is not valid UTF-8.");
            }

            if ((flags & 0x0001) != 0 ||
                (method != 0 && method != 8) ||
                compressed == uint.MaxValue ||
                expanded == uint.MaxValue ||
                expanded > limits.MaximumEntryBytes ||
                CompressionRatio(expanded, compressed) > limits.MaximumCompressionRatio ||
                !IsSafePath(path, limits.MaximumDepth) ||
                !paths.Add(path) ||
                !IsOrdinaryEntry(versionMadeBy, externalAttributes, path))
            {
                throw new InvalidFolderArchiveException($"Rejected unsafe ZIP entry: {path}");
            }

            if (expandedBytes > limits.MaximumExpandedBytes - expanded)
                throw new InvalidFolderArchiveException("ZIP expanded size exceeds limit.");
            expandedBytes += expanded;

            ValidateLocalHeader(data, localOffset, nameBytes, compressed);
            cursor += 46 + nameLength + extraLength + commentLength;
        }

        if (cursor != endOffset)
            throw new InvalidFolderArchiveException("Central directory size mismatch.");
    }

    public static void ExtractValidated(
        string archivePath,
        string destinationDirectory,
        ZipArchiveLimits? limits = null,
        Func<bool>? shouldContinue = null)
    {
        limits ??= new ZipArchiveLimits();
        Validate(archivePath, limits);

        string destFull = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(destFull);
        string destPrefix = destFull.EndsWith(Path.DirectorySeparatorChar)
            ? destFull
            : destFull + Path.DirectorySeparatorChar;

        using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);

        ulong totalExtracted = 0;
        var buffer = new byte[64 * 1024];

        foreach (var entry in archive.Entries)
        {
            if (shouldContinue is not null && !shouldContinue())
                throw new OperationCanceledException("Folder archive extraction cancelled.");

            string normalized = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            string targetFull = Path.GetFullPath(Path.Combine(destFull, normalized));
            if (!targetFull.StartsWith(destPrefix, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(targetFull, destFull, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidFolderArchiveException("ZIP entry escapes destination directory.");
            }

            if (entry.FullName.EndsWith('/'))
            {
                Directory.CreateDirectory(targetFull);
                continue;
            }

            string? parent = Path.GetDirectoryName(targetFull);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            using var src = entry.Open();
            using var dst = new FileStream(targetFull, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            ulong entryExtracted = 0;
            int read;
            while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (shouldContinue is not null && !shouldContinue())
                    throw new OperationCanceledException("Folder archive extraction cancelled.");
                entryExtracted += (ulong)read;
                totalExtracted += (ulong)read;
                if (entryExtracted > limits.MaximumEntryBytes || totalExtracted > limits.MaximumExpandedBytes)
                    throw new InvalidFolderArchiveException("ZIP decompressed stream exceeded limits.");
                dst.Write(buffer, 0, read);
            }
        }
    }

    private static int? FindEndRecord(ReadOnlySpan<byte> data)
    {
        if (data.Length < 22) return null;
        int first = Math.Max(0, data.Length - 65_557);
        for (int offset = data.Length - 22; offset >= first; offset--)
        {
            if (Read32(data, offset) != EndSignature) continue;
            ushort commentLength = Read16(data, offset + 20);
            if (offset + 22 + commentLength == data.Length) return offset;
        }
        return null;
    }

    private static void ValidateLocalHeader(
        ReadOnlySpan<byte> data,
        int offset,
        ReadOnlySpan<byte> centralName,
        ulong compressedBytes)
    {
        if (Read32(data, offset) != LocalSignature)
            throw new InvalidFolderArchiveException("Invalid local header signature.");
        int nameLength = Read16(data, offset + 26);
        int extraLength = Read16(data, offset + 28);
        var localName = Slice(data, offset + 30, nameLength);
        long payloadOffset = (long)offset + 30 + nameLength + extraLength;
        if (!localName.SequenceEqual(centralName) ||
            payloadOffset > data.Length ||
            compressedBytes > (ulong)(data.Length - payloadOffset))
        {
            throw new InvalidFolderArchiveException("Local header does not match central directory.");
        }
    }

    private static bool IsSafePath(string path, int maximumDepth)
    {
        if (string.IsNullOrEmpty(path) ||
            path.StartsWith('/') ||
            path.Contains('\\') ||
            path.Contains('\0'))
        {
            return false;
        }

        string trimmed = path.EndsWith('/') ? path[..^1] : path;
        if (trimmed.Length == 0) return false;
        var parts = trimmed.Split('/');
        if (parts.Length > maximumDepth) return false;

        foreach (var part in parts)
        {
            if (part.Length == 0 || part is "." or "..") return false;
            if (part.Contains(':')) return false;
        }
        return true;
    }

    private static bool IsOrdinaryEntry(ushort versionMadeBy, uint externalAttributes, string path)
    {
        int host = versionMadeBy >> 8;
        if (host != 3) return true; // Non-UNIX origin.
        ushort mode = (ushort)(externalAttributes >> 16);
        ushort fileType = (ushort)(mode & 0xF000);
        if (path.EndsWith('/')) return fileType == 0 || fileType == 0x4000;
        return fileType == 0 || fileType == 0x8000;
    }

    private static ulong CompressionRatio(ulong expanded, ulong compressed)
    {
        if (expanded == 0) return 0;
        if (compressed == 0) return ulong.MaxValue;
        return (expanded + compressed - 1) / compressed;
    }

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> data, int offset, int count)
    {
        if (offset < 0 || count < 0 || offset > data.Length || count > data.Length - offset)
            throw new InvalidFolderArchiveException("Truncated ZIP structure.");
        return data.Slice(offset, count);
    }

    private static ushort Read16(ReadOnlySpan<byte> data, int offset)
    {
        var b = Slice(data, offset, 2);
        return (ushort)(b[0] | (b[1] << 8));
    }

    private static uint Read32(ReadOnlySpan<byte> data, int offset)
    {
        var b = Slice(data, offset, 4);
        return (uint)(b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24));
    }
}

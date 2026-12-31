using System.Text;

namespace SkeinLink.Core.Files;

public sealed class MismatchedMediaException : Exception
{
    public MismatchedMediaException(string message) : base(message) { }
}

public static class MediaFileValidator
{
    public const long MaxScannedPdfBytes = 100L * 1024 * 1024;

    private static readonly HashSet<string> VideoBrands = new(StringComparer.Ordinal)
    {
        "isom", "iso2", "mp41", "mp42", "avc1", "M4V ", "qt  ", "3gp4", "3gp5"
    };

    private static readonly HashSet<string> HeicImageBrands = new(StringComparer.Ordinal)
    {
        "heic", "heix", "hevc", "hevx", "mif1", "msf1"
    };

    private static readonly HashSet<string> AvifImageBrands = new(StringComparer.Ordinal)
    {
        "avif", "avis", "mif1", "msf1"
    };

    public static void ValidateMediaFile(string filePath, string mimeType)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var header = new byte[32];
        int read = fs.Read(header, 0, header.Length);
        ValidateMediaHeader(header.AsSpan(0, read), mimeType);
    }

    public static void ValidateMediaHeader(ReadOnlySpan<byte> header, string mimeType)
    {
        if (header.IsEmpty)
            throw new MismatchedMediaException("Media file is empty.");

        string mime = (mimeType ?? "").Trim().ToLowerInvariant();
        if (mime.StartsWith("image/"))
        {
            ValidateImageHeader(header, mime);
        }
        else if (mime.StartsWith("video/"))
        {
            ValidateVideoHeader(header, mime);
        }
        else
        {
            throw new MismatchedMediaException($"Unsupported media MIME type: {mimeType}");
        }
    }

    private static void ValidateImageHeader(ReadOnlySpan<byte> h, string mime)
    {
        bool isJpeg = h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF;
        bool isPng = h.Length >= 8 && h[0] == 0x89 && h[1] == 0x50 && h[2] == 0x4E && h[3] == 0x47 &&
                     h[4] == 0x0D && h[5] == 0x0A && h[6] == 0x1A && h[7] == 0x0A;
        bool isGif = h.Length >= 6 &&
                     (Encoding.ASCII.GetString(h.Slice(0, 6)) is "GIF87a" or "GIF89a");
        bool isWebp = h.Length >= 12 &&
                      Encoding.ASCII.GetString(h.Slice(0, 4)) == "RIFF" &&
                      Encoding.ASCII.GetString(h.Slice(8, 4)) == "WEBP";
        bool isBmp = h.Length >= 2 && h[0] == 'B' && h[1] == 'M';
        string? ftypBrand = GetFtypBrand(h);
        bool isVideoContainer = ftypBrand is not null && VideoBrands.Contains(ftypBrand);

        if (isVideoContainer)
            throw new MismatchedMediaException($"Declared {mime} contains ISO video container '{ftypBrand}'.");

        switch (mime)
        {
            case "image/jpeg":
            case "image/jpg":
                if (!isJpeg) throw new MismatchedMediaException("File does not start with JPEG signature.");
                break;
            case "image/png":
                if (!isPng) throw new MismatchedMediaException("File does not start with PNG signature.");
                break;
            case "image/gif":
                if (!isGif) throw new MismatchedMediaException("File does not start with GIF signature.");
                break;
            case "image/webp":
                if (!isWebp) throw new MismatchedMediaException("File does not start with WEBP signature.");
                break;
            case "image/bmp":
                if (!isBmp) throw new MismatchedMediaException("File does not start with BMP signature.");
                break;
            case "image/heic":
            case "image/heif":
                if (ftypBrand is null || !HeicImageBrands.Contains(ftypBrand))
                    throw new MismatchedMediaException($"File does not contain valid HEIC/HEIF ftyp brand (got '{ftypBrand ?? "none"}').");
                break;
            case "image/avif":
                if (ftypBrand is null || !AvifImageBrands.Contains(ftypBrand))
                    throw new MismatchedMediaException($"File does not contain valid AVIF ftyp brand (got '{ftypBrand ?? "none"}').");
                break;
        }
    }

    private static void ValidateVideoHeader(ReadOnlySpan<byte> h, string mime)
    {
        bool isJpeg = h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF;
        bool isPng = h.Length >= 8 && h[0] == 0x89 && h[1] == 0x50 && h[2] == 0x4E && h[3] == 0x47;
        bool isGif = h.Length >= 6 &&
                     (Encoding.ASCII.GetString(h.Slice(0, 6)) is "GIF87a" or "GIF89a");
        if (isJpeg || isPng || isGif)
            throw new MismatchedMediaException($"Declared {mime} contains an image signature.");

        string? ftypBrand = GetFtypBrand(h);
        if (mime is "video/mp4" or "video/quicktime" or "video/x-m4v" or "video/3gpp")
        {
            if (ftypBrand is null || !VideoBrands.Contains(ftypBrand))
                throw new MismatchedMediaException($"Declared {mime} does not contain valid ISO video ftyp brand (got '{ftypBrand ?? "none"}').");
        }
    }

    private static string? GetFtypBrand(ReadOnlySpan<byte> h)
    {
        if (h.Length < 12) return null;
        if (h[4] != 'f' || h[5] != 't' || h[6] != 'y' || h[7] != 'p') return null;
        return Encoding.ASCII.GetString(h.Slice(8, 4));
    }

    public static bool IsValidPdfFile(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < 10 || info.Length > MaxScannedPdfBytes) return false;

            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            int headLen = (int)Math.Min(1024, fs.Length);
            var head = new byte[headLen];
            int headRead = fs.Read(head, 0, headLen);
            string headText = Encoding.ASCII.GetString(head, 0, headRead);
            if (!headText.Contains("%PDF-", StringComparison.Ordinal)) return false;

            int tailLen = (int)Math.Min(1024, fs.Length);
            fs.Seek(-tailLen, SeekOrigin.End);
            var tail = new byte[tailLen];
            int tailRead = fs.Read(tail, 0, tailLen);
            string tailText = Encoding.ASCII.GetString(tail, 0, tailRead);
            return tailText.Contains("%%EOF", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }
}

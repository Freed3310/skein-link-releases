using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkeinLink.App.Theme;
using SkeinLink.Core.Clipboard;
using StorageFile = Windows.Storage.StorageFile;
using Windows.Storage.FileProperties;

namespace SkeinLink.App.UI.Controls;

internal static class LocalPreview
{
    internal static Border ForClipboard(ClipboardHistoryStore history, ClipboardHistoryEntry entry,
        SkeinLinkColorSet palette, double size)
    {
        var badge = Placeholder(true, palette, size);
        _ = LoadClipboardAsync(badge, history, entry);
        return badge;
    }

    internal static Border ForFile(string? path, string? mime, SkeinLinkColorSet palette, double size)
    {
        var badge = Placeholder(mime?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true, palette, size);
        if (!string.IsNullOrWhiteSpace(path)) _ = LoadFileAsync(badge, path);
        return badge;
    }

    private static Border Placeholder(bool photo, SkeinLinkColorSet palette, double size) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size * 12 / 44),
        Background = palette.SurfaceFillBrush,
        Child = new SkeinIcon
        {
            IconName = photo ? "photo" : "file",
            Width = size * 19 / 44, Height = size * 19 / 44,
            StrokeBrush = palette.OnSurfaceBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        }
    };

    private static async Task LoadClipboardAsync(Border badge, ClipboardHistoryStore history, ClipboardHistoryEntry entry)
    {
        var bytes = await Task.Run(() => history.LoadImageBytes(entry));
        if (bytes is { Length: > 0 } && await ExifImageLoader.DecodeWithExifAsync(bytes, 128) is { } source)
            badge.Child = new Image { Source = source, Stretch = Stretch.UniformToFill };
    }

    private static bool IsLocalFile(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path[1] != ':' ||
            new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return false;

        var full = Path.GetFullPath(path);
        string current = full[..3];
        foreach (var part in full[3..].Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0)
                return false;
        }
        return File.Exists(full);
    }

    private static async Task LoadFileAsync(Border badge, string path)
    {
        try
        {
            if (!await Task.Run(() => IsLocalFile(path))) return;
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumb = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 128, ThumbnailOptions.None);
            if (thumb is null || thumb.Type != ThumbnailType.Image || thumb.Size == 0) return;
            var bitmap = new BitmapImage { DecodePixelWidth = 128 };
            await bitmap.SetSourceAsync(thumb);
            badge.Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                  or NotSupportedException or System.Runtime.InteropServices.COMException)
        {
            System.Diagnostics.Debug.WriteLine($"Local thumbnail unavailable: {ex.HResult:X8}");
        }
    }
}

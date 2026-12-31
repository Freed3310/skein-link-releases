using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.Core.Files;
using SkeinLink.Core.Protocol;
using SkeinLink.Transports;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace SkeinLink.App.UI.Views;

public sealed partial class PhotosView : UserControl
{
    private readonly Dictionary<string, Border> _tileBorders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SkeinIcon> _tileIcons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _scheduledThumbnails = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _thumbnailSlots = new(2);
    private string _lastGridSignature = string.Empty;

    public event Action? RefreshRequested;
    public event Action? OpenLibraryRequested;
    public event Action<StorageEntry>? PreviewRequested;

    public PhotosView()
    {
        InitializeComponent();
    }

    public void PlayEntrance() => MotionHelper.AttachPageEntrance(ContentStack);

    public void EnsurePhotosLoaded(SkeinLinkHost host, bool tabJustActivated)
    {
        if (!host.HasBulkConnection || host.FileBrowser.IsMutating) return;
        bool needsLoad = tabJustActivated
            || (!host.FileBrowser.IsMediaDirectory && !host.FileBrowser.IsLoading && !host.FileBrowser.IsPendingPhotoOpen)
            || (host.FileBrowser.IsMediaDirectory && host.FileBrowser.Entries.Count == 0 && !host.FileBrowser.IsLoading && string.IsNullOrEmpty(host.FileBrowser.Error));
        if (needsLoad)
        {
            host.OpenFileBrowserPhotos();
        }
    }

    public void OnThumbnailReady(string entryId, byte[] data)
    {
        if (!_tileBorders.TryGetValue(entryId, out var border) || data.Length == 0) return;
        if (ReferenceEquals(_scheduledThumbnails.GetValueOrDefault(entryId), data)) return;
        _scheduledThumbnails[entryId] = data;
        _ = ApplyThumbnailAsync(entryId, border, _tileIcons.GetValueOrDefault(entryId), data);
    }

    public void Update(SkeinLinkHost host, Strings s, ElementTheme theme)
    {
        var palette = SkeinLinkPalette.ForTheme(theme);
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;

        PageTitle.Text = s.PhotosTitle;
        PageTitle.Foreground = palette.OnSurfaceBrush;

        RefreshButton.Background = palette.SurfaceFillBrush;
        RefreshButton.BorderBrush = palette.SurfaceStrokeBrush;
        RefreshButton.BorderThickness = new Thickness(1);
        RefreshButton.IsEnabled = host.HasBulkConnection && !host.FileBrowser.IsLoading && !host.FileBrowser.IsMutating;
        RefreshIcon.StrokeBrush = palette.OnSurfaceBrush;
        ToolTipService.SetToolTip(RefreshButton, s.RefreshStatus);

        bool waitingForMedia = host.FileBrowser.IsLoading
            || host.FileBrowser.IsPendingPhotoOpen
            || (!host.FileBrowser.IsMediaDirectory && host.HasBulkConnection && string.IsNullOrEmpty(host.FileBrowser.Error));

        LoadingRing.IsActive = waitingForMedia;
        LoadingRing.Visibility = waitingForMedia ? Visibility.Visible : Visibility.Collapsed;

        if (!string.IsNullOrEmpty(host.FileBrowser.Error))
        {
            ErrorText.Visibility = Visibility.Visible;
            ErrorText.Text = s.FormatBrowserError(host.FileBrowser.Error);
            ErrorText.Foreground = palette.DangerInkBrush;
        }
        else
        {
            ErrorText.Visibility = Visibility.Collapsed;
        }

        OpenLibraryButton.Background = palette.SurfaceFillBrush;
        OpenLibraryButton.BorderBrush = palette.SurfaceStrokeBrush;
        OpenLibraryText.Text = s.OpenPhotoLibrary;
        OpenLibraryText.Foreground = palette.OnSurfaceBrush;

        var photos = host.FileBrowser.IsMediaDirectory
            ? host.FileBrowser.SortedEntries
                .Where(e => !e.IsDirectory && e.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                .Take(150)
                .ToList()
            : [];

        EmptyIconBadge.Background = palette.SurfaceFillBrush;
        EmptyIcon.StrokeBrush = muted;
        bool bleOnly = !host.HasBulkConnection && host.ActiveTransportId == SkeinLink.Core.Settings.TransportPriorityDefaults.Ble;
        EmptyTitle.Text = bleOnly ? s.BulkTransportRequiredTitle : s.NoPhotosTitle;
        EmptyTitle.Foreground = palette.OnSurfaceBrush;
        EmptyDetail.Text = bleOnly ? s.BulkTransportRequiredBleBody : s.NoPhotosDetail;
        EmptyDetail.Foreground = muted;
        EmptyStatePanel.Visibility = photos.Count == 0 && !waitingForMedia ? Visibility.Visible : Visibility.Collapsed;
        PhotosGrid.Visibility = photos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        string sig = $"{theme}|" + string.Join(";", photos.Select(p => p.EntryId));
        if (sig == _lastGridSignature)
        {
            foreach (var p in photos)
            {
                if (host.FileBrowser.GetThumbnail(p.EntryId) is { Length: > 0 } thumb)
                {
                    OnThumbnailReady(p.EntryId, thumb);
                }
            }
            return;
        }
        _lastGridSignature = sig;
        _tileBorders.Clear();
        _tileIcons.Clear();
        _scheduledThumbnails.Clear();
        PhotosGrid.Children.Clear();
        PhotosGrid.RowDefinitions.Clear();

        int rowCount = (photos.Count + 2) / 3;
        for (int r = 0; r < rowCount; r++)
            PhotosGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var tileStroke = new SolidColorBrush(Color.FromArgb(26, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        for (int i = 0; i < photos.Count; i++)
        {
            var entry = photos[i];
            int row = i / 3;
            int col = i % 3;

            var icon = new SkeinIcon
            {
                IconName = "photo",
                Width = 24,
                Height = 24,
                StrokeBrush = muted,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var border = new Border
            {
                Height = 102,
                CornerRadius = new CornerRadius(12),
                Background = palette.SurfaceFillBrush,
                BorderBrush = tileStroke,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = icon
            };
            _tileBorders[entry.EntryId] = border;
            _tileIcons[entry.EntryId] = icon;

            var btn = new Button
            {
                Style = surfaceStyle,
                Content = border,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            ToolTipService.SetToolTip(btn, entry.Name);
            btn.Click += (_, _) => PreviewRequested?.Invoke(entry);
            Grid.SetRow(btn, row);
            Grid.SetColumn(btn, col);
            PhotosGrid.Children.Add(btn);

            if (host.FileBrowser.GetThumbnail(entry.EntryId) is { Length: > 0 } cached)
            {
                OnThumbnailReady(entry.EntryId, cached);
            }
            else if (host.IsConnected)
            {
                host.RequestFileBrowserThumbnail(entry, 256);
            }
        }
    }

    private async Task ApplyThumbnailAsync(string entryId, Border border, SkeinIcon? icon, byte[] data)
    {
        bool IsCurrent() => _tileBorders.TryGetValue(entryId, out var current)
            && ReferenceEquals(current, border) && ReferenceEquals(_scheduledThumbnails.GetValueOrDefault(entryId), data);

        await _thumbnailSlots.WaitAsync();
        try
        {
            if (!IsCurrent()) return;
            using var bitmap = await Task.Run(() => DecodeThumbnailAsync(data));
            if (!IsCurrent()) return;
            var source = new WriteableBitmap(bitmap.PixelWidth, bitmap.PixelHeight);
            bitmap.CopyToBuffer(source.PixelBuffer);
            source.Invalidate();
            border.Background = new ImageBrush { ImageSource = source, Stretch = Stretch.UniformToFill };
            if (icon is not null) icon.Visibility = Visibility.Collapsed;
            if (border.IsLoaded)
            {
                border.Opacity = 0.25;
                MotionHelper.AnimateOpacity(border, 1.0, TimeSpan.FromMilliseconds(180));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Photo thumbnail unavailable: {ex.HResult:X8}");
        }
        finally
        {
            _thumbnailSlots.Release();
        }
    }

    private static async Task<SoftwareBitmap> DecodeThumbnailAsync(byte[] data)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(data.AsBuffer());
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        double scale = Math.Min(1.0, 320.0 / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * scale)),
            ScaledHeight = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * scale))
        };
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();
    private void OpenLibraryButton_Click(object sender, RoutedEventArgs e) => OpenLibraryRequested?.Invoke();
}

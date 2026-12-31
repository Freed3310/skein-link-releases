using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.Core.Files;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Settings;
using SkeinLink.Transports;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using WinRT.Interop;

namespace SkeinLink.App.UI.Browser;

public enum FileBrowserViewMode
{
    LargeIcons,
    SmallIcons,
    List
}

public sealed partial class FileBrowserWindow : Window
{
    private static readonly TimeSpan FocusDuration = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan HoverDuration = TimeSpan.FromMilliseconds(220);

    private sealed class EntryVisual
    {
        public required Border SelectedBg { get; init; }
        public required Border HoverBg { get; init; }
        public Border? TileBorder { get; init; }
        public Border? CheckBadge { get; init; }
        public SkeinIcon? CheckIcon { get; init; }
        public required bool IsFolderCard { get; init; }
        public required bool IsMediaTile { get; init; }
        public bool IsHovered { get; set; }
    }

    private readonly SkeinLinkHost _host;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcher;
    private readonly Dictionary<string, Border> _thumbBorders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SkeinIcon> _thumbIcons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EntryVisual> _entryVisuals = new(StringComparer.Ordinal);

    private FileBrowserViewMode _folderViewMode = FileBrowserViewMode.LargeIcons;
    private FileBrowserViewMode _mediaViewMode = FileBrowserViewMode.LargeIcons;
    private bool _isSelectionMode;
    private bool _searchFocused;
    private bool _searchHovered;
    private string _lastEntriesSignature = string.Empty;
    private string _lastSidebarSignature = string.Empty;
    private string _lastAnimatedViewKey = string.Empty;
    private string _lastMediaFilterKey = string.Empty;
    private string _lastBreadcrumbsSignature = string.Empty;
    private ElementTheme? _lastBackdropTheme;
    private string? _lastClickEntryId;
    private long _lastClickTicks;
    private bool _closed;

    public FileBrowserWindow(SkeinLinkHost host, bool openPhotos = false)
    {
        _host = host;
        InitializeComponent();
        _dispatcher = DispatcherQueue;

        var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);

        ThemeManager.ApplyBackdrop(this, preferAcrylic: false);
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleDragRegion);
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        }

        double scale = GetDpiScale();
        AppWindow.ResizeClient(new SizeInt32((int)Math.Round(980 * scale), (int)Math.Round(680 * scale)));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        AppWindow.Move(new PointInt32(
            work.X + Math.Max(0, (work.Width - AppWindow.Size.Width) / 2),
            work.Y + Math.Max(0, (work.Height - AppWindow.Size.Height) / 2)));

        _host.StateChanged += OnHostStateChanged;
        _host.BrowserThumbnailReady += OnThumbnailReady;
        Closed += (_, _) =>
        {
            _closed = true;
            _host.StateChanged -= OnHostStateChanged;
            _host.BrowserThumbnailReady -= OnThumbnailReady;
        };

        Refresh();
        if (_host.IsConnected)
        {
            if (openPhotos) _host.OpenFileBrowserPhotos();
            else _host.LoadFileBrowserRoot();
        }
    }

    public void FocusPhotosMode()
    {
        if (_host.IsConnected) _host.OpenFileBrowserPhotos();
        Refresh();
    }

    public void FocusFilesMode()
    {
        if (_host.IsConnected) _host.ResetFileBrowserToRoot();
        Refresh();
    }

    private FileBrowserViewMode CurrentViewMode =>
        _host.FileBrowser.IsMediaDirectory ? _mediaViewMode : _folderViewMode;

    private void OnHostStateChanged()
    {
        if (_closed) return;
        try { _dispatcher.TryEnqueue(Refresh); } catch { }
    }

    private void OnThumbnailReady(string entryId, byte[] data)
    {
        if (_closed || data.Length == 0) return;
        try
        {
            _dispatcher.TryEnqueue(() =>
            {
                if (_closed || data.Length == 0 || !_thumbBorders.TryGetValue(entryId, out var border)) return;
                _ = ApplyThumbnailAsync(border, _thumbIcons.GetValueOrDefault(entryId), data);
            });
        }
        catch { }
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        _searchFocused = true;
        MotionHelper.AnimateOpacity(SearchFocusRing, 1.0, FocusDuration);
        MotionHelper.AnimateOpacity(SearchHoverBg, 0.0, FocusDuration);
    }

    private void SearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _searchFocused = false;
        MotionHelper.AnimateOpacity(SearchFocusRing, 0.0, FocusDuration);
        if (_searchHovered) MotionHelper.AnimateOpacity(SearchHoverBg, 0.04, HoverDuration);
    }

    private void SearchContainer_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _searchHovered = true;
        if (!_searchFocused) MotionHelper.AnimateOpacity(SearchHoverBg, 0.04, HoverDuration);
    }

    private void SearchContainer_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _searchHovered = false;
        MotionHelper.AnimateOpacity(SearchHoverBg, 0.0, HoverDuration);
    }

    public void Refresh()
    {
        if (_closed) return;
        RootGrid.RequestedTheme = ThemeManager.ToElementTheme(_host.Settings.Theme);
        var theme = RootGrid.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        var palette = SkeinLinkPalette.ForTheme(theme);
        var s = new Strings(_host.Settings.Language);
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var faint = new SolidColorBrush(Color.FromArgb(115, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var divider = new SolidColorBrush(Color.FromArgb(26, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;
        var browser = _host.FileBrowser;
        var viewMode = CurrentViewMode;

        Title = $"{_host.AndroidDeviceName} – {s.FileManagerTitle}";
        HeaderTitleText.Text = s.FileManagerTitle;
        HeaderTitleText.Foreground = palette.OnSurfaceBrush;
        HeaderSubtitleText.Text = _host.AndroidDeviceName;
        HeaderSubtitleText.Foreground = muted;

        if (_lastBackdropTheme != theme)
        {
            _lastBackdropTheme = theme;
            RootGrid.Background = palette.BackdropGradientBrush;
            GlowStartLayer.Background = new RadialGradientBrush
            {
                Center = new Windows.Foundation.Point(1, 0),
                GradientOrigin = new Windows.Foundation.Point(1, 0),
                RadiusX = 0.85,
                RadiusY = 0.85,
                GradientStops =
                {
                    new GradientStop { Color = palette.BackdropGlowStart, Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0, palette.BackdropGlowStart.R, palette.BackdropGlowStart.G, palette.BackdropGlowStart.B), Offset = 1 }
                }
            };
            GlowEndLayer.Background = new RadialGradientBrush
            {
                Center = new Windows.Foundation.Point(0.5, 1),
                GradientOrigin = new Windows.Foundation.Point(0.5, 1),
                RadiusX = 0.9,
                RadiusY = 0.9,
                GradientStops =
                {
                    new GradientStop { Color = palette.BackdropGlowEnd, Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0, palette.BackdropGlowEnd.R, palette.BackdropGlowEnd.G, palette.BackdropGlowEnd.B), Offset = 1 }
                }
            };

            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                var tb = AppWindow.TitleBar;
                tb.BackgroundColor = Colors.Transparent;
                tb.InactiveBackgroundColor = Colors.Transparent;
                tb.ButtonBackgroundColor = Colors.Transparent;
                tb.ButtonInactiveBackgroundColor = Colors.Transparent;
                tb.ButtonForegroundColor = palette.OnSurface;
                tb.ButtonHoverBackgroundColor = Color.FromArgb(24, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B);
                tb.ButtonHoverForegroundColor = palette.OnSurface;
            }
        }

        var toolbarFill = new SolidColorBrush(Color.FromArgb(20, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        BackCloseIcon.StrokeBrush = palette.OnSurfaceBrush;
        BackButton.IsEnabled = browser.CanGoBack && !browser.IsLoading;
        ForwardButton.IsEnabled = browser.CanGoForward && !browser.IsLoading;
        ReloadButton.IsEnabled = _host.IsConnected && !browser.IsLoading;
        UploadButton.IsEnabled = _host.IsConnected && !string.IsNullOrEmpty(browser.CurrentLocation.Id) && !browser.IsLoading;

        foreach (var btn in new[] { BackButton, ForwardButton, ReloadButton, UploadButton, ViewModeButton, SelectionModeButton })
            btn.Background = toolbarFill;

        BackIcon.StrokeBrush = palette.OnSurfaceBrush;
        ForwardIcon.StrokeBrush = palette.OnSurfaceBrush;
        ReloadIcon.StrokeBrush = palette.OnSurfaceBrush;
        UploadIcon.StrokeBrush = palette.OnSurfaceBrush;
        ViewModeIcon.IconName = viewMode switch
        {
            FileBrowserViewMode.LargeIcons => "grid",
            FileBrowserViewMode.SmallIcons => "grid-3x3",
            _ => "list"
        };
        ViewModeIcon.StrokeBrush = palette.OnSurfaceBrush;
        SelectionModeIcon.IconName = _isSelectionMode ? "check-circle-fill" : "check-circle";
        SelectionModeIcon.StrokeBrush = _isSelectionMode ? palette.SelectionInkBrush : palette.OnSurfaceBrush;

        ToolTipService.SetToolTip(BackCloseButton, s.NavBack);
        ToolTipService.SetToolTip(BackButton, s.NavBack);
        ToolTipService.SetToolTip(ForwardButton, s.NavForward);
        ToolTipService.SetToolTip(ReloadButton, s.RefreshStatus);
        ToolTipService.SetToolTip(UploadButton, s.UploadToAndroid);
        ToolTipService.SetToolTip(ViewModeButton, s.ViewModeTooltip);
        ToolTipService.SetToolTip(SelectionModeButton, _isSelectionMode ? s.ExitSelectionMode : s.SelectMultiple);

        SearchBoxBorder.Background = palette.SurfaceFillBrush;
        SearchBoxBorder.BorderBrush = palette.SurfaceStrokeBrush;
        SearchHoverBg.Background = palette.OnSurfaceBrush;
        SearchFocusRing.BorderBrush = palette.SelectionInkBrush;
        SearchIcon.StrokeBrush = muted;
        SearchBox.PlaceholderText = s.SearchThisFolderPlaceholder;
        SearchBox.Foreground = palette.OnSurfaceBrush;

        TopDivider.Fill = divider;
        SplitDivider.Fill = divider;
        SidebarCard.Background = palette.SurfaceFillBrush;
        SidebarCard.BorderBrush = palette.SurfaceStrokeBrush;
        ListHeaderDivider.Fill = divider;
        FooterBar.BorderBrush = divider;
        FooterBar.Background = new SolidColorBrush(Color.FromArgb(145, palette.BackdropMiddle.R, palette.BackdropMiddle.G, palette.BackdropMiddle.B));
        DropOverlay.BorderBrush = palette.BrandInkBrush;
        DropOverlay.Background = new SolidColorBrush(Color.FromArgb(26, palette.BrandInk.R, palette.BrandInk.G, palette.BrandInk.B));

        var locs = browser.Locations;
        string breadcrumbsSig = $"{theme}|{s.Language}|{browser.IsLoading}|{string.Join(">", locs.Select(l => $"{l.Id}:{l.Name}"))}";
        if (breadcrumbsSig != _lastBreadcrumbsSignature)
        {
            _lastBreadcrumbsSignature = breadcrumbsSig;
            BreadcrumbsPanel.Children.Clear();
            for (int i = 0; i < locs.Count; i++)
            {
                int idx = i;
                var loc = locs[i];
                string label = s.FormatLocationName(loc.Id, loc.Name);
                var btn = new Button
                {
                    Style = surfaceStyle,
                    Padding = new Thickness(8, 0, 8, 0),
                    MinHeight = 32,
                    CornerRadius = new CornerRadius(9),
                    IsEnabled = i < locs.Count - 1 && !browser.IsLoading,
                    Content = new TextBlock
                    {
                        Text = label,
                        FontSize = 12,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = i == locs.Count - 1 ? palette.OnSurfaceBrush : muted,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                };
                btn.Click += (_, _) => _host.OpenFileBrowserBreadcrumb(idx);
                BreadcrumbsPanel.Children.Add(btn);
                if (i < locs.Count - 1)
                {
                    BreadcrumbsPanel.Children.Add(new SkeinIcon
                    {
                        IconName = "next",
                        Width = 9,
                        Height = 9,
                        StrokeBrush = faint,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
            }
        }

        if (browser.IsMediaDirectory)
        {
            bool wasCollapsed = MediaFilterBar.Visibility == Visibility.Collapsed;
            MediaFilterBar.Visibility = Visibility.Visible;
            var activeKind = browser.SelectedMediaKind;
            string mKey = $"{theme}|{s.Language}|{activeKind}|{browser.IsLoading}";
            if (mKey != _lastMediaFilterKey)
            {
                _lastMediaFilterKey = mKey;
                MediaFilterTray.Background = new SolidColorBrush(Color.FromArgb(17, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
                MediaFilterButtons.Children.Clear();
                var kinds = new[]
                {
                    (MediaKind.All, s.MediaAll),
                    (MediaKind.Photos, s.MediaPhotos),
                    (MediaKind.Videos, s.MediaVideos),
                    (MediaKind.Albums, s.MediaAlbums)
                };
                foreach (var (kind, title) in kinds)
                {
                    bool active = activeKind == kind;
                    var b = new Button
                    {
                        Style = surfaceStyle,
                        MinWidth = 66,
                        MinHeight = 30,
                        Padding = new Thickness(12, 0, 12, 0),
                        CornerRadius = new CornerRadius(8),
                        Background = active
                            ? new SolidColorBrush(Color.FromArgb(36, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B))
                            : new SolidColorBrush(Colors.Transparent),
                        IsEnabled = !browser.IsLoading,
                        Content = new TextBlock
                        {
                            Text = title,
                            FontSize = 12,
                            FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Medium,
                            Foreground = new SolidColorBrush(Color.FromArgb(active ? (byte)242 : (byte)158, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B))
                        }
                    };
                    b.Click += (_, _) => _host.SelectFileBrowserMediaKind(kind);
                    MediaFilterButtons.Children.Add(b);
                }
            }
            if (wasCollapsed) MotionHelper.AttachPageEntrance(MediaFilterBar);
        }
        else
        {
            MediaFilterBar.Visibility = Visibility.Collapsed;
            _lastMediaFilterKey = string.Empty;
        }

        var roots = browser.RootEntries;
        var shortcuts = browser.ShortcutEntries;
        string sidebarSig = $"{theme}|{s.Language}|{_host.AndroidDeviceName}|{browser.CurrentLocation.Id}|" +
                            string.Join(",", roots.Select(r => r.EntryId)) + "|" +
                            string.Join(",", shortcuts.Select(r => r.EntryId));
        if (sidebarSig != _lastSidebarSignature)
        {
            _lastSidebarSignature = sidebarSig;
            SidebarPanel.Children.Clear();
            SidebarPanel.Children.Add(new TextBlock
            {
                Text = _host.AndroidDeviceName.ToUpperInvariant(),
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                CharacterSpacing = 35,
                Foreground = muted,
                Margin = new Thickness(11, 2, 10, 8),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            foreach (var root in roots)
            {
                string icon = root.EntryId.StartsWith("media:", StringComparison.OrdinalIgnoreCase) ? "photo" : "drive";
                SidebarPanel.Children.Add(MakeSidebarItem(root, icon, browser.CurrentLocation.Id == root.EntryId, s, palette, surfaceStyle));
            }
            if (shortcuts.Count > 0)
            {
                SidebarPanel.Children.Add(new Rectangle { Height = 1, Fill = divider, Margin = new Thickness(6, 8, 6, 6) });
                foreach (var sc in shortcuts)
                {
                    SidebarPanel.Children.Add(MakeSidebarItem(sc, SidebarSymbolFor(sc.Name), browser.CurrentLocation.Id == sc.EntryId, s, palette, surfaceStyle));
                }
            }
        }

        var entries = browser.FilteredEntries;
        bool hasBlockingError = !string.IsNullOrEmpty(browser.Error) && entries.Count == 0;
        if (!string.IsNullOrEmpty(browser.Error) && entries.Count > 0)
        {
            ErrorBanner.Visibility = Visibility.Visible;
            ErrorBanner.Text = s.FormatBrowserError(browser.Error);
            ErrorBanner.Foreground = palette.DangerInkBrush;
        }
        else ErrorBanner.Visibility = Visibility.Collapsed;

        LoadingRing.IsActive = browser.IsLoading && entries.Count == 0;
        LoadingRing.Visibility = LoadingRing.IsActive ? Visibility.Visible : Visibility.Collapsed;
        LoadMoreRing.IsActive = browser.IsLoading && entries.Count > 0;
        LoadMoreRing.Visibility = LoadMoreRing.IsActive ? Visibility.Visible : Visibility.Collapsed;

        EmptyIcon.StrokeBrush = hasBlockingError ? palette.DangerInkBrush : muted;
        EmptyText.Text = hasBlockingError
            ? s.FormatBrowserError(browser.Error!)
            : _host.IsConnected
                ? (string.IsNullOrWhiteSpace(browser.SearchQuery) ? s.FolderEmptyTitle : s.ClipboardSearch)
                : s.Disconnected;
        EmptyText.Foreground = palette.OnSurfaceBrush;
        EmptyStatePanel.Visibility = entries.Count == 0 && !browser.IsLoading ? Visibility.Visible : Visibility.Collapsed;

        bool showListHeaders = viewMode == FileBrowserViewMode.List && !(hasBlockingError && entries.Count == 0);
        ListColumnHeader.Visibility = showListHeaders ? Visibility.Visible : Visibility.Collapsed;
        if (showListHeaders)
        {
            string Arrow(FileBrowserSortField field) =>
                browser.SortField == field ? (browser.SortAscending ? " ↑" : " ↓") : "";
            SortNameHeaderText.Text = s.ColNameUpper + Arrow(FileBrowserSortField.Name);
            SortSizeHeaderText.Text = s.ColSizeUpper + Arrow(FileBrowserSortField.Size);
            SortModifiedHeaderText.Text = s.ColModifiedUpper + Arrow(FileBrowserSortField.Modified);
            SortNameHeaderText.Foreground = browser.SortField == FileBrowserSortField.Name ? palette.OnSurfaceBrush : muted;
            SortSizeHeaderText.Foreground = browser.SortField == FileBrowserSortField.Size ? palette.OnSurfaceBrush : muted;
            SortModifiedHeaderText.Foreground = browser.SortField == FileBrowserSortField.Modified ? palette.OnSurfaceBrush : muted;
        }

        var selectedIds = browser.SelectedEntryIds;
        var selectedEntries = browser.Entries.Where(e => selectedIds.Contains(e.EntryId)).ToList();
        bool oneFile = selectedEntries.Count == 1 && !selectedEntries[0].IsDirectory;
        bool hasSelection = selectedEntries.Count > 0;
        bool canMutate = !browser.IsMutating;

        FooterStatusText.Text = !string.IsNullOrEmpty(browser.Error)
            ? s.FormatBrowserError(browser.Error)
            : browser.LastDownloadedName is { Length: > 0 } dlName
                ? s.DownloadedStatus(dlName)
                : s.FooterItemsSelected(browser.TotalCount, selectedIds.Count);
        FooterStatusText.Foreground = muted;

        PreviewBtn.IsEnabled = oneFile && _host.IsConnected && !browser.IsPreviewLoading && canMutate;
        CopyBtn.IsEnabled = hasSelection && canMutate;
        PasteBtn.IsEnabled = browser.CopiedEntryIds.Count > 0 && !string.IsNullOrEmpty(browser.CurrentLocation.Id) && canMutate;
        DuplicateBtn.IsEnabled = hasSelection && canMutate;
        RenameBtn.IsEnabled = selectedEntries.Count == 1 && canMutate;
        DeleteBtn.IsEnabled = hasSelection && canMutate;
        DestinationBtn.IsEnabled = canMutate;
        DownloadBtn.IsEnabled = hasSelection && _host.IsConnected && browser.ActiveDownloadTransferIds.Count == 0;

        PreviewIcon.StrokeBrush = palette.OnSurfaceBrush;
        CopyIcon.StrokeBrush = palette.OnSurfaceBrush;
        PasteIcon.StrokeBrush = palette.OnSurfaceBrush;
        DuplicateIcon.StrokeBrush = palette.OnSurfaceBrush;
        RenameIcon.StrokeBrush = palette.OnSurfaceBrush;
        DeleteIcon.StrokeBrush = hasSelection ? palette.DangerInkBrush : palette.OnSurfaceBrush;
        DestinationText.Text = s.SavesToFormat(_host.FileDownloadDisplayPath);
        DestinationText.Foreground = muted;

        int activePct = GetActiveDownloadPercent();
        DownloadBtnText.Text = activePct >= 0 ? $"{activePct}%" : s.DownloadLabel;
        DownloadBtnText.Foreground = palette.PrimaryActionLabelBrush;
        DownloadBtn.Background = palette.PrimaryActionFillBrush;

        ToolTipService.SetToolTip(PreviewBtn, s.PreviewLabel);
        ToolTipService.SetToolTip(CopyBtn, s.Copy);
        ToolTipService.SetToolTip(PasteBtn, s.PasteLabel);
        ToolTipService.SetToolTip(DuplicateBtn, s.DuplicateLabel);
        ToolTipService.SetToolTip(RenameBtn, s.RenameLabel);
        ToolTipService.SetToolTip(DeleteBtn, s.DeleteLabel);
        ToolTipService.SetToolTip(DestinationBtn, _host.FileDownloadDisplayPath);

        bool isMediaGallery = browser.IsMediaDirectory && !browser.IsAlbumsIndex && viewMode != FileBrowserViewMode.List;
        string sig = $"{theme}|{s.Language}|{viewMode}|{isMediaGallery}|{_isSelectionMode}|{browser.CurrentLocation.Id}|{browser.SortField}:{browser.SortAscending}|" +
                     string.Join(";", entries.Select(e => e.EntryId));
        if (sig == _lastEntriesSignature)
        {
            UpdateSelectionVisualsInPlace(selectedIds, palette);
            return;
        }
        _lastEntriesSignature = sig;
        _thumbBorders.Clear();
        _thumbIcons.Clear();
        _entryVisuals.Clear();

        ListContainer.Visibility = Visibility.Collapsed;
        GridContainer.Visibility = Visibility.Collapsed;
        MediaSectionsContainer.Visibility = Visibility.Collapsed;

        if (entries.Count > 0)
        {
            if (isMediaGallery)
            {
                MediaSectionsContainer.Visibility = Visibility.Visible;
                BuildMediaSections(entries, viewMode, selectedIds, s, palette, muted);
            }
            else if (viewMode == FileBrowserViewMode.List)
            {
                ListContainer.Visibility = Visibility.Visible;
                ListContainer.Children.Clear();
                for (int i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    ListContainer.Children.Add(BuildListItem(entry, selectedIds.Contains(entry.EntryId), s, palette, muted));
                    ListContainer.Children.Add(new Rectangle
                    {
                        Height = 1,
                        Fill = divider,
                        Margin = new Thickness(_isSelectionMode ? 84 : 56, 0, 12, 0)
                    });
                }
            }
            else
            {
                GridContainer.Visibility = Visibility.Visible;
                GridContainer.Children.Clear();
                GridContainer.ColumnDefinitions.Clear();
                GridContainer.RowDefinitions.Clear();
                bool large = viewMode == FileBrowserViewMode.LargeIcons;
                int cols = large ? 4 : 3;
                GridContainer.ColumnSpacing = large ? 12 : 8;
                GridContainer.RowSpacing = large ? 12 : 8;
                for (int c = 0; c < cols; c++) GridContainer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                int rows = (entries.Count + cols - 1) / cols;
                for (int r = 0; r < rows; r++) GridContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                for (int i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    var cell = large
                        ? BuildLargeIconCell(entry, selectedIds.Contains(entry.EntryId), s, palette, muted)
                        : BuildSmallIconCell(entry, selectedIds.Contains(entry.EntryId), s, palette, muted);
                    Grid.SetRow(cell, i / cols);
                    Grid.SetColumn(cell, i % cols);
                    GridContainer.Children.Add(cell);
                }
            }
        }

        string viewKey = $"{viewMode}|{browser.CurrentLocation.Id}|{browser.SelectedMediaKind}";
        if (viewKey != _lastAnimatedViewKey && entries.Count > 0)
        {
            _lastAnimatedViewKey = viewKey;
            MotionHelper.AttachPageEntrance(EntriesHost);
        }
    }

    private void UpdateSelectionVisualsInPlace(IReadOnlySet<string> selectedIds, SkeinLinkColorSet palette)
    {
        var strokeIdle = new SolidColorBrush(Color.FromArgb(26, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        foreach (var (id, visual) in _entryVisuals)
        {
            bool selected = selectedIds.Contains(id);
            if (visual.IsMediaTile && visual.TileBorder is not null)
            {
                visual.TileBorder.BorderBrush = selected ? palette.SelectionInkBrush : strokeIdle;
                visual.TileBorder.BorderThickness = new Thickness(selected ? 2 : 1);
                visual.SelectedBg.Opacity = 0;
            }
            else
            {
                double target = selected ? 0.13 : (visual.IsFolderCard ? 0.035 : 0.0);
                visual.SelectedBg.Opacity = target;
            }

            if (visual.CheckBadge is not null && visual.CheckIcon is not null)
            {
                visual.CheckBadge.Background = selected
                    ? palette.SelectionInkBrush
                    : new SolidColorBrush(Color.FromArgb(64, 0, 0, 0));
                visual.CheckBadge.BorderBrush = selected
                    ? palette.SelectionInkBrush
                    : new SolidColorBrush(Color.FromArgb(145, 255, 255, 255));
                visual.CheckIcon.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private int GetActiveDownloadPercent()
    {
        var ids = _host.FileBrowser.ActiveDownloadTransferIds;
        if (ids.Count == 0) return -1;
        var item = _host.FileTransfers.Items.FirstOrDefault(i => ids.Contains(i.Id) && i.State == FileTransferState.InProgress);
        if (item is null) return -1;
        return (int)Math.Round(Math.Clamp(item.Progress, 0, 1) * 100);
    }

    private UIElement MakeSidebarItem(StorageEntry entry, string iconName, bool active, Strings s, SkeinLinkColorSet palette, Style? surfaceStyle)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(new SkeinIcon
        {
            IconName = iconName,
            Width = 15,
            Height = 15,
            StrokeBrush = new SolidColorBrush(Color.FromArgb(204, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B)),
            VerticalAlignment = VerticalAlignment.Center
        });
        row.Children.Add(new TextBlock
        {
            Text = s.FormatEntryTitle(entry),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(204, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B)),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var btn = new Button
        {
            Style = surfaceStyle,
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(11, 0, 11, 0),
            MinHeight = 44,
            CornerRadius = new CornerRadius(10),
            Background = active
                ? new SolidColorBrush(Color.FromArgb(22, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B))
                : new SolidColorBrush(Colors.Transparent)
        };
        btn.Click += (_, _) => _host.OpenFileBrowserSidebarEntry(entry);
        return btn;
    }

    private UIElement BuildListItem(StorageEntry entry, bool selected, Strings s, SkeinLinkColorSet palette, SolidColorBrush muted)
    {
        var row = new Grid { ColumnSpacing = 12, Height = 58, Padding = new Thickness(13, 0, 13, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        Border? checkBadge = null;
        SkeinIcon? checkIcon = null;
        if (_isSelectionMode)
        {
            (checkBadge, checkIcon) = MakeSelectionMark(selected, palette);
            left.Children.Add(checkBadge);
        }

        var icon = new SkeinIcon
        {
            IconName = FileSymbolFor(entry),
            Width = 17,
            Height = 17,
            StrokeBrush = entry.IsDirectory ? palette.BrandInkBrush : new SolidColorBrush(Color.FromArgb(199, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var badge = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(6), Background = palette.SurfaceFillBrush, Child = icon };
        AttachThumb(entry, badge, icon);
        left.Children.Add(badge);

        left.Children.Add(new TextBlock
        {
            Text = s.FormatEntryTitle(entry),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = palette.OnSurfaceBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });

        var sizeText = new TextBlock
        {
            Text = entry.IsDirectory ? "–" : FileSizeFormatter.Format(entry.SizeBytes, s.Language),
            FontSize = 11,
            Foreground = muted,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };

        string modifiedLabel = entry.ModifiedAt > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(entry.ModifiedAt).ToLocalTime().ToString("dd.MM.yyyy HH:mm")
            : "–";
        var modText = new TextBlock
        {
            Text = modifiedLabel,
            FontSize = 11,
            Foreground = muted,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };

        Grid.SetColumn(left, 0);
        Grid.SetColumn(sizeText, 1);
        Grid.SetColumn(modText, 2);
        row.Children.Add(left);
        row.Children.Add(sizeText);
        row.Children.Add(modText);

        return WrapInteractiveEntry(row, entry, selected, cornerRadius: 10, isFolderCard: false, isMediaTile: false, tileBorder: null, checkBadge, checkIcon, s, palette);
    }

    private FrameworkElement BuildLargeIconCell(StorageEntry entry, bool selected, Strings s, SkeinLinkColorSet palette, SolidColorBrush muted)
    {
        var host = new Grid { Padding = new Thickness(10), MinHeight = 132 };
        var stack = new StackPanel { Spacing = 9, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        var icon = new SkeinIcon
        {
            IconName = FileSymbolFor(entry),
            Width = 34,
            Height = 34,
            StrokeBrush = entry.IsDirectory ? palette.BrandInkBrush : new SolidColorBrush(Color.FromArgb(199, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var preview = new Border { Width = 72, Height = 72, CornerRadius = new CornerRadius(10), Background = palette.SurfaceFillBrush, Child = icon };
        AttachThumb(entry, preview, icon);
        stack.Children.Add(preview);
        stack.Children.Add(new TextBlock
        {
            Text = s.FormatEntryTitle(entry),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(214, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B)),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2
        });
        if (!entry.IsDirectory)
        {
            stack.Children.Add(new TextBlock
            {
                Text = FileSizeFormatter.Format(entry.SizeBytes, s.Language),
                FontSize = 10.5,
                Foreground = muted,
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }
        host.Children.Add(stack);

        Border? checkBadge = null;
        SkeinIcon? checkIcon = null;
        if (_isSelectionMode)
        {
            (checkBadge, checkIcon) = MakeSelectionMark(selected, palette);
            checkBadge.HorizontalAlignment = HorizontalAlignment.Left;
            checkBadge.VerticalAlignment = VerticalAlignment.Top;
            host.Children.Add(checkBadge);
        }

        return WrapInteractiveEntry(host, entry, selected, cornerRadius: 12, isFolderCard: true, isMediaTile: false, tileBorder: null, checkBadge, checkIcon, s, palette);
    }

    private FrameworkElement BuildSmallIconCell(StorageEntry entry, bool selected, Strings s, SkeinLinkColorSet palette, SolidColorBrush muted)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Padding = new Thickness(9, 0, 9, 0), Height = 42, VerticalAlignment = VerticalAlignment.Center };
        Border? checkBadge = null;
        SkeinIcon? checkIcon = null;
        if (_isSelectionMode)
        {
            (checkBadge, checkIcon) = MakeSelectionMark(selected, palette);
            row.Children.Add(checkBadge);
        }
        var icon = new SkeinIcon
        {
            IconName = FileSymbolFor(entry),
            Width = 15,
            Height = 15,
            StrokeBrush = entry.IsDirectory ? palette.BrandInkBrush : muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var preview = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(6), Background = palette.SurfaceFillBrush, Child = icon };
        AttachThumb(entry, preview, icon);
        row.Children.Add(preview);
        row.Children.Add(new TextBlock
        {
            Text = s.FormatEntryTitle(entry),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(204, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            MaxLines = 1
        });
        return WrapInteractiveEntry(row, entry, selected, cornerRadius: 9, isFolderCard: true, isMediaTile: false, tileBorder: null, checkBadge, checkIcon, s, palette);
    }

    private void BuildMediaSections(
        IReadOnlyList<StorageEntry> entries,
        FileBrowserViewMode viewMode,
        IReadOnlySet<string> selectedIds,
        Strings s,
        SkeinLinkColorSet palette,
        SolidColorBrush muted)
    {
        MediaSectionsContainer.Children.Clear();
        bool large = viewMode == FileBrowserViewMode.LargeIcons;
        int cols = large ? 4 : 6;
        double tileHeight = large ? 132 : 86;

        var today = DateTime.Now.Date;
        var yesterday = today.AddDays(-1);
        var culture = s.Language == AppLanguage.Ru ? new CultureInfo("ru-RU") : CultureInfo.InvariantCulture;

        var order = new List<string>();
        var groups = new Dictionary<string, List<StorageEntry>>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.IsDirectory) continue;
            long ts = FileBrowserStore.CaptureDate(entry);
            string title;
            if (ts <= 0)
            {
                title = s.MediaAll;
            }
            else
            {
                var date = DateTimeOffset.FromUnixTimeMilliseconds(ts).ToLocalTime().Date;
                title = date == today ? s.TodayLabel
                    : date == yesterday ? s.YesterdayLabel
                    : date.ToString("d MMMM yyyy", culture);
            }
            if (!groups.TryGetValue(title, out var list))
            {
                order.Add(title);
                list = [];
                groups[title] = list;
            }
            list.Add(entry);
        }

        foreach (var title in order)
        {
            var secStack = new StackPanel { Spacing = 12 };
            secStack.Children.Add(new TextBlock
            {
                Text = title.ToUpper(culture),
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                CharacterSpacing = 35,
                Foreground = muted,
                Margin = new Thickness(4, 0, 0, 0)
            });

            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
            for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var items = groups[title];
            int rows = (items.Count + cols - 1) / cols;
            for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int i = 0; i < items.Count; i++)
            {
                var entry = items[i];
                var cell = BuildMediaTile(entry, tileHeight, selectedIds.Contains(entry.EntryId), s, palette, muted);
                Grid.SetRow(cell, i / cols);
                Grid.SetColumn(cell, i % cols);
                grid.Children.Add(cell);
            }
            secStack.Children.Add(grid);
            MediaSectionsContainer.Children.Add(secStack);
        }
    }

    private FrameworkElement BuildMediaTile(StorageEntry entry, double tileHeight, bool selected, Strings s, SkeinLinkColorSet palette, SolidColorBrush muted)
    {
        var host = new Grid { Height = tileHeight };
        var icon = new SkeinIcon
        {
            IconName = FileSymbolFor(entry),
            Width = 28,
            Height = 28,
            StrokeBrush = muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var strokeIdle = new SolidColorBrush(Color.FromArgb(26, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var tileBorder = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = palette.SurfaceFillBrush,
            BorderBrush = selected ? palette.SelectionInkBrush : strokeIdle,
            BorderThickness = new Thickness(selected ? 2 : 1),
            Child = icon
        };
        host.Children.Add(tileBorder);
        AttachThumb(entry, tileBorder, icon);

        if (entry.MimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            host.Children.Add(new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.FromArgb(145, 0, 0, 0)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 6, 6),
                IsHitTestVisible = false,
                Child = new SkeinIcon
                {
                    IconName = "play-fill",
                    Width = 9,
                    Height = 9,
                    StrokeBrush = new SolidColorBrush(Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
        }

        Border? checkBadge = null;
        SkeinIcon? checkIcon = null;
        if (_isSelectionMode)
        {
            (checkBadge, checkIcon) = MakeSelectionMark(selected, palette);
            checkBadge.HorizontalAlignment = HorizontalAlignment.Left;
            checkBadge.VerticalAlignment = VerticalAlignment.Top;
            checkBadge.Margin = new Thickness(6);
            host.Children.Add(checkBadge);
        }

        return WrapInteractiveEntry(host, entry, selected, cornerRadius: 10, isFolderCard: false, isMediaTile: true, tileBorder, checkBadge, checkIcon, s, palette);
    }

    private static (Border Badge, SkeinIcon Check) MakeSelectionMark(bool selected, SkeinLinkColorSet palette)
    {
        var check = new SkeinIcon
        {
            IconName = "check",
            Width = 11,
            Height = 11,
            StrokeBrush = new SolidColorBrush(palette.OnSurface.R > 128 ? Color.FromArgb(255, 15, 23, 42) : Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = selected ? Visibility.Visible : Visibility.Collapsed
        };
        var badge = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1.5),
            Background = selected ? palette.SelectionInkBrush : new SolidColorBrush(Color.FromArgb(64, 0, 0, 0)),
            BorderBrush = selected ? palette.SelectionInkBrush : new SolidColorBrush(Color.FromArgb(145, 255, 255, 255)),
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Child = check
        };
        return (badge, check);
    }

    private Grid WrapInteractiveEntry(
        FrameworkElement content,
        StorageEntry entry,
        bool selected,
        double cornerRadius,
        bool isFolderCard,
        bool isMediaTile,
        Border? tileBorder,
        Border? checkBadge,
        SkeinIcon? checkIcon,
        Strings s,
        SkeinLinkColorSet palette)
    {
        var radius = new CornerRadius(cornerRadius);
        var selectedBg = new Border
        {
            Background = palette.OnSurfaceBrush,
            CornerRadius = radius,
            Opacity = isMediaTile ? 0 : (selected ? 0.13 : (isFolderCard ? 0.035 : 0.0)),
            IsHitTestVisible = false
        };
        var hoverBg = new Border
        {
            Background = palette.OnSurfaceBrush,
            CornerRadius = radius,
            Opacity = 0,
            IsHitTestVisible = false
        };

        var container = new Grid
        {
            Background = new SolidColorBrush(Colors.Transparent),
            CornerRadius = radius,
            IsTapEnabled = true,
            IsDoubleTapEnabled = true,
            IsRightTapEnabled = true
        };
        container.Children.Add(selectedBg);
        container.Children.Add(content);
        container.Children.Add(hoverBg);
        ToolTipService.SetToolTip(container, entry.Name);

        var visual = new EntryVisual
        {
            SelectedBg = selectedBg,
            HoverBg = hoverBg,
            TileBorder = tileBorder,
            CheckBadge = checkBadge,
            CheckIcon = checkIcon,
            IsFolderCard = isFolderCard,
            IsMediaTile = isMediaTile
        };
        _entryVisuals[entry.EntryId] = visual;

        container.PointerEntered += (_, _) =>
        {
            visual.IsHovered = true;
            MotionHelper.AnimateOpacity(hoverBg, 0.06, HoverDuration);
        };
        container.PointerExited += (_, _) =>
        {
            visual.IsHovered = false;
            MotionHelper.AnimateOpacity(hoverBg, 0.0, TimeSpan.FromMilliseconds(200));
        };
        container.PointerPressed += (_, e) =>
        {
            var pt = e.GetCurrentPoint(container);
            if (!pt.Properties.IsLeftButtonPressed) return;
            HandleEntryClick(entry);
            e.Handled = true;
        };
        container.DoubleTapped += (_, e) =>
        {
            HandleEntryDoubleClick(entry);
            e.Handled = true;
        };
        container.RightTapped += (_, e) =>
        {
            ShowContextMenu(container, entry, s);
            e.Handled = true;
        };

        return container;
    }

    private void HandleEntryClick(StorageEntry entry)
    {
        bool ctrl = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
        bool shift = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0;
        var b = _host.FileBrowser;

        long now = Environment.TickCount64;
        uint dblMs = GetDoubleClickTime();
        bool isSecondClickOfDouble = _lastClickEntryId == entry.EntryId && (now - _lastClickTicks) <= (dblMs > 0 ? dblMs : 500);
        _lastClickEntryId = entry.EntryId;
        _lastClickTicks = now;

        if (isSecondClickOfDouble && !entry.IsDirectory && !ctrl && !shift && !_isSelectionMode)
            return;

        if (_isSelectionMode)
        {
            b.Select(entry, ctrl: true);
        }
        else if (entry.IsDirectory && !ctrl && !shift)
        {
            _host.OpenFileBrowserDirectory(entry);
        }
        else if (b.IsMediaDirectory && !ctrl && !shift && b.SelectedEntryIds.Count == 1 && b.SelectedEntryIds.Contains(entry.EntryId))
        {
            b.ClearSelection();
        }
        else
        {
            b.Select(entry, ctrl, shift);
        }
    }

    private void HandleEntryDoubleClick(StorageEntry entry)
    {
        if (entry.IsDirectory) return;
        var b = _host.FileBrowser;
        if (b.SelectedEntryIds.Count != 1 || !b.SelectedEntryIds.Contains(entry.EntryId))
            b.Select(entry);
        _host.DownloadFileBrowserEntry(entry);
    }

    private void ShowContextMenu(FrameworkElement anchor, StorageEntry entry, Strings s)
    {
        var b = _host.FileBrowser;
        if (!b.SelectedEntryIds.Contains(entry.EntryId))
            b.Select(entry);

        var menu = new MenuFlyout();
        if (!entry.IsDirectory)
        {
            var preview = new MenuFlyoutItem { Text = s.PreviewLabel };
            preview.Click += (_, _) => _host.PreviewFileBrowserEntry(entry);
            menu.Items.Add(preview);
        }
        var copy = new MenuFlyoutItem { Text = s.Copy };
        copy.Click += (_, _) => _host.CopyFileBrowserSelection();
        menu.Items.Add(copy);

        var dup = new MenuFlyoutItem { Text = s.DuplicateLabel };
        dup.Click += (_, _) => _host.DuplicateFileBrowserSelection();
        menu.Items.Add(dup);

        if (b.SelectedEntryIds.Count == 1)
        {
            var rename = new MenuFlyoutItem { Text = s.RenameLabel };
            rename.Click += (_, _) => Rename_Click(this, new RoutedEventArgs());
            menu.Items.Add(rename);
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        var del = new MenuFlyoutItem { Text = s.DeleteLabel };
        del.Click += (_, _) => Delete_Click(this, new RoutedEventArgs());
        menu.Items.Add(del);
        menu.ShowAt(anchor);
    }

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Space || _searchFocused) return;
        var selected = SelectedEntries();
        if (selected.Count == 1 && !selected[0].IsDirectory)
        {
            _host.PreviewFileBrowserEntry(selected[0]);
            e.Handled = true;
        }
    }

    private void ContentScroll_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!_host.FileBrowser.HasMore || _host.FileBrowser.IsLoading) return;
        if (ContentScroll.ScrollableHeight > 0 && ContentScroll.VerticalOffset >= ContentScroll.ScrollableHeight - 240)
            _host.LoadMoreFileBrowser();
    }

    private void AttachThumb(StorageEntry entry, Border border, SkeinIcon icon)
    {
        if (entry.IsDirectory) return;
        if (!entry.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
            !entry.MimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) &&
            entry.MimeType != "application/pdf") return;

        _thumbBorders[entry.EntryId] = border;
        _thumbIcons[entry.EntryId] = icon;
        if (_host.FileBrowser.GetThumbnail(entry.EntryId) is { Length: > 0 } cached)
            _ = ApplyThumbnailAsync(border, icon, cached);
        else if (_host.IsConnected)
            _host.RequestFileBrowserThumbnail(entry, 256);
    }

    private async Task ApplyThumbnailAsync(Border border, SkeinIcon? icon, byte[] data)
    {
        var source = await ExifImageLoader.DecodeWithExifAsync(data, 320);
        if (_closed || source is null || !border.IsLoaded) return;
        border.Opacity = 0.25;
        border.Background = new ImageBrush { ImageSource = source, Stretch = Stretch.UniformToFill };
        if (icon is not null) icon.Visibility = Visibility.Collapsed;
        MotionHelper.AnimateOpacity(border, 1.0, TimeSpan.FromMilliseconds(180));
    }

    private static string FileSymbolFor(StorageEntry entry)
    {
        if (entry.IsDirectory) return "folder";
        if (entry.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return "photo";
        if (entry.MimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)) return "video";
        if (entry.MimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)) return "music";
        return "file";
    }

    private static string SidebarSymbolFor(string name) => name.ToLowerInvariant() switch
    {
        "download" or "downloads" => "download",
        "dcim" or "pictures" => "photo",
        "music" => "music",
        "movies" => "video",
        _ => "file"
    };

    private void BackClose_Click(object sender, RoutedEventArgs e) => Close();
    private void Back_Click(object sender, RoutedEventArgs e) => _host.FileBrowserBack();
    private void Forward_Click(object sender, RoutedEventArgs e) => _host.FileBrowserForward();
    private void Reload_Click(object sender, RoutedEventArgs e) => _host.ReloadFileBrowser();
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => _host.FileBrowser.SearchQuery = SearchBox.Text;

    private void SelectionMode_Click(object sender, RoutedEventArgs e)
    {
        _isSelectionMode = !_isSelectionMode;
        if (!_isSelectionMode) _host.FileBrowser.ClearSelection();
        Refresh();
    }

    private void ViewMode_Click(object sender, RoutedEventArgs e)
    {
        var s = new Strings(_host.Settings.Language);
        var current = CurrentViewMode;
        var menu = new MenuFlyout();
        void Add(FileBrowserViewMode mode, string label)
        {
            var item = new ToggleMenuFlyoutItem { Text = label, IsChecked = current == mode };
            item.Click += (_, _) =>
            {
                if (_host.FileBrowser.IsMediaDirectory) _mediaViewMode = mode;
                else _folderViewMode = mode;
                Refresh();
            };
            menu.Items.Add(item);
        }
        Add(FileBrowserViewMode.LargeIcons, s.ViewLargeIcons);
        Add(FileBrowserViewMode.SmallIcons, s.ViewSmallIcons);
        Add(FileBrowserViewMode.List, s.ViewList);
        menu.ShowAt(ViewModeButton);
    }

    private void SortHeader(FileBrowserSortField field)
    {
        var b = _host.FileBrowser;
        bool asc = b.SortField == field ? !b.SortAscending : field == FileBrowserSortField.Name;
        b.SetSort(field, asc);
    }

    private void SortNameHeader_Click(object sender, RoutedEventArgs e) => SortHeader(FileBrowserSortField.Name);
    private void SortSizeHeader_Click(object sender, RoutedEventArgs e) => SortHeader(FileBrowserSortField.Size);
    private void SortModifiedHeader_Click(object sender, RoutedEventArgs e) => SortHeader(FileBrowserSortField.Modified);

    private async void Upload_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var files = await picker.PickMultipleFilesAsync();
            if (files is { Count: > 0 })
                _host.UploadFilesToCurrentBrowserDirectory(files.Select(f => f.Path));
        }
        catch { }
    }

    private async void Destination_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null && !string.IsNullOrEmpty(folder.Path))
                _host.SetFileDownloadDirectory(folder.Path);
        }
        catch { }
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems) && !string.IsNullOrEmpty(_host.FileBrowser.CurrentLocation.Id))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            MotionHelper.AnimateOpacity(DropOverlay, 1.0, TimeSpan.FromMilliseconds(160));
        }
    }

    private void Root_DragLeave(object sender, DragEventArgs e)
    {
        MotionHelper.AnimateOpacity(DropOverlay, 0.0, TimeSpan.FromMilliseconds(160));
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        MotionHelper.AnimateOpacity(DropOverlay, 0.0, TimeSpan.FromMilliseconds(140));
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        var paths = items.OfType<StorageFile>().Select(f => f.Path).ToList();
        if (paths.Count > 0) _host.UploadFilesToCurrentBrowserDirectory(paths);
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        var entry = SelectedEntries().FirstOrDefault(x => !x.IsDirectory);
        if (entry is not null) _host.PreviewFileBrowserEntry(entry);
    }

    private void Download_Click(object sender, RoutedEventArgs e)
    {
        foreach (var entry in SelectedEntries()) _host.DownloadFileBrowserEntry(entry);
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => _host.CopyFileBrowserSelection();
    private void Paste_Click(object sender, RoutedEventArgs e) => _host.PasteFileBrowserSelection();
    private void Duplicate_Click(object sender, RoutedEventArgs e) => _host.DuplicateFileBrowserSelection();

    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        var entry = SelectedEntries().FirstOrDefault();
        if (entry is null) return;
        var s = new Strings(_host.Settings.Language);
        var box = new TextBox { Text = entry.Name };
        var dlg = new ContentDialog
        {
            Title = s.RenameLabel,
            Content = box,
            PrimaryButtonText = s.RenameLabel,
            CloseButtonText = s.Cancel,
            XamlRoot = RootGrid.XamlRoot
        };
        SkeinLinkPalette.ApplyDialog(dlg, RootGrid.ActualTheme);
        if (await dlg.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
            _host.RenameFileBrowserSelection(box.Text.Trim());
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var items = SelectedEntries();
        if (items.Count == 0) return;
        var s = new Strings(_host.Settings.Language);
        var dlg = new ContentDialog
        {
            Title = s.DeleteConfirmTitle,
            Content = s.DeleteConfirmBody,
            PrimaryButtonText = s.DeleteLabel,
            CloseButtonText = s.Cancel,
            XamlRoot = RootGrid.XamlRoot
        };
        SkeinLinkPalette.ApplyDialog(dlg, RootGrid.ActualTheme);
        if (await dlg.ShowAsync() == ContentDialogResult.Primary)
            _host.DeleteFileBrowserSelection();
    }

    private List<StorageEntry> SelectedEntries()
    {
        var ids = _host.FileBrowser.SelectedEntryIds;
        return _host.FileBrowser.Entries.Where(e => ids.Contains(e.EntryId)).ToList();
    }

    private double GetDpiScale()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        uint dpi = GetDpiForWindow(hwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();
}

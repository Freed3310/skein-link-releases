using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.Core.Notifications;
using SkeinLink.Transports;
using Windows.System;
using Windows.UI;

namespace SkeinLink.App.UI.Views;

public sealed partial class NotificationsPickerView : UserControl
{
    private static readonly TimeSpan FocusDuration = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan HoverDuration = TimeSpan.FromMilliseconds(220);

    private SkeinLinkHost? _host;
    private Strings _strings = new(SkeinLink.Core.Settings.AppLanguage.Ru);
    private ElementTheme _theme = ElementTheme.Dark;
    private string _query = string.Empty;
    private bool _searchFocused;
    private bool _searchHovered;

    private string _togglesStructureKey = string.Empty;
    private IReadOnlyList<NotificationMirrorApp> _apps = [];
    private string _appsStructureKey = string.Empty;

    private MacToggleControl? _mainToggle;
    private MacToggleControl? _allAppsToggle;
    private MacToggleControl? _dndToggle;
    private MacToggleControl? _iconToggle;
    private MacToggleControl? _soundToggle;
    private TextBlock? _dndSubtitle;
    private DesktopApps _desktopApps = new([]);
    private readonly Dictionary<string, (Button Row, MacToggleControl Toggle, TextBlock Status)> _dedupRows = new();
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _refreshing;
    private readonly Dictionary<string, MacToggleControl> _appToggles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BitmapImage> _iconBitmapCache = new(StringComparer.OrdinalIgnoreCase);

    public NotificationsPickerView()
    {
        InitializeComponent();
        Loaded += (_, _) => { _refresh.Start(); RefreshDesktopApps(); };
        Unloaded += (_, _) => _refresh.Stop();
        _refresh.Tick += (_, _) => RefreshDesktopApps();
    }

    private async void RefreshDesktopApps()
    {
        if (_refreshing || _host is null || !IsLoaded) return;
        _refreshing = true;
        try
        {
            var snapshot = await Task.Run(_host.DesktopAppsSnapshot);
            if (!IsLoaded || _host is null) return;
            _desktopApps = snapshot;
            if (_apps.Any(app => _dedupRows.ContainsKey(app.AppId) !=
                    (_desktopApps.Match(app.AppId, app.AppName) is not null)))
                UpdateApps(_host, _strings, _theme);
            else
                UpdateDedupRows(_host, _theme);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine(ex.Message);
        }
        finally { _refreshing = false; }
    }

    public void ResetSearch()
    {
        _query = string.Empty;
        SearchBox.Text = string.Empty;
        ClearSearchButton.Visibility = Visibility.Collapsed;
        _appsStructureKey = string.Empty;
    }

    public void Update(SkeinLinkHost host, Strings s, ElementTheme theme)
    {
        _host = host;
        _strings = s;
        _theme = theme;

        var palette = SkeinLinkPalette.ForTheme(theme);
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var divider = palette.DividerBrush;

        DescriptionText.Text = s.NotificationsPickerDescription;
        DescriptionText.Foreground = muted;

        if (host.NotificationPermissionRequired)
        {
            PermissionBanner.Visibility = Visibility.Visible;
            PermissionBanner.Background = new SolidColorBrush(Color.FromArgb(26, palette.DangerInk.R, palette.DangerInk.G, palette.DangerInk.B));
            PermissionBanner.BorderBrush = new SolidColorBrush(Color.FromArgb(88, palette.DangerInk.R, palette.DangerInk.G, palette.DangerInk.B));
            PermissionText.Text = s.NotifPermissionWarning;
            PermissionText.Foreground = palette.OnSurfaceBrush;
            OpenSettingsButton.Content = new TextBlock { Text = s.OpenWindowsSettings, FontSize = 11.5, Foreground = palette.OnSurfaceBrush };
            OpenSettingsButton.Background = palette.SurfaceFillBrush;
            OpenSettingsButton.BorderBrush = palette.SurfaceStrokeBrush;
            RefreshPermissionButton.Content = new TextBlock { Text = s.RefreshStatus, FontSize = 11.5, Foreground = palette.OnSurfaceBrush };
            RefreshPermissionButton.Background = palette.SurfaceFillBrush;
            RefreshPermissionButton.BorderBrush = palette.SurfaceStrokeBrush;
        }
        else
        {
            PermissionBanner.Visibility = Visibility.Collapsed;
        }

        TogglesCard.Background = palette.SurfaceFillBrush;
        TogglesCard.BorderBrush = palette.SurfaceStrokeBrush;

        string togglesKey = $"{(int)s.Language}|{(int)theme}";
        if (togglesKey != _togglesStructureKey)
        {
            _togglesStructureKey = togglesKey;
            BuildTogglesCard(palette, muted, divider);
        }
        UpdateTogglesInPlace(host, s, theme);

        AppsHeaderText.Text = s.NotifAppsHeader;
        AppsHeaderText.Foreground = muted;

        SearchSurface.Background = palette.SurfaceFillBrush;
        SearchSurface.BorderBrush = palette.SurfaceStrokeBrush;
        SearchHoverBg.Background = palette.OnSurfaceBrush;
        SearchFocusRing.BorderBrush = palette.SelectionInkBrush;
        SearchIcon.StrokeBrush = muted;
        SearchBox.PlaceholderText = s.NotifSearchPlaceholder;
        SearchBox.Foreground = palette.OnSurfaceBrush;
        ClearSearchIcon.StrokeBrush = muted;
        ClearSearchButton.Visibility = string.IsNullOrEmpty(_query) ? Visibility.Collapsed : Visibility.Visible;

        AppsCard.Background = palette.SurfaceFillBrush;
        AppsCard.BorderBrush = palette.SurfaceStrokeBrush;

        UpdateApps(host, s, theme);
    }

    private void UpdateApps(SkeinLinkHost host, Strings s, ElementTheme theme)
    {
        var apps = host.NotificationMirror.Search(_query);
        _apps = apps;
        string appsKey = $"{(int)s.Language}|{(int)theme}|{_query}|" +
            string.Join(";", apps.Select(a => $"{a.AppId}:{a.AppName}:{a.IconFileName}:{_desktopApps.Match(a.AppId, a.AppName) is not null}"));

        if (appsKey != _appsStructureKey)
        {
            _appsStructureKey = appsKey;
            var palette = SkeinLinkPalette.ForTheme(theme);
            var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
            var divider = palette.DividerBrush;
            BuildAppsList(apps, host, palette, muted, divider);
        }
        UpdateDedupRows(host, theme);
        foreach (var (appId, toggle) in _appToggles)
            toggle.SetState(host.NotificationMirror.IsEnabled(appId), theme, isEnabled: true, animate: true);
    }

    private void BuildTogglesCard(SkeinLinkColorSet palette, SolidColorBrush muted, SolidColorBrush divider)
    {
        TogglesStack.Children.Clear();

        var (r1, t1, _) = MakeToggleRow(palette, muted, _strings.ShowNotificationsFromAndroid, null,
            _host!.Settings.NotificationsEnabled,
            next => _host?.UpdateSettings(cfg => cfg.NotificationsEnabled = next));
        _mainToggle = t1;
        TogglesStack.Children.Add(r1);
        TogglesStack.Children.Add(new Rectangle { Height = 1, Fill = divider });

        var (r2, t2, sub2) = MakeToggleRow(palette, muted, _strings.RespectDndTitle,
            _strings.RespectDndSubtitle(_host.AndroidDeviceName),
            _host.Settings.SuppressNotificationsDuringAndroidDnd,
            next => _host?.UpdateSettings(cfg => cfg.SuppressNotificationsDuringAndroidDnd = next));
        _dndToggle = t2;
        _dndSubtitle = sub2;
        TogglesStack.Children.Add(r2);
        TogglesStack.Children.Add(new Rectangle { Height = 1, Fill = divider });

        var (r3, t3, _) = MakeToggleRow(palette, muted, _strings.ShowAppIconTitle, _strings.ShowAppIconSubtitle,
            _host.Settings.ShowNotificationAppIcon,
            next => _host?.UpdateSettings(cfg => cfg.ShowNotificationAppIcon = next));
        _iconToggle = t3;
        TogglesStack.Children.Add(r3);
        TogglesStack.Children.Add(new Rectangle { Height = 1, Fill = divider });

        var (r4, t4, _) = MakeToggleRow(palette, muted, _strings.PlayNotifSoundTitle, _strings.PlayNotifSoundSubtitle,
            _host.Settings.PlayNotificationSound,
            next => _host?.UpdateSettings(cfg => cfg.PlayNotificationSound = next));
        _soundToggle = t4;
        TogglesStack.Children.Add(r4);

        var (allRow, allToggle, _) = MakeToggleRow(palette, muted, _strings.AllApps, null,
            _host.AllNotificationAppsEnabled, next => _host?.SetAllNotificationAppsEnabled(next), clickable: true);
        _allAppsToggle = allToggle;
        AllAppsCard.Background = palette.SurfaceFillBrush;
        AllAppsCard.BorderBrush = palette.SurfaceStrokeBrush;
        AllAppsCard.Child = allRow;
    }

    private void UpdateTogglesInPlace(SkeinLinkHost host, Strings s, ElementTheme theme)
    {
        if (_dndSubtitle is not null) _dndSubtitle.Text = s.RespectDndSubtitle(host.AndroidDeviceName);
        AllAppsCard.Visibility = host.NotificationMirror.GetApps().Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _allAppsToggle?.SetState(host.AllNotificationAppsEnabled, theme, isEnabled: true, animate: true);
        _mainToggle?.SetState(host.Settings.NotificationsEnabled, theme, isEnabled: true, animate: true);
        _dndToggle?.SetState(host.Settings.SuppressNotificationsDuringAndroidDnd, theme, isEnabled: true, animate: true);
        _iconToggle?.SetState(host.Settings.ShowNotificationAppIcon, theme, isEnabled: true, animate: true);
        _soundToggle?.SetState(host.Settings.PlayNotificationSound, theme, isEnabled: true, animate: true);
    }

    private (FrameworkElement Row, MacToggleControl Toggle, TextBlock? Subtitle) MakeToggleRow(
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        string title,
        string? subtitle,
        bool value,
        Action<bool> onChanged,
        bool clickable = false,
        bool compact = false)
    {
        var grid = new Grid
        {
            ColumnSpacing = 12,
            Padding = compact ? new Thickness(62, 9, 8, 9) : new Thickness(16, 12, 8, 12),
            MinHeight = compact || subtitle is null ? 48 : 58,
            Background = new SolidColorBrush(Colors.Transparent)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var textStack = new StackPanel { Spacing = compact ? 4 : 3, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = compact ? 11 : 12.5,
            FontWeight = compact ? Microsoft.UI.Text.FontWeights.Medium : Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = palette.OnSurfaceBrush,
            TextWrapping = TextWrapping.Wrap
        });
        TextBlock? subBlock = null;
        if (!string.IsNullOrEmpty(subtitle))
        {
            subBlock = new TextBlock
            {
                Text = subtitle,
                FontSize = 11,
                Foreground = muted,
                TextWrapping = TextWrapping.Wrap
            };
            textStack.Children.Add(subBlock);
        }

        var toggle = new MacToggleControl { VerticalAlignment = VerticalAlignment.Center };
        toggle.SetState(value, _theme, isEnabled: true, animate: false);
        toggle.ToggledByUser += onChanged;

        Grid.SetColumn(textStack, 0);
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(textStack);
        grid.Children.Add(toggle);

        if (clickable)
        {
            var button = new Button
            {
                Style = Application.Current.Resources["MacSurfaceButtonStyle"] as Style,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0), CornerRadius = new CornerRadius(0),
                Background = new SolidColorBrush(Colors.Transparent),
                Content = grid
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, title);
            button.Click += (_, _) => onChanged(!toggle.IsOn);
            return (button, toggle, subBlock);
        }
        return (grid, toggle, subBlock);
    }

    private void BuildAppsList(
        IReadOnlyList<NotificationMirrorApp> apps,
        SkeinLinkHost host,
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        SolidColorBrush divider)
    {
        AppsListStack.Children.Clear();
        _appToggles.Clear();
        _dedupRows.Clear();

        if (apps.Count == 0)
        {
            AppsListStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(_query) ? _strings.NotifAppsEmpty : _strings.NotifAppsNoMatches,
                FontSize = 12,
                Foreground = muted,
                Margin = new Thickness(16, 16, 16, 16),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        var monogramBg = new SolidColorBrush(Color.FromArgb(36, palette.BrandInk.R, palette.BrandInk.G, palette.BrandInk.B));

        for (int i = 0; i < apps.Count; i++)
        {
            var app = apps[i];
            if (i > 0) AppsListStack.Children.Add(new Rectangle { Height = 1, Fill = divider });

            var grid = new Grid
            {
                ColumnSpacing = 12,
                Padding = new Thickness(16, 10, 8, 10),
                MinHeight = 54,
                Background = new SolidColorBrush(Colors.Transparent)
            };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBox = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(9),
                Background = monogramBg
            };

            var iconPath = host.NotificationMirror.GetIconFilePath(app.AppId);
            if (iconPath is not null)
            {
                if (!_iconBitmapCache.TryGetValue(iconPath, out var bmp))
                {
                    try
                    {
                        bmp = new BitmapImage(new Uri(iconPath)) { DecodePixelWidth = 68, DecodePixelHeight = 68 };
                        _iconBitmapCache[iconPath] = bmp;
                    }
                    catch
                    {
                        bmp = null;
                    }
                }
                if (bmp is not null)
                {
                    iconBox.Background = new ImageBrush { ImageSource = bmp, Stretch = Stretch.UniformToFill };
                }
                else
                {
                    iconBox.Child = MakeMonogram(app.AppName, palette);
                }
            }
            else
            {
                iconBox.Child = MakeMonogram(app.AppName, palette);
            }

            var nameText = new TextBlock
            {
                Text = app.AppName,
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.OnSurfaceBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            string capturedId = app.AppId;
            var toggle = new MacToggleControl { VerticalAlignment = VerticalAlignment.Center };
            toggle.SetState(host.NotificationMirror.IsEnabled(app.AppId), _theme, isEnabled: true, animate: false);
            toggle.ToggledByUser += next => _host?.SetNotificationAppEnabled(capturedId, next);
            _appToggles[app.AppId] = toggle;

            Grid.SetColumn(iconBox, 0);
            Grid.SetColumn(nameText, 1);
            Grid.SetColumn(toggle, 2);
            grid.Children.Add(iconBox);
            grid.Children.Add(nameText);
            grid.Children.Add(toggle);

            AppsListStack.Children.Add(grid);
            if (_desktopApps.Match(app.AppId, app.AppName) is { } match)
            {
                AppsListStack.Children.Add(new Rectangle { Height = 1, Fill = divider, Margin = new Thickness(62, 0, 0, 0) });
                var (row, dedup, status) = MakeToggleRow(palette, muted, _strings.DedupAppTitle,
                    _strings.DedupStatus(match.Name, match.Running),
                    !host.Settings.NotificationDedupExceptions.Contains(capturedId),
                    next => _host?.SetNotificationDedup(next, capturedId), clickable: true, compact: true);
                _dedupRows[capturedId] = ((Button)row, dedup, status!);
                AppsListStack.Children.Add(row);
            }
        }
    }

    private static TextBlock MakeMonogram(string appName, SkeinLinkColorSet palette)
    {
        var ch = string.IsNullOrWhiteSpace(appName) ? "?" : appName.Trim()[..1].ToUpperInvariant();
        return new TextBlock
        {
            Text = ch,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = palette.OnSurfaceBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private void UpdateDedupRows(SkeinLinkHost host, ElementTheme theme)
    {
        const bool enabled = true;
        foreach (var app in _apps)
        {
            if (!_dedupRows.TryGetValue(app.AppId, out var item) ||
                _desktopApps.Match(app.AppId, app.AppName) is not { } match) continue;
            item.Row.IsEnabled = enabled;
            var status = _strings.DedupStatus(match.Name, match.Running);
            if (item.Status.Text != status) item.Status.Text = status;
            item.Toggle.SetState(!host.Settings.NotificationDedupExceptions.Contains(app.AppId), theme, enabled, animate: true);
        }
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

    private void SearchContainer_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _searchHovered = true;
        if (!_searchFocused) MotionHelper.AnimateOpacity(SearchHoverBg, 0.04, HoverDuration);
    }

    private void SearchContainer_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _searchHovered = false;
        MotionHelper.AnimateOpacity(SearchHoverBg, 0.0, HoverDuration);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _query = SearchBox.Text;
        if (_host is not null) Update(_host, _strings, _theme);
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus(FocusState.Programmatic);
    }

    private async void OpenWindowsSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await Launcher.LaunchUriAsync(new Uri("ms-settings:notifications"));
        }
        catch { }
    }

    private void RefreshPermission_Click(object sender, RoutedEventArgs e)
    {
        _host?.RefreshNotificationPermission();
    }
}

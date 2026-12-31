using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.Core.Clipboard;
using SkeinLink.Core.Cloud;
using SkeinLink.Core.Control;
using SkeinLink.Core.Settings;
using SkeinLink.Transports;
using System.Diagnostics;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace SkeinLink.App.UI.Views;

public sealed partial class SettingsView : UserControl
{
    private static readonly TimeSpan FocusDuration = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan HoverDuration = TimeSpan.FromMilliseconds(220);

    private string? _selectedSection;
    private string _query = string.Empty;
    private string _lastRenderKey = string.Empty;
    private SkeinLinkHost? _host;
    private Strings _strings = new(AppLanguage.Ru);
    private ElementTheme _theme = ElementTheme.Dark;
    private bool _searchFocused;
    private bool _searchHovered;
    private bool _mediaImportModeExpanded;
    private bool _ucSideExpanded;
    private bool _ucRecordingShortcut;
    private string? _ucShortcutError;

    private MacToggleControl? _syncClipToggle;
    private MacToggleControl? _musicWidgetToggle;
    private MacToggleControl? _filesSubfolderToggle;
    private MacToggleControl? _mediaImportToggle;
    private MacToggleControl? _callRingtoneToggle;
    private MacToggleControl? _callWidgetToggle;
    private MacToggleControl? _callDndToggle;
    private MacToggleControl? _cloudFallbackToggle;
    private MacToggleControl? _ucEnabledToggle;
    private MacToggleControl? _startPanelEnabledToggle;
    private readonly List<FrameworkElement> _startPanelGroupElements = [];
    private readonly List<(CheckBox Box, Func<AppSettings, bool> Getter)> _startPanelCheckBoxes = [];
    private bool _syncingStartMenuChecks;
    private TextBlock? _ucStatusTitle;
    private TextBlock? _ucStatusSubtitle;
    private SkeinIcon? _ucStatusIcon;
    private TextBlock? _connDeviceSubtitleText;
    private TextBox? _relayTextBox;
    private Border? _relayInputBorder;
    private Button? _relaySaveBtn;
    private Button? _relayCheckBtn;
    private TextBlock? _relayCheckLabel;
    private TextBlock? _relayStatusText;
    private bool _relayFocused;
    private bool _relayDraftInitialized;
    private string _relayDraft = string.Empty;
    private string _lastSavedRelayAddress = string.Empty;
    private bool _relayChecking;
    private string? _relayCheckedAddress;
    private bool _relayAvailable;
    private string? _draggingTransportId;
    private TextBlock? _usbStatus;
    private readonly Dictionary<string, double> _previousRowPositions = new();
    private NotificationsPickerView? _notificationsPicker;
    public Func<IntPtr>? OwnerHwndProvider { get; set; }
    private Button? _clearHistoryBtn;

    public event Action? PageChanged;
    public event Action<AppThemeMode>? ThemeChanged;
    public event Action<AppLanguage?>? LanguageChanged;
    public event Action<List<string>>? PriorityChanged;
    public event Action<bool>? CloudFallbackChanged;
    public event Action<string>? RelayAddressSaved;
    public event Action? UnpairRequested;
    public event Action<string>? ToastRequested;
    public event Action? CallSettingsChanged;

    public SettingsView()
    {
        InitializeComponent();
        Unloaded += (_, _) => CancelUcShortcutRecording(refresh: false);
    }

    public void ResetToOverview()
    {
        CancelUcShortcutRecording(refresh: false);
        _selectedSection = null;
        _mediaImportModeExpanded = false;
        _ucSideExpanded = false;
        _lockDelayExpanded = false;
        _query = string.Empty;
        _lastRenderKey = string.Empty;
        SearchBox.Text = string.Empty;
    }

    public void OpenSection(string sectionId)
    {
        if (_selectedSection != sectionId)
        {
            CancelUcShortcutRecording(refresh: false);
            _mediaImportModeExpanded = false;
            _ucSideExpanded = false;
            _lockDelayExpanded = false;
        }
        _selectedSection = sectionId;
        _lastRenderKey = string.Empty;
        Render();
    }

    private void CancelUcShortcutRecording(bool refresh = true)
    {
        if (!_ucRecordingShortcut) return;
        _ucRecordingShortcut = false;
        _host?.EndUniversalControlShortcutRecording();
        if (refresh) Render();
    }

    public void Update(SkeinLinkHost host, Strings s, ElementTheme theme)
    {
        _host = host;
        _strings = s;
        _theme = theme;

        string key = BuildRenderKey(host, s, theme);
        if (key == _lastRenderKey)
        {
            UpdateInPlace(host, theme);
            return;
        }
        Render();
    }

    private string BuildRenderKey(SkeinLinkHost host, Strings s, ElementTheme theme) =>
        _selectedSection == "notifications" ? $"notifications|{(int)s.Language}|{(int)theme}" :
        $"{_selectedSection}|{_query}|{(int)s.Language}|{host.Settings.FollowSystemLanguage}|{host.Settings.Theme}|{host.Settings.HistoryLimit}|{(int)theme}|{host.IsPaired}|{string.Join(",", host.Settings.TransportPriority)}|{host.Settings.CloudFallbackEnabled}|{host.Settings.RelayAddress}|" +
        $"{host.Settings.ScreenshotFolder}|{host.Settings.FileDownloadDirectory}|{host.Settings.ShowPhoneInExplorer}|{host.ExplorerStatus}|{host.Settings.MediaImportEnabled}|{host.Settings.MediaImportMode}|{_mediaImportModeExpanded}|{host.Settings.MediaImportDirectory}|{host.Settings.SyncFolderPath}|{host.MediaImport.IsImporting}|{host.MediaImport.LastError}|{host.SyncFolder.IsSyncing}|{host.SyncFolder.PendingChanges}|{host.SyncFolder.LastSyncedAt?.ToUnixTimeSeconds()}|{host.SyncFolder.LastError}|{host.Settings.CallCustomRingtonePath}|" +
        $"{host.Settings.UniversalControlEnabled}|{host.Settings.UniversalControlPhoneSide}|{_ucSideExpanded}|{host.Settings.UniversalControlExitShortcut}|{_ucRecordingShortcut}|{_ucShortcutError}|" +
        $"{host.Settings.BleAutoUnlock}|{host.Settings.BleReturnDistance}|{host.HasUnlockData}|{host.UnlockStatus}|{host.Settings.BleAutoLock}|{host.Settings.BleLeaveDistance}|{host.Settings.BleLockDelay}|{host.Settings.BleNearBaselineDbm}|{_lockDelayExpanded}";

    private void UpdateInPlace(SkeinLinkHost host, ElementTheme theme)
    {
        if (_selectedSection == "sync")
        {
            _syncClipToggle?.SetState(host.Settings.ClipboardSyncEnabled, theme, animate: true);

            if (_clearHistoryBtn is not null)
            {
                _clearHistoryBtn.IsEnabled = host.ClipboardHistory.CanClear;
            }
        }
        else if (_selectedSection == "notifications")
        {
            _notificationsPicker?.Update(host, _strings, theme);
        }
        else if (_selectedSection == "music")
        {
            _musicWidgetToggle?.SetState(host.Settings.ShowAndroidMusicWidget, theme, animate: true);
        }
        else if (_selectedSection == "files")
        {
            _filesSubfolderToggle?.SetState(host.Settings.CreateSkeinLinkSubfolder, theme, animate: true);
            _mediaImportToggle?.SetState(host.Settings.MediaImportEnabled, theme, animate: true);
        }
        else if (_selectedSection == "calls")
        {
            _callRingtoneToggle?.SetState(host.Settings.CallPlayRingtone, theme, animate: true);
            _callWidgetToggle?.SetState(host.Settings.CallShowActiveWidget, theme, animate: true);
            _callDndToggle?.SetState(host.Settings.CallRespectDoNotDisturb, theme, animate: true);
        }
        else if (_selectedSection == "connection")
        {
            UpdateConnectionDetailInPlace(host, theme);
        }
        else if (_selectedSection == "lock")
        {
            UpdateLockingDetailInPlace(host, theme);
        }
        else if (_selectedSection == "general")
        {
            var st = SkeinLink.Platform.Windows.Shell.LaunchAtLogin.GetState();
            _launchAtLoginToggle?.SetState(st.IsEffectivelyEnabled, theme, animate: false);
            UpdateGeneralNote(st, SkeinLinkPalette.ForTheme(theme));
        }
        else if (_selectedSection == "start_menu")
        {
            UpdateStartMenuDetailInPlace(host, theme);
        }
        else if (_selectedSection == "about")
        {
            bool chk = Updates?.CheckingManually == true;
            if (_checkUpdatesBtn is not null) _checkUpdatesBtn.IsEnabled = !chk;
            if (_checkUpdatesLabel is not null) _checkUpdatesLabel.Text = chk ? _strings.CheckingForUpdates : _strings.CheckForUpdates;
        }
    }

    private void UpdateConnectionDetailInPlace(SkeinLinkHost host, ElementTheme theme)
    {
        var palette = SkeinLinkPalette.ForTheme(theme);
        if (_usbStatus is not null) UpdateUsbStatus(_usbStatus, host, palette);
        if (_connDeviceSubtitleText is not null)
            _connDeviceSubtitleText.Text = FormatPairedStatus(host);
        _cloudFallbackToggle?.SetState(host.Settings.CloudFallbackEnabled, theme, animate: true);
        UpdateRelayControlsVisuals(palette);
    }

    private void UpdateUsbStatus(TextBlock status, SkeinLinkHost host, SkeinLinkColorSet palette)
    {
        status.Text = host.UsbConnected ? _strings.UsbConnected : host.UsbNeedsDriver ? _strings.UsbDriverHint : "";
        status.Foreground = host.UsbConnected ? palette.BrandInkBrush : palette.OnSurfaceBrush;
        status.Visibility = status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_usbSetupBtn is not null)
        {
            bool showSetup = host.UsbNeedsDriver && !string.IsNullOrEmpty(host.UsbPendingSetupSerial) &&
                SkeinLink.Platform.Windows.AoaHelperInfo.FindSetupScriptPath() is not null;
            _usbSetupBtn.Visibility = showSetup ? Visibility.Visible : Visibility.Collapsed;
            _usbSetupBtn.Tag = host.UsbPendingSetupSerial;
        }
    }

    private string FormatPairedStatus(SkeinLinkHost host)
    {
        if (host.IsConnected) return _strings.PairedStatusConnected;
        if (host.IsConnectingSecondary) return _strings.PairedStatusConnecting;
        return _strings.PairedStatusDisconnected;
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

    private void Render()
    {
        if (_host is null) return;
        _lastRenderKey = BuildRenderKey(_host, _strings, _theme);
        _syncClipToggle = null;
        _musicWidgetToggle = null;
        _filesSubfolderToggle = null;
        _callRingtoneToggle = null;
        _callWidgetToggle = null;
        _callDndToggle = null;
        _mediaImportToggle = null;
        _cloudFallbackToggle = null;
        _pcAutoLockToggle = null;
        _ucEnabledToggle = null;
        _startPanelEnabledToggle = null;
        _startPanelGroupElements.Clear();
        _startPanelCheckBoxes.Clear();
        _ucStatusTitle = null;
        _ucStatusSubtitle = null;
        _ucStatusIcon = null;
        _connDeviceSubtitleText = null;
        _relayTextBox = null;
        _relayInputBorder = null;
        _relaySaveBtn = null;
        _relayCheckBtn = null;
        _relayCheckLabel = null;
        _relayStatusText = null;
        _notificationsPicker = null;
        _clearHistoryBtn = null;

        var palette = SkeinLinkPalette.ForTheme(_theme);
        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var faint = new SolidColorBrush(Color.FromArgb(115, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var divider = palette.DividerBrush;

        if (_selectedSection is null)
        {
            OverviewPanel.Visibility = Visibility.Visible;
            DetailPanel.Visibility = Visibility.Collapsed;

            SubtitleText.Text = _strings.SettingsSubtitle;
            SubtitleText.Foreground = muted;
            SearchSurface.Background = palette.SurfaceFillBrush;
            SearchSurface.BorderBrush = palette.SurfaceStrokeBrush;
            SearchHoverBg.Background = palette.OnSurfaceBrush;
            SearchFocusRing.BorderBrush = palette.SelectionInkBrush;
            SearchIcon.StrokeBrush = muted;
            SearchBox.PlaceholderText = _strings.SearchSettings;
            SearchBox.Foreground = palette.OnSurfaceBrush;

            SectionsCard.Background = palette.SurfaceFillBrush;
            SectionsCard.BorderBrush = palette.SurfaceStrokeBrush;

            (string Id, string Icon, string Title, string Detail)[] sections =
            [
                ("connection", "wifi", _strings.SecConnection, _strings.SecConnectionDetail),
                ("sync", "sync", _strings.SecSync, _strings.SettingsClipboardDetail),
                ("notifications", "bell", _strings.SecNotifications, _strings.SecNotificationsDetail),
                ("files", "folder", _strings.SecFiles, _strings.SecFilesDetail),
                ("calls", "call", _strings.SecCalls, _strings.SecCallsDetail),
                ("mirror", "screen", _strings.SecMirror, _strings.SecMirrorDetail),
                ("lock", "lock", _strings.SecLock, _strings.SecLockDetail),
                ("appearance", "sun", _strings.SecAppearance, _strings.SecAppearanceDetail),
                ("start_menu", "grid", _strings.SecStartMenu, _strings.SecStartMenuDetail),
                ("music", "music", _strings.SecMusic, _strings.SecMusicDetail),
                ("general", "gear", _strings.SecGeneral, _strings.SecGeneralDetail),
                ("about", "info", _strings.SecAbout, _strings.SecAboutDetail),
            ];

            var filtered = string.IsNullOrWhiteSpace(_query)
                ? sections
                : sections.Where(sec =>
                    sec.Title.Contains(_query, StringComparison.OrdinalIgnoreCase) ||
                    sec.Detail.Contains(_query, StringComparison.OrdinalIgnoreCase)).ToArray();

            SectionsListPanel.Children.Clear();
            for (int i = 0; i < filtered.Length; i++)
            {
                var (id, iconName, title, detail) = filtered[i];
                if (i > 0) SectionsListPanel.Children.Add(new Rectangle { Height = 1, Fill = divider });

                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var ic = new SkeinIcon { IconName = iconName, Width = 23, Height = 23, StrokeBrush = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center };
                var st = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                st.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush });
                st.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = muted, TextWrapping = TextWrapping.Wrap });
                var chev = new SkeinIcon { IconName = "next", Width = 11, Height = 11, StrokeBrush = faint, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(ic, 0); Grid.SetColumn(st, 1); Grid.SetColumn(chev, 2);
                row.Children.Add(ic); row.Children.Add(st); row.Children.Add(chev);

                var radius = i == 0 && i == filtered.Length - 1 ? new CornerRadius(15)
                    : i == 0 ? new CornerRadius(15, 15, 0, 0)
                    : i == filtered.Length - 1 ? new CornerRadius(0, 0, 15, 15)
                    : new CornerRadius(0);

                var btn = new Button
                {
                    Content = row,
                    Style = surfaceStyle,
                    CornerRadius = radius,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(16, 12, 16, 12),
                    MinHeight = 56
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(btn, $"SettingsSection_{id}");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, title);
                btn.Click += (_, _) =>
                {
                    _selectedSection = id;
                    Render();
                    PageChanged?.Invoke();
                };
                SectionsListPanel.Children.Add(btn);
            }
            return;
        }

        OverviewPanel.Visibility = Visibility.Collapsed;
        DetailPanel.Visibility = Visibility.Visible;
        BackIcon.StrokeBrush = palette.OnSurfaceBrush;
        BackLabel.Text = _strings.AllSettings;
        BackLabel.Foreground = palette.OnSurfaceBrush;
        DetailTitle.Visibility = _selectedSection == "about" ? Visibility.Collapsed : Visibility.Visible;
        DetailTitle.Foreground = palette.OnSurfaceBrush;
        DetailSubtitle.Foreground = muted;
        DetailBody.Children.Clear();

        switch (_selectedSection)
        {
            case "appearance":
                DetailTitle.Text = _strings.SecAppearance;
                DetailSubtitle.Visibility = Visibility.Collapsed;
                BuildAppearanceDetail(palette, muted);
                return;

            case "start_menu":
                DetailTitle.Text = _strings.SecStartMenu;
                DetailSubtitle.Text = _strings.StartMenuSettingsSubtitle;
                DetailSubtitle.Visibility = Visibility.Visible;
                BuildStartMenuDetail(palette, muted, divider);
                return;

            case "connection":
                DetailTitle.Text = _strings.SecConnection;
                DetailSubtitle.Visibility = Visibility.Collapsed;
                BuildConnectionDetail(palette, muted);
                return;

            case "sync":
                DetailTitle.Text = _strings.SecSync;
                DetailSubtitle.Text = _strings.SyncSettingsSubtitle;
                BuildSyncDetail(palette, muted);
                break;

            case "notifications":
                DetailTitle.Text = _strings.SecNotifications;
                DetailSubtitle.Visibility = Visibility.Collapsed;
                _notificationsPicker = new NotificationsPickerView();
                _notificationsPicker.Update(_host, _strings, _theme);
                DetailBody.Children.Add(_notificationsPicker);
                return;

            case "music":
                DetailTitle.Text = _strings.SecMusic;
                DetailSubtitle.Visibility = Visibility.Collapsed;
                var musicCard = MakeCard(palette, padding: 0);
                var (mRow, mToggle) = MakeMacToggleRow(
                    palette, muted,
                    _strings.ShowMusicControlsTitle,
                    _strings.ShowMusicControlsSubtitle,
                    _host.Settings.ShowAndroidMusicWidget,
                    _theme,
                    v => _host.SetShowMusicWidget(v));
                _musicWidgetToggle = mToggle;
                musicCard.Child = mRow;
                DetailBody.Children.Add(musicCard);
                return;

            case "files":
                DetailTitle.Text = _strings.SecFiles;
                DetailSubtitle.Visibility = Visibility.Collapsed;
                BuildFilesDetail(palette, muted, divider);
                return;

            case "calls":
                DetailTitle.Text = _strings.SecCalls;
                DetailSubtitle.Text = _strings.CallsSettingsSubtitle;
                DetailSubtitle.Visibility = Visibility.Visible;
                BuildCallsDetail(palette, muted, divider);
                return;

            case "mirror":
                bool ru = _strings.Language == AppLanguage.Ru;
                DetailTitle.Text = _strings.SecMirror;
                DetailSubtitle.Text = ru ? "Выберите, куда сохранять снимки экрана Android" : "Choose where to save Android screenshots";
                DetailSubtitle.Visibility = Visibility.Visible;
                DetailBody.Children.Add(MakeSectionHeader(ru ? "СНИМКИ ЭКРАНА" : "SCREENSHOTS", muted));
                var card = MakeCard(palette, padding: 0);
                card.Child = MakeFolderPickerRow(palette, muted, Application.Current.Resources["MacSurfaceButtonStyle"] as Style,
                    ru ? "Сохранять снимки экрана" : "Save screenshots to", _host!.ScreenshotFolder, _strings.ChooseEllipsis,
                    new CornerRadius(15), async () =>
                    {
                        var folder = await PickFolderAsync();
                        if (string.IsNullOrEmpty(folder)) return;
                        _lastRenderKey = "";
                        _host.UpdateSettings(st => st.ScreenshotFolder = folder);
                    });
                DetailBody.Children.Add(card);
                return;
            case "lock":
                DetailTitle.Text = _strings.SecLock;
                DetailSubtitle.Visibility = Visibility.Collapsed;
                BuildLockingAndControlDetail(palette, muted, divider);
                return;

            case "general":
                DetailTitle.Text = _strings.SecGeneral;
                DetailSubtitle.Text = _strings.GeneralSubtitle;
                BuildGeneralDetail(palette, muted);
                DetailSubtitle.Visibility = Visibility.Visible;
                return;

            case "about":
                DetailTitle.Text = _strings.SecAbout;
                DetailSubtitle.Visibility = Visibility.Collapsed;
                BuildAboutDetail(palette, muted);
                return;

            default:
                DetailTitle.Text = _selectedSection switch
                {
                    "calls" => _strings.SecCalls,
                    "mirror" => _strings.SecMirror,
                    _ => _strings.SecLock
                };
                DetailSubtitle.Text = _strings.StageLaterNote;
                AddInfoCard(palette, DetailTitle.Text, _strings.StageLaterNote);
                break;
        }
        DetailSubtitle.Visibility = Visibility.Visible;
    }

    private void BuildLockingAndControlDetail(SkeinLinkColorSet palette, SolidColorBrush muted, SolidColorBrush divider)
    {
        var host = _host!;
        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;

        BuildPcLockSection(palette, muted, divider);

        DetailBody.Children.Add(MakeSectionHeader(_strings.UniversalControlCaption, muted));
        var ucCard = MakeCard(palette, padding: 0);
        var ucStack = new StackPanel();
        var (ucRow, ucToggle) = MakeMacToggleRow(
            palette, muted,
            _strings.UniversalControlToggleTitle,
            _strings.UniversalControlToggleSubtitle,
            host.Settings.UniversalControlEnabled,
            _theme,
            enabled =>
            {
                if (!enabled)
                {
                    CancelUcShortcutRecording(refresh: false);
                    _ucSideExpanded = false;
                }
                host.SetUniversalControlEnabled(enabled);
            });
        _ucEnabledToggle = ucToggle;
        ucStack.Children.Add(ucRow);

        if (host.Settings.UniversalControlEnabled)
        {
            ucStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
            var sideWrap = new StackPanel { Spacing = 8, Padding = new Thickness(14, 12, 14, 12) };
            sideWrap.Children.Add(new TextBlock
            {
                Text = _strings.AndroidPositionLabel,
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.OnSurfaceBrush
            });

            var currentSide = UniversalControlPhoneSideCodec.Parse(host.Settings.UniversalControlPhoneSide);
            var choiceHeader = new Grid { ColumnSpacing = 8 };
            choiceHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            choiceHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            choiceHeader.Children.Add(new TextBlock
            {
                Text = currentSide == UniversalControlPhoneSide.Left ? _strings.SideLeft : _strings.SideRight,
                FontSize = 13,
                Foreground = palette.OnSurfaceBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            var chevron = new SkeinIcon
            {
                IconName = "down",
                Width = 10,
                Height = 10,
                StrokeBrush = palette.OnSurfaceBrush,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new RotateTransform { Angle = _ucSideExpanded ? 180 : 0 }
            };
            Grid.SetColumn(chevron, 1);
            choiceHeader.Children.Add(chevron);

            var choiceTrigger = new Button
            {
                Style = surfaceStyle,
                Content = choiceHeader,
                CornerRadius = new CornerRadius(11),
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                MinHeight = 42,
                Padding = new Thickness(12, 8, 12, 8),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            choiceTrigger.Click += (_, _) =>
            {
                _ucSideExpanded = !_ucSideExpanded;
                Render();
            };
            sideWrap.Children.Add(choiceTrigger);

            if (_ucSideExpanded)
            {
                var optionsCard = new Border
                {
                    CornerRadius = new CornerRadius(11),
                    Background = palette.SurfaceFillBrush,
                    BorderBrush = palette.SurfaceStrokeBrush,
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, -2, 0, 0)
                };
                var optionsStack = new StackPanel();
                (UniversalControlPhoneSide Side, string Label, CornerRadius Radius)[] options =
                [
                    (UniversalControlPhoneSide.Left, _strings.SideLeft, new CornerRadius(10, 10, 0, 0)),
                    (UniversalControlPhoneSide.Right, _strings.SideRight, new CornerRadius(0, 0, 10, 10))
                ];
                for (int oi = 0; oi < options.Length; oi++)
                {
                    if (oi > 0) optionsStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
                    var (sideVal, lbl, rad) = options[oi];
                    bool selected = currentSide == sideVal;
                    var optRow = new Grid { ColumnSpacing = 8 };
                    optRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    optRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    optRow.Children.Add(new TextBlock
                    {
                        Text = lbl,
                        FontSize = 13,
                        FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                        Foreground = palette.OnSurfaceBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    if (selected)
                    {
                        var check = new SkeinIcon
                        {
                            IconName = "check",
                            Width = 13,
                            Height = 13,
                            StrokeBrush = palette.BrandInkBrush,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        Grid.SetColumn(check, 1);
                        optRow.Children.Add(check);
                    }
                    var optBtn = new Button
                    {
                        Style = surfaceStyle,
                        Content = optRow,
                        CornerRadius = rad,
                        MinHeight = 40,
                        Padding = new Thickness(12, 8, 12, 8),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch
                    };
                    optBtn.Click += (_, _) =>
                    {
                        _ucSideExpanded = false;
                        host.SetUniversalControlPhoneSide(sideVal);
                    };
                    optionsStack.Children.Add(optBtn);
                }
                optionsCard.Child = optionsStack;
                sideWrap.Children.Add(optionsCard);
                MotionHelper.AttachPageEntrance(optionsCard);
            }
            ucStack.Children.Add(sideWrap);

            ucStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
            var shortcutWrap = new StackPanel { Spacing = 8, Padding = new Thickness(14, 12, 14, 12) };
            var shortcutHeader = new StackPanel { Spacing = 3 };
            shortcutHeader.Children.Add(new TextBlock
            {
                Text = _strings.UcExitShortcutLabel,
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.OnSurfaceBrush
            });
            string shortcutSub = _ucRecordingShortcut
                ? _strings.UcExitShortcutRecordingHint
                : _ucShortcutError is not null
                    ? _strings.FormatUcShortcutError(_ucShortcutError)
                    : _strings.UcExitShortcutSubtitle;
            shortcutHeader.Children.Add(new TextBlock
            {
                Text = shortcutSub,
                FontSize = 11,
                Foreground = _ucShortcutError is not null && !_ucRecordingShortcut
                    ? new SolidColorBrush(Color.FromArgb(255, 224, 79, 79))
                    : muted,
                TextWrapping = TextWrapping.Wrap
            });
            shortcutWrap.Children.Add(shortcutHeader);

            var currentShortcut = host.UniversalControlExitShortcut;
            bool showReset = !_ucRecordingShortcut && currentShortcut != UniversalControlExitShortcut.Default;
            var shortcutControls = new Grid { ColumnSpacing = showReset ? 8 : 0 };
            shortcutControls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (showReset) shortcutControls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var recContent = new Grid { ColumnSpacing = 8 };
            recContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            recContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            recContent.Children.Add(new TextBlock
            {
                Text = _ucRecordingShortcut ? _strings.UcExitShortcutPressKeys : currentShortcut.DisplayName,
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.OnSurfaceBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            var recAction = new TextBlock
            {
                Text = _ucRecordingShortcut ? _strings.UcExitShortcutCancel : _strings.UcExitShortcutChange,
                FontSize = 11,
                Foreground = muted,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(recAction, 1);
            recContent.Children.Add(recAction);

            var recBtn = new Button
            {
                Style = surfaceStyle,
                Content = recContent,
                CornerRadius = new CornerRadius(11),
                Background = palette.SurfaceFillBrush,
                BorderBrush = _ucRecordingShortcut ? palette.SelectionInkBrush : palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(_ucRecordingShortcut ? 2 : 1),
                MinHeight = 40,
                Padding = new Thickness(12, 8, 12, 8),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            recBtn.Click += (_, _) =>
            {
                if (_ucRecordingShortcut)
                {
                    CancelUcShortcutRecording();
                    return;
                }
                _ucShortcutError = null;
                _ucRecordingShortcut = true;
                Render();
                host.BeginUniversalControlShortcutRecording(
                    onCaptured: (vk, ctrl, alt, shift, win) =>
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            _ucRecordingShortcut = false;
                            var candidate = new UniversalControlExitShortcut(vk, ctrl, alt, shift, win);
                            var (saved, err) = host.SetUniversalControlExitShortcut(candidate);
                            _ucShortcutError = saved ? null : err;
                            Render();
                        });
                    },
                    onCancelled: () =>
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            _ucRecordingShortcut = false;
                            Render();
                        });
                    });
            };
            Grid.SetColumn(recBtn, 0);
            shortcutControls.Children.Add(recBtn);

            if (!_ucRecordingShortcut && currentShortcut != UniversalControlExitShortcut.Default)
            {
                var resetBtn = new Button
                {
                    Style = surfaceStyle,
                    Content = new TextBlock
                    {
                        Text = _strings.UcExitShortcutReset,
                        FontSize = 12,
                        Foreground = palette.OnSurfaceBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    CornerRadius = new CornerRadius(11),
                    Background = palette.SurfaceFillBrush,
                    BorderBrush = palette.SurfaceStrokeBrush,
                    BorderThickness = new Thickness(1),
                    MinHeight = 40,
                    Padding = new Thickness(14, 8, 14, 8)
                };
                resetBtn.Click += (_, _) =>
                {
                    _ucShortcutError = null;
                    host.ResetUniversalControlExitShortcut();
                    Render();
                };
                Grid.SetColumn(resetBtn, 1);
                shortcutControls.Children.Add(resetBtn);
            }

            shortcutWrap.Children.Add(shortcutControls);
            ucStack.Children.Add(shortcutWrap);

            ucStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
            var ucStatusRow = new Grid { ColumnSpacing = 12, Padding = new Thickness(14, 12, 14, 12), MinHeight = 56 };
            ucStatusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ucStatusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ucStatusText = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            _ucStatusTitle = new TextBlock
            {
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.OnSurfaceBrush,
                TextWrapping = TextWrapping.Wrap
            };
            _ucStatusSubtitle = new TextBlock
            {
                FontSize = 11,
                Foreground = muted,
                TextWrapping = TextWrapping.Wrap
            };
            ucStatusText.Children.Add(_ucStatusTitle);
            ucStatusText.Children.Add(_ucStatusSubtitle);
            _ucStatusIcon = new SkeinIcon
            {
                Width = 17,
                Height = 17,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(ucStatusText, 0);
            Grid.SetColumn(_ucStatusIcon, 1);
            ucStatusRow.Children.Add(ucStatusText);
            ucStatusRow.Children.Add(_ucStatusIcon);
            ucStack.Children.Add(ucStatusRow);
        }

        ucCard.Child = ucStack;
        DetailBody.Children.Add(ucCard);
        UpdateLockingDetailInPlace(host, _theme);
    }

    private void UpdateLockingDetailInPlace(SkeinLinkHost host, ElementTheme theme)
    {
        var palette = SkeinLinkPalette.ForTheme(theme);
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));

        _pcAutoLockToggle?.SetState(host.Settings.BleAutoLock, theme, animate: true);
        _ucEnabledToggle?.SetState(host.Settings.UniversalControlEnabled, theme, animate: true);
        var uc = host.UniversalControlState;
        string shortcutName = host.UniversalControlExitShortcut.DisplayName;
        if (_ucStatusTitle is not null && _ucStatusSubtitle is not null && _ucStatusIcon is not null)
        {
            string title;
            string? subtitle = null;
            string icon;
            Brush iconBrush;

            if (!uc.HookAvailable)
            {
                title = _strings.UcFailedTitle;
                subtitle = _strings.FormatUcError("hook_unavailable");
                icon = "alert-circle";
                iconBrush = muted;
            }
            else if (uc.Phase == UniversalControlPhase.Activating)
            {
                title = _strings.UcConnectingTitle;
                subtitle = _strings.UcExitHint(shortcutName);
                icon = "cursor-motion";
                iconBrush = palette.BrandInkBrush;
            }
            else if (uc.Phase == UniversalControlPhase.Active)
            {
                title = _strings.UcActiveTitle;
                subtitle = _strings.UcExitHint(shortcutName);
                icon = "cursor-motion";
                iconBrush = palette.BrandInkBrush;
            }
            else if (!uc.PeerConnected)
            {
                title = _strings.UcDisconnectedTitle;
                icon = "alert-circle";
                iconBrush = muted;
            }
            else if (uc.LastError is not null)
            {
                title = _strings.UcFailedTitle;
                subtitle = _strings.FormatUcError(uc.LastError);
                icon = "alert-circle";
                iconBrush = muted;
            }
            else
            {
                title = _strings.UcReadyTitle;
                subtitle = _strings.UcReadyHint(shortcutName);
                icon = "check-circle-fill";
                iconBrush = palette.BrandInkBrush;
            }

            _ucStatusTitle.Text = title;
            _ucStatusSubtitle.Text = subtitle ?? string.Empty;
            _ucStatusSubtitle.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
            _ucStatusIcon.IconName = icon;
            _ucStatusIcon.StrokeBrush = iconBrush;
        }
    }

    private void BuildCallsDetail(SkeinLinkColorSet palette, SolidColorBrush muted, SolidColorBrush divider)
    {
        var host = _host!;
        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;

        var card = MakeCard(palette, padding: 0);
        var stack = new StackPanel();

        var (ringRow, ringToggle) = MakeMacToggleRow(
            palette, muted,
            _strings.PlayRingtoneTitle,
            string.Empty,
            host.Settings.CallPlayRingtone,
            _theme,
            v =>
            {
                host.UpdateSettings(st => st.CallPlayRingtone = v);
                CallSettingsChanged?.Invoke();
            });
        _callRingtoneToggle = ringToggle;
        stack.Children.Add(ringRow);
        stack.Children.Add(new Rectangle { Height = 1, Fill = divider });

        var (widgetRow, widgetToggle) = MakeMacToggleRow(
            palette, muted,
            _strings.ShowCallWidgetTitle,
            string.Empty,
            host.Settings.CallShowActiveWidget,
            _theme,
            v =>
            {
                host.UpdateSettings(st => st.CallShowActiveWidget = v);
                CallSettingsChanged?.Invoke();
            });
        _callWidgetToggle = widgetToggle;
        stack.Children.Add(widgetRow);
        stack.Children.Add(new Rectangle { Height = 1, Fill = divider });

        var (dndRow, dndToggle) = MakeMacToggleRow(
            palette, muted,
            _strings.RespectDndCallTitle,
            _strings.RespectDndCallSubtitle(host.AndroidDeviceName),
            host.Settings.CallRespectDoNotDisturb,
            _theme,
            v =>
            {
                host.UpdateSettings(st => st.CallRespectDoNotDisturb = v);
                CallSettingsChanged?.Invoke();
            });
        _callDndToggle = dndToggle;
        stack.Children.Add(dndRow);
        stack.Children.Add(new Rectangle { Height = 1, Fill = divider });

        var fileRow = new Grid { Padding = new Thickness(16, 13, 16, 13), ColumnSpacing = 12 };
        fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = _strings.RingtoneTitle,
            FontSize = 12.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = palette.OnSurfaceBrush
        });
        string customPath = host.Settings.CallCustomRingtonePath ?? string.Empty;
        string displayName = !string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath)
            ? System.IO.Path.GetFileName(customPath)
            : _strings.SystemRingtone;
        textStack.Children.Add(new TextBlock
        {
            Text = displayName,
            FontSize = 11,
            Foreground = muted,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(textStack, 0);
        fileRow.Children.Add(textStack);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            var resetBtn = new Button
            {
                Content = _strings.ResetLabel,
                Style = surfaceStyle,
                Padding = new Thickness(10, 5, 10, 5),
                CornerRadius = new CornerRadius(8),
                FontSize = 11.5,
                Foreground = palette.OnSurfaceBrush
            };
            resetBtn.Click += (_, _) =>
            {
                host.UpdateSettings(st => st.CallCustomRingtonePath = null);
                CallSettingsChanged?.Invoke();
                _lastRenderKey = string.Empty;
                Render();
            };
            btns.Children.Add(resetBtn);
        }

        var chooseBtn = new Button
        {
            Content = _strings.ChooseEllipsis,
            Style = surfaceStyle,
            Padding = new Thickness(12, 5, 12, 5),
            CornerRadius = new CornerRadius(8),
            FontSize = 11.5,
            Foreground = palette.OnSurfaceBrush
        };
        chooseBtn.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add(".wav");
            picker.FileTypeFilter.Add(".mp3");
            picker.FileTypeFilter.Add(".m4a");
            picker.FileTypeFilter.Add(".wma");
            picker.FileTypeFilter.Add(".ogg");
            var hwnd = OwnerHwndProvider?.Invoke() ?? IntPtr.Zero;
            if (hwnd != IntPtr.Zero) InitializeWithWindow.Initialize(picker, hwnd);
            var picked = await picker.PickSingleFileAsync();
            if (picked is null) return;
            host.UpdateSettings(st => st.CallCustomRingtonePath = picked.Path);
            CallSettingsChanged?.Invoke();
            _lastRenderKey = string.Empty;
            Render();
        };
        btns.Children.Add(chooseBtn);
        Grid.SetColumn(btns, 1);
        fileRow.Children.Add(btns);
        stack.Children.Add(fileRow);

        card.Child = stack;
        DetailBody.Children.Add(card);
    }

    private void BuildFilesDetail(SkeinLinkColorSet palette, SolidColorBrush muted, SolidColorBrush divider)
    {
        var host = _host!;
        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;

        DetailBody.Children.Add(MakeSectionHeader(_strings.SectionFileStorageUpper, muted));
        var storageCard = MakeCard(palette, padding: 0);
        var storageStack = new StackPanel();

        storageStack.Children.Add(MakeFolderPickerRow(
            palette, muted, surfaceStyle,
            _strings.SaveReceivedFilesLabel,
            host.FileDownloadDisplayPath,
            _strings.ChooseEllipsis,
            new CornerRadius(15, 15, 0, 0),
            async () =>
            {
                var path = await PickFolderAsync();
                if (!string.IsNullOrEmpty(path)) host.SetFileDownloadDirectory(path);
            }));
        storageStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
        var (subRow, subToggle) = MakeMacToggleRow(
            palette, muted,
            _strings.CreateSkeinLinkFolderTitle,
            _strings.CreateSkeinLinkFolderDetail,
            host.Settings.CreateSkeinLinkSubfolder,
            _theme,
            host.SetCreateSkeinLinkSubfolder);
        _filesSubfolderToggle = subToggle;
        storageStack.Children.Add(subRow);
        storageStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
        var (explorerRow, _) = MakeMacToggleRow(
            palette, muted, _strings.ExplorerTitle,
            host.ExplorerStatus switch
            {
                "offline" => _strings.ExplorerOffline,
                "sending" => _strings.ExplorerSending,
                "writeError" => _strings.ExplorerWriteError,
                "error" => _strings.ExplorerError,
                _ => _strings.ExplorerDetail
            },
            host.Settings.ShowPhoneInExplorer, _theme, host.SetShowPhoneInExplorer);
        storageStack.Children.Add(explorerRow);
        storageCard.Child = storageStack;
        DetailBody.Children.Add(storageCard);

        DetailBody.Children.Add(MakeSectionHeader(_strings.SectionPhotosAndVideosUpper, muted));
        var mediaCard = MakeCard(palette, padding: 0);
        var mediaStack = new StackPanel();
        var (impRow, impToggle) = MakeMacToggleRow(
            palette, muted,
            _strings.AutoImportMediaTitle,
            _strings.AutoImportMediaDetail,
            host.Settings.MediaImportEnabled,
            _theme,
            enabled =>
            {
                if (!enabled) _mediaImportModeExpanded = false;
                host.SetMediaImportEnabled(enabled);
            });
        _mediaImportToggle = impToggle;
        mediaStack.Children.Add(impRow);

        if (host.Settings.MediaImportEnabled)
        {
            mediaStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
            var modeWrap = new StackPanel { Spacing = 8, Padding = new Thickness(14, 12, 14, 12) };
            modeWrap.Children.Add(new TextBlock
            {
                Text = _strings.ImportModeLabel,
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.OnSurfaceBrush
            });

            bool isAll = string.Equals(host.Settings.MediaImportMode, "all", StringComparison.OrdinalIgnoreCase);
            var choiceHeader = new Grid { ColumnSpacing = 8 };
            choiceHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            choiceHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            choiceHeader.Children.Add(new TextBlock
            {
                Text = isAll ? _strings.ImportModeAll : _strings.ImportModeNew,
                FontSize = 13,
                Foreground = palette.OnSurfaceBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var chevron = new SkeinIcon
            {
                IconName = "down",
                Width = 10,
                Height = 10,
                StrokeBrush = palette.OnSurfaceBrush,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new RotateTransform { Angle = _mediaImportModeExpanded ? 180 : 0 }
            };
            Grid.SetColumn(chevron, 1);
            choiceHeader.Children.Add(chevron);

            var choiceTrigger = new Button
            {
                Style = surfaceStyle,
                Content = choiceHeader,
                CornerRadius = new CornerRadius(11),
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                MinHeight = 42,
                Padding = new Thickness(12, 8, 12, 8),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            choiceTrigger.Click += (_, _) =>
            {
                _mediaImportModeExpanded = !_mediaImportModeExpanded;
                Render();
            };
            modeWrap.Children.Add(choiceTrigger);

            if (_mediaImportModeExpanded)
            {
                var optionsCard = new Border
                {
                    CornerRadius = new CornerRadius(11),
                    Background = palette.SurfaceFillBrush,
                    BorderBrush = palette.SurfaceStrokeBrush,
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, -2, 0, 0)
                };
                var optionsStack = new StackPanel();
                (string Value, string Label, CornerRadius Radius)[] options =
                [
                    ("new", _strings.ImportModeNew, new CornerRadius(10, 10, 0, 0)),
                    ("all", _strings.ImportModeAll, new CornerRadius(0, 0, 10, 10))
                ];
                for (int oi = 0; oi < options.Length; oi++)
                {
                    if (oi > 0) optionsStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
                    var (val, lbl, rad) = options[oi];
                    bool selected = string.Equals(host.Settings.MediaImportMode, val, StringComparison.OrdinalIgnoreCase)
                                    || (val == "new" && !isAll);
                    var optRow = new Grid { ColumnSpacing = 8 };
                    optRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    optRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    optRow.Children.Add(new TextBlock
                    {
                        Text = lbl,
                        FontSize = 13,
                        FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                        Foreground = palette.OnSurfaceBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    if (selected)
                    {
                        var check = new SkeinIcon
                        {
                            IconName = "check",
                            Width = 13,
                            Height = 13,
                            StrokeBrush = palette.BrandInkBrush,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        Grid.SetColumn(check, 1);
                        optRow.Children.Add(check);
                    }
                    var optBtn = new Button
                    {
                        Style = surfaceStyle,
                        Content = optRow,
                        CornerRadius = rad,
                        MinHeight = 40,
                        Padding = new Thickness(12, 8, 12, 8),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch
                    };
                    optBtn.Click += (_, _) =>
                    {
                        _mediaImportModeExpanded = false;
                        host.SetMediaImportMode(val);
                    };
                    optionsStack.Children.Add(optBtn);
                }
                optionsCard.Child = optionsStack;
                modeWrap.Children.Add(optionsCard);
                MotionHelper.AttachPageEntrance(optionsCard);
            }

            mediaStack.Children.Add(modeWrap);
        }

        mediaStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
        mediaStack.Children.Add(MakeFolderPickerRow(
            palette, muted, surfaceStyle,
            _strings.FolderLabel,
            host.MediaImportDisplayPath,
            _strings.ChooseEllipsis,
            new CornerRadius(0, 0, 15, 15),
            async () =>
            {
                var path = await PickFolderAsync();
                if (!string.IsNullOrEmpty(path)) host.SetMediaImportDirectory(path);
            }));

        mediaCard.Child = mediaStack;
        DetailBody.Children.Add(mediaCard);

        if (!string.IsNullOrEmpty(host.MediaImport.LastError))
        {
            DetailBody.Children.Add(new TextBlock
            {
                Text = host.MediaImport.LastError == "some_files_skipped" || host.MediaImport.LastError.StartsWith("skipped:")
                    ? _strings.MediaSkipped : host.MediaImport.LastError,
                FontSize = 11,
                Foreground = palette.DangerInkBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 2, 4, 0)
            });
        }
        else if (host.MediaImport.IsImporting)
        {
            DetailBody.Children.Add(new TextBlock
            {
                Text = _strings.ImportingMediaStatus,
                FontSize = 11,
                Foreground = muted,
                Margin = new Thickness(4, 2, 4, 0)
            });
        }

        DetailBody.Children.Add(MakeSectionHeader(_strings.SectionSyncFolderUpper, muted));
        var syncCard = MakeCard(palette, padding: 0);
        var syncStack = new StackPanel();
        bool hasSync = !string.IsNullOrEmpty(host.Settings.SyncFolderPath);
        syncStack.Children.Add(MakeFolderPickerRow(
            palette, muted, surfaceStyle,
            _strings.SyncedFolderTitle,
            host.Settings.SyncFolderPath ?? _strings.NotSelected,
            hasSync ? _strings.ChangeEllipsis : _strings.ChooseEllipsis,
            hasSync ? new CornerRadius(15, 15, 0, 0) : new CornerRadius(15),
            async () =>
            {
                var path = await PickFolderAsync();
                if (!string.IsNullOrEmpty(path)) host.SelectSyncFolder(path);
            }));

        if (hasSync)
        {
            syncStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
            string statusTitle = host.SyncFolder.IsSyncing
                ? _strings.SyncFolderSyncing
                : host.SyncFolder.PendingChanges > 0
                    ? _strings.SyncFolderPending(host.SyncFolder.PendingChanges)
                    : host.SyncFolder.LastSyncedAt is { } dt
                        ? _strings.SyncFolderLastSynced(dt.ToLocalTime().ToString("g"))
                        : _strings.SyncFolderEnabled;

            var statusRow = new Grid { ColumnSpacing = 12, Padding = new Thickness(14, 12, 14, 12), MinHeight = 52 };
            statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var st = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            st.Children.Add(new TextBlock { Text = statusTitle, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush, TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrEmpty(host.SyncFolder.LastError))
            {
                st.Children.Add(new TextBlock { Text = host.SyncFolder.LastError, FontSize = 11, Foreground = palette.DangerInkBrush, TextWrapping = TextWrapping.Wrap });
            }
            var disableBtn = new Button
            {
                Style = surfaceStyle,
                Padding = new Thickness(12, 6, 12, 6),
                CornerRadius = new CornerRadius(9),
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                Content = new TextBlock { Text = _strings.DisableButton, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.DangerInkBrush }
            };
            disableBtn.Click += (_, _) => host.DisableSyncFolder();
            Grid.SetColumn(st, 0);
            Grid.SetColumn(disableBtn, 1);
            statusRow.Children.Add(st);
            statusRow.Children.Add(disableBtn);
            syncStack.Children.Add(statusRow);
        }

        syncCard.Child = syncStack;
        DetailBody.Children.Add(syncCard);
        DetailBody.Children.Add(new TextBlock
        {
            Text = _strings.SyncFolderHint,
            FontSize = 11,
            Foreground = muted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 2, 4, 0)
        });
    }

    private static Button MakeFolderPickerRow(
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        Style? surfaceStyle,
        string title,
        string subtitle,
        string actionLabel,
        CornerRadius radius,
        Func<Task> onClick)
    {
        var row = new Grid { ColumnSpacing = 12, MinHeight = 58 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labels = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush });
        labels.Children.Add(new TextBlock { Text = subtitle, FontSize = 11, Foreground = muted, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });

        var action = new TextBlock { Text = actionLabel, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = palette.BrandInkBrush, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(labels, 0);
        Grid.SetColumn(action, 1);
        row.Children.Add(labels);
        row.Children.Add(action);

        var btn = new Button
        {
            Style = surfaceStyle,
            Content = row,
            CornerRadius = radius,
            Padding = new Thickness(14, 10, 14, 10),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        btn.Click += async (_, _) => await onClick();
        return btn;
    }

    private async Task<string?> PickFolderAsync()
    {
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            var hwnd = OwnerHwndProvider?.Invoke() ?? IntPtr.Zero;
            if (hwnd != IntPtr.Zero) InitializeWithWindow.Initialize(picker, hwnd);
            var folder = await picker.PickSingleFolderAsync();
            return folder?.Path;
        }
        catch (Exception ex)
        {
            ToastRequested?.Invoke(ex.Message);
            return null;
        }
    }

    private void BuildSyncDetail(SkeinLinkColorSet palette, SolidColorBrush muted)
    {
        var host = _host!;
        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;

        DetailBody.Children.Add(MakeSectionHeader(_strings.SectionClipboardUpper, muted));

        var clipCard = MakeCard(palette, padding: 0);
        var (clipRow, clipToggle) = MakeMacToggleRow(palette, muted, _strings.SyncClipboardToggleTitle, null,
            host.Settings.ClipboardSyncEnabled, _theme, v => host.UpdateSettings(s => s.ClipboardSyncEnabled = v));
        _syncClipToggle = clipToggle;
        clipCard.Child = clipRow;
        DetailBody.Children.Add(clipCard);

        DetailBody.Children.Add(MakeSectionHeader(_strings.SectionHistoryLimitUpper, muted));
        var limits = ClipboardLimits.AllowedHistoryLimits;
        DetailBody.Children.Add(MakeChoice(palette, _strings.SectionHistoryLimitUpper,
            limits.Select(_strings.HistoryCount).ToArray(), Array.IndexOf(limits, host.Settings.HistoryLimit),
            index => host.UpdateSettings(cfg => cfg.HistoryLimit = limits[index])));

        var clearBtn = new Button
        {
            Style = surfaceStyle,
            Content = new TextBlock
            {
                Text = _strings.ClearClipboardHistoryButton,
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.DangerInkBrush
            },
            IsEnabled = host.ClipboardHistory.CanClear,
            Background = palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            MinHeight = 41,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        clearBtn.Click += async (_, _) =>
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = _strings.ClearHistoryQuestion,
                PrimaryButtonText = _strings.Cancel,
                SecondaryButtonText = _strings.ClearHistoryAction
            };
            SkeinLinkPalette.ApplyDialog(dialog, _theme);
            SkeinLinkPalette.ApplyDialogButtons(dialog, destructive: true);
            if (await dialog.ShowAsync() != ContentDialogResult.Secondary) return;
            bool keptPins = host.ClearClipboardHistory();
            clearBtn.IsEnabled = host.ClipboardHistory.CanClear;
            ToastRequested?.Invoke(keptPins ? _strings.ClipboardClearedKeptPinsToast : _strings.ClipboardClear);
        };
        _clearHistoryBtn = clearBtn;
        DetailBody.Children.Add(clearBtn);
    }

    private static TextBlock MakeSectionHeader(string text, SolidColorBrush muted) => new()
    {
        Text = text,
        FontSize = 11,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = muted,
        Margin = new Thickness(2, 6, 0, -4)
    };

    private static (Grid Row, MacToggleControl Toggle) MakeMacToggleRow(
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        string title,
        string? detail,
        bool value,
        ElementTheme theme,
        Action<bool> onChanged)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(14, 12, 8, 12), MinHeight = 52 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var st = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        st.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(detail))
        {
            st.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = muted, TextWrapping = TextWrapping.Wrap });
        }

        var toggle = new MacToggleControl { VerticalAlignment = VerticalAlignment.Center };
        toggle.SetState(value, theme, isEnabled: true, animate: false);
        toggle.ToggledByUser += onChanged;

        Grid.SetColumn(st, 0);
        Grid.SetColumn(toggle, 1);
        row.Children.Add(st);
        row.Children.Add(toggle);
        return (row, toggle);
    }

    private static StackPanel MakeChoice(SkeinLinkColorSet palette, string title, string[] items,
        int selected, Action<int> select)
    {
        var stack = new StackPanel { Spacing = 6 };
        var style = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;
        var arrow = new RotateTransform();
        Button Row(int index, bool trigger)
        {
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock
            {
                Text = items[index], FontSize = 13, Foreground = palette.OnSurfaceBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            if (trigger || index == selected)
            {
                var icon = new SkeinIcon
                {
                    IconName = trigger ? "down" : "check",
                    Width = trigger ? 11 : 13, Height = trigger ? 11 : 13,
                    StrokeBrush = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center,
                    RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5)
                };
                if (trigger) icon.RenderTransform = arrow;
                Grid.SetColumn(icon, 1);
                grid.Children.Add(icon);
            }
            var button = new Button
            {
                Style = style, Content = grid, MinHeight = 42, CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 12, 8), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,
                trigger ? $"{title}, {items[index]}" : items[index]);
            return button;
        }

        var header = Row(Math.Max(0, selected), true);
        header.Background = palette.SurfaceFillBrush;
        var options = new StackPanel { Background = palette.SurfaceFillBrush, CornerRadius = new CornerRadius(10) };
        void Collapse()
        {
            arrow.Angle = 0;
            stack.Children.Remove(options);
        }
        for (int i = 0; i < items.Length; i++)
        {
            int index = i;
            var option = Row(index, false);
            option.Click += (_, _) =>
            {
                Collapse();
                header.Focus(FocusState.Programmatic);
                if (index != selected) select(index);
            };
            options.Children.Add(option);
        }
        header.Click += (_, _) =>
        {
            if (stack.Children.Count > 1) { Collapse(); return; }
            arrow.Angle = 180;
            stack.Children.Add(options);
            MotionHelper.AttachPageEntrance(options);
            options.StartBringIntoView();
        };
        stack.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape || stack.Children.Count == 1) return;
            Collapse();
            header.Focus(FocusState.Programmatic);
            e.Handled = true;
        };
        stack.Children.Add(header);
        return stack;
    }

    private void BuildAppearanceDetail(SkeinLinkColorSet palette, SolidColorBrush muted)
    {
        void AddPicker(string header, string title, string[] items, int selected, Action<int> select)
        {
            DetailBody.Children.Add(MakeSectionHeader(header, muted));
            var card = MakeCard(palette, padding: 12);
            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(new TextBlock
            {
                Text = title, FontSize = 13, Foreground = palette.OnSurfaceBrush,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            stack.Children.Add(MakeChoice(palette, title, items, selected, select));
            card.Child = stack;
            DetailBody.Children.Add(card);
        }

        var settings = _host!.Settings;
        AddPicker(_strings.AppearanceHeader, _strings.ThemeLabel,
            [_strings.ThemeSystem, _strings.ThemeLight, _strings.ThemeDark],
            settings.Theme switch { AppThemeMode.Light => 1, AppThemeMode.Dark => 2, _ => 0 },
            index => ThemeChanged?.Invoke(index switch { 1 => AppThemeMode.Light, 2 => AppThemeMode.Dark, _ => AppThemeMode.System }));
        AddPicker(_strings.LanguageHeader, _strings.LanguageLabel,
            [_strings.ThemeSystem, "Русский", "English"],
            settings.FollowSystemLanguage ? 0 : settings.Language == AppLanguage.Ru ? 1 : 2,
            index => LanguageChanged?.Invoke(index switch { 1 => AppLanguage.Ru, 2 => AppLanguage.En, _ => null }));
    }

    private void BuildStartMenuDetail(SkeinLinkColorSet palette, SolidColorBrush muted, SolidColorBrush divider)
    {
        var host = _host!;
        bool enabled = host.Settings.StartPanelEnabled;

        var masterCard = MakeCard(palette, padding: 0);
        var (masterRow, masterToggle) = MakeMacToggleRow(
            palette, muted,
            _strings.StartPanelEnableTitle,
            null,
            enabled,
            _theme,
            value => host.UpdateLocalSettings(cfg => cfg.StartPanelEnabled = value));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(masterToggle, "StartMenu_MasterToggle");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(masterToggle, _strings.StartPanelEnableTitle);
        _startPanelEnabledToggle = masterToggle;
        masterCard.Child = masterRow;
        DetailBody.Children.Add(masterCard);

        CheckBox MakeCheckboxRow(
            string automationId,
            string label,
            string? hint,
            Func<AppSettings, bool> getter,
            Action<AppSettings, bool> setter)
        {
            var content = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center
            };
            content.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = palette.OnSurfaceBrush,
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrEmpty(hint))
            {
                content.Children.Add(new TextBlock
                {
                    Text = hint,
                    FontSize = 11,
                    Foreground = muted,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            var cb = new CheckBox
            {
                Content = content,
                IsChecked = getter(host.Settings),
                IsEnabled = enabled,
                RequestedTheme = _theme,
                Foreground = palette.OnSurfaceBrush,
                MinWidth = 0,
                MinHeight = string.IsNullOrEmpty(hint) ? 42 : 52,
                Padding = new Thickness(10, 8, 8, 8),
                Margin = new Thickness(14, 0, 10, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(cb, automationId);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cb, label);
            if (!string.IsNullOrEmpty(hint))
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(cb, hint);

            void ApplyChange(bool next)
            {
                if (_syncingStartMenuChecks) return;
                if (getter(host.Settings) == next) return;
                host.UpdateLocalSettings(cfg => setter(cfg, next));
            }
            cb.Checked += (_, _) => ApplyChange(true);
            cb.Unchecked += (_, _) => ApplyChange(false);

            _startPanelCheckBoxes.Add((cb, getter));
            return cb;
        }

        void AddGroup(
            string headerText,
            (string AutoId, string Label, string? Hint, Func<AppSettings, bool> Get, Action<AppSettings, bool> Set)[] items)
        {
            var header = MakeSectionHeader(headerText, muted);
            header.Opacity = enabled ? 1.0 : 0.52;
            _startPanelGroupElements.Add(header);
            DetailBody.Children.Add(header);

            var card = MakeCard(palette, padding: 0);
            card.Opacity = enabled ? 1.0 : 0.48;
            var stack = new StackPanel();
            for (int i = 0; i < items.Length; i++)
            {
                if (i > 0) stack.Children.Add(new Rectangle { Height = 1, Fill = divider });
                var it = items[i];
                stack.Children.Add(MakeCheckboxRow(it.AutoId, it.Label, it.Hint, it.Get, it.Set));
            }
            card.Child = stack;
            _startPanelGroupElements.Add(card);
            DetailBody.Children.Add(card);
        }

        AddGroup(_strings.StartPanelGroupDeviceUpper,
        [
            ("StartMenu_Chk_DeviceImage", _strings.StartPanelOptDeviceImage, null,
                s => s.StartPanelShowDeviceImage, (s, v) => s.StartPanelShowDeviceImage = v),
            ("StartMenu_Chk_DeviceName", _strings.StartPanelOptDeviceName, null,
                s => s.StartPanelShowDeviceName, (s, v) => s.StartPanelShowDeviceName = v),
            ("StartMenu_Chk_ConnectionStatus", _strings.StartPanelOptConnectionStatus, null,
                s => s.StartPanelShowConnectionStatus, (s, v) => s.StartPanelShowConnectionStatus = v),
            ("StartMenu_Chk_Battery", _strings.StartPanelOptBattery, null,
                s => s.StartPanelShowBattery, (s, v) => s.StartPanelShowBattery = v)
        ]);

        AddGroup(_strings.StartPanelGroupActionsUpper,
        [
            ("StartMenu_Chk_ActionCall", _strings.StartPanelActionCall, null,
                s => s.StartPanelShowActionCall, (s, v) => s.StartPanelShowActionCall = v),
            ("StartMenu_Chk_ActionPhotos", _strings.StartPanelActionPhotos, null,
                s => s.StartPanelShowActionPhotos, (s, v) => s.StartPanelShowActionPhotos = v),
            ("StartMenu_Chk_ActionSendFiles", _strings.StartPanelActionSendFiles, null,
                s => s.StartPanelShowActionSendFiles, (s, v) => s.StartPanelShowActionSendFiles = v),
            ("StartMenu_Chk_ActionMirror", _strings.StartPanelActionMirror, null,
                s => s.StartPanelShowActionMirror, (s, v) => s.StartPanelShowActionMirror = v),
            ("StartMenu_Chk_ActionClipboard", _strings.StartPanelActionClipboard, null,
                s => s.StartPanelShowActionClipboard, (s, v) => s.StartPanelShowActionClipboard = v),
            ("StartMenu_Chk_ActionFindAndroid", _strings.StartPanelActionFindAndroid, null,
                s => s.StartPanelShowActionFindAndroid, (s, v) => s.StartPanelShowActionFindAndroid = v)
        ]);

        AddGroup(_strings.StartPanelGroupRecentUpper,
        [
            ("StartMenu_Chk_RecentText", _strings.StartPanelOptRecentText, _strings.StartPanelOptRecentTextHint,
                s => s.StartPanelShowRecentCopiedText, (s, v) => s.StartPanelShowRecentCopiedText = v),
            ("StartMenu_Chk_RecentImages", _strings.StartPanelOptRecentImages, _strings.StartPanelOptRecentImagesHint,
                s => s.StartPanelShowRecentCopiedImages, (s, v) => s.StartPanelShowRecentCopiedImages = v),
            ("StartMenu_Chk_RecentFiles", _strings.StartPanelOptRecentFiles, null,
                s => s.StartPanelShowRecentReceivedFiles, (s, v) => s.StartPanelShowRecentReceivedFiles = v)
        ]);
    }

    private void UpdateStartMenuDetailInPlace(SkeinLinkHost host, ElementTheme theme)
    {
        bool enabled = host.Settings.StartPanelEnabled;
        _startPanelEnabledToggle?.SetState(enabled, theme, isEnabled: true, animate: true);

        for (int i = 0; i < _startPanelGroupElements.Count; i++)
        {
            var el = _startPanelGroupElements[i];
            el.Opacity = enabled ? 1.0 : (el is TextBlock ? 0.52 : 0.48);
        }

        _syncingStartMenuChecks = true;
        try
        {
            foreach (var (box, getter) in _startPanelCheckBoxes)
            {
                box.IsEnabled = enabled;
                bool desired = getter(host.Settings);
                if (box.IsChecked != desired) box.IsChecked = desired;
            }
        }
        finally
        {
            _syncingStartMenuChecks = false;
        }
    }

    private void BuildConnectionDetail(SkeinLinkColorSet palette, SolidColorBrush muted)
    {
        var host = _host!;
        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;
        var primaryStyle = Application.Current.Resources["MacPrimaryButtonStyle"] as Style;
        var plainBoxStyle = Application.Current.Resources["MacPlainTextBoxStyle"] as Style;
        var divider = palette.DividerBrush;
        var faint = new SolidColorBrush(Color.FromArgb(115, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));

        string currentSavedRelay = host.Settings.RelayAddress ?? string.Empty;
        if (!_relayDraftInitialized || (!string.Equals(_lastSavedRelayAddress, currentSavedRelay, StringComparison.Ordinal) && !_relayFocused))
        {
            _relayDraft = currentSavedRelay;
            _relayDraftInitialized = true;
        }
        _lastSavedRelayAddress = currentSavedRelay;

        DetailBody.Children.Add(MakeSectionHeader(_strings.DevicesCaption, muted));
        var devicesCard = MakeCard(palette, 16);
        if (host.IsPaired)
        {
            var devGrid = new Grid { ColumnSpacing = 14 };
            devGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            devGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            devGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var phoneBadge = new Border
            {
                Width = 46,
                Height = 46,
                CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush(Color.FromArgb(36, palette.BrandInk.R, palette.BrandInk.G, palette.BrandInk.B)),
                Child = new SkeinIcon
                {
                    IconName = "iphone",
                    Width = 21,
                    Height = 21,
                    StrokeBrush = palette.OnSurfaceBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var devText = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            devText.Children.Add(new TextBlock
            {
                Text = host.AndroidDeviceName,
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.OnSurfaceBrush,
                TextWrapping = TextWrapping.Wrap
            });
            _connDeviceSubtitleText = new TextBlock
            {
                Text = FormatPairedStatus(host),
                FontSize = 12,
                Foreground = muted,
                TextWrapping = TextWrapping.Wrap
            };
            devText.Children.Add(_connDeviceSubtitleText);

            var unpairBtn = new Button
            {
                Style = surfaceStyle,
                Content = new TextBlock
                {
                    Text = _strings.UnpairButton,
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = palette.DangerInkBrush
                },
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 7, 12, 7),
                VerticalAlignment = VerticalAlignment.Center
            };
            unpairBtn.Click += async (_, _) =>
            {
                var dlg = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = _strings.UnpairDialogTitle,
                    Content = _strings.UnpairDialogContent,
                    PrimaryButtonText = _strings.Cancel,
                    SecondaryButtonText = _strings.UnpairConfirm
                };
                SkeinLinkPalette.ApplyDialog(dlg, _theme);
                SkeinLinkPalette.ApplyDialogButtons(dlg, destructive: true);
                if (await dlg.ShowAsync() == ContentDialogResult.Secondary) UnpairRequested?.Invoke();
            };

            Grid.SetColumn(phoneBadge, 0);
            Grid.SetColumn(devText, 1);
            Grid.SetColumn(unpairBtn, 2);
            devGrid.Children.Add(phoneBadge);
            devGrid.Children.Add(devText);
            devGrid.Children.Add(unpairBtn);
            devicesCard.Child = devGrid;
        }
        else
        {
            devicesCard.Child = new TextBlock
            {
                Text = _strings.NotPairedValue,
                FontSize = 12.5,
                Foreground = muted
            };
        }
        DetailBody.Children.Add(devicesCard);

        DetailBody.Children.Add(MakeSectionHeader(_strings.TransportPriorityCaption, muted));
        var prioCard = MakeCard(palette, padding: 0);
        var prioStack = new StackPanel { Spacing = 0 };

        var visibleOrder = TransportPriorityDefaults.VisibleOrder(host.Settings.TransportPriority);
        var rowBorders = new List<(string Id, Border Border)>(visibleOrder.Count);

        void Reorder(List<string> updated)
        {
            _previousRowPositions.Clear();
            if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
                foreach (var (key, row) in rowBorders)
                    _previousRowPositions[key] = row.ActualOffset.Y;
            PriorityChanged?.Invoke(TransportPriorityDefaults.Normalize(updated));
        }

        for (int i = 0; i < visibleOrder.Count; i++)
        {
            if (i > 0) prioStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
            int idx = i;
            string id = visibleOrder[i];
            var (title, subtitle) = id switch
            {
                TransportPriorityDefaults.Lan => (_strings.TransportInternetTitle, _strings.TransportInternetSubtitle),
                TransportPriorityDefaults.Usb => (_strings.TransportUsbTitle, _strings.TransportUsbSubtitle),
                _ => (_strings.TransportBleTitle, _strings.TransportBleSubtitle)
            };

            var rowBorder = new Border
            {
                Background = _draggingTransportId == id
                    ? new SolidColorBrush(Color.FromArgb(30, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B))
                    : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
                CornerRadius = new CornerRadius(i == 0 ? 14 : 0, i == 0 ? 14 : 0, 0, 0),
                Padding = new Thickness(14, 12, 14, 12)
            };
            rowBorders.Add((id, rowBorder));
            if (_previousRowPositions.Remove(id, out double previousY))
            {
                rowBorder.Loaded += (_, _) =>
                {
                    double delta = previousY - rowBorder.ActualOffset.Y;
                    if (Math.Abs(delta) < 1) return;
                    var transform = new TranslateTransform();
                    rowBorder.RenderTransform = transform;
                    var move = new DoubleAnimation
                    {
                        From = delta, To = 0, Duration = MotionHelper.PageDuration,
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    };
                    Storyboard.SetTarget(move, transform);
                    Storyboard.SetTargetProperty(move, "Y");
                    var animation = new Storyboard();
                    animation.Children.Add(move);
                    animation.Begin();
                };
            }

            var r = new Grid { ColumnSpacing = 11 };
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dragIcon = new SkeinIcon
            {
                IconName = "menu",
                Width = 12,
                Height = 12,
                StrokeBrush = faint,
                VerticalAlignment = VerticalAlignment.Center
            };

            var badge = new Border
            {
                Width = 19,
                Height = 19,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(31, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B)),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = (i + 1).ToString(),
                    FontSize = 10.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = muted,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var textStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.OnSurfaceBrush
            });
            textStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11,
                Foreground = muted,
                TextWrapping = TextWrapping.Wrap
            });

            if (id == TransportPriorityDefaults.Usb)
            {
                _usbStatus = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap };
                UpdateUsbStatus(_usbStatus, host, palette);
                textStack.Children.Add(_usbStatus);
                _usbSetupBtn = new Button
                {
                    Content = new TextBlock { Text = _strings.UsbSetupWinUsbButton, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = palette.BrandInkBrush },
                    Style = surfaceStyle,
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(0, 4, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Visibility = Visibility.Collapsed
                };
                _usbSetupBtn.Click += (_, _) => { if (_usbSetupBtn.Tag is string ser && ser.Length > 0) LaunchUsbDriverSetup(ser); };
                textStack.Children.Add(_usbSetupBtn);
            }

            var arrows = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var up = new Button
            {
                Style = surfaceStyle,
                Content = new SkeinIcon { IconName = "chevron-up", Width = 11, Height = 11, StrokeBrush = palette.OnSurfaceBrush },
                IsEnabled = i > 0,
                Width = 27,
                Height = 30,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(0)
            };
            up.Click += (_, _) =>
            {
                var updated = TransportPriorityDefaults.VisibleOrder(_host!.Settings.TransportPriority);
                if (idx <= 0 || idx >= updated.Count) return;
                (updated[idx], updated[idx - 1]) = (updated[idx - 1], updated[idx]);
                Reorder(updated);
            };

            var dn = new Button
            {
                Style = surfaceStyle,
                Content = new SkeinIcon { IconName = "chevron-down", Width = 11, Height = 11, StrokeBrush = palette.OnSurfaceBrush },
                IsEnabled = i < visibleOrder.Count - 1,
                Width = 27,
                Height = 30,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(0)
            };
            dn.Click += (_, _) =>
            {
                var updated = TransportPriorityDefaults.VisibleOrder(_host!.Settings.TransportPriority);
                if (idx < 0 || idx >= updated.Count - 1) return;
                (updated[idx], updated[idx + 1]) = (updated[idx + 1], updated[idx]);
                Reorder(updated);
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(up, $"{_strings.MoveUp} · {title}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dn, $"{_strings.MoveDown} · {title}");
            arrows.Children.Add(up);
            arrows.Children.Add(dn);

            Grid.SetColumn(dragIcon, 0);
            Grid.SetColumn(badge, 1);
            Grid.SetColumn(textStack, 2);
            Grid.SetColumn(arrows, 3);
            r.Children.Add(dragIcon);
            r.Children.Add(badge);
            r.Children.Add(textStack);
            r.Children.Add(arrows);
            rowBorder.Child = r;

            double dragStartY = 0;
            bool dragStarted = false;
            rowBorder.PointerPressed += (_, e) =>
            {
                if (e.OriginalSource is Button or SkeinIcon { Parent: Button }) return;
                dragStartY = e.GetCurrentPoint(prioStack).Position.Y;
                dragStarted = false;
                _draggingTransportId = id;
                rowBorder.CapturePointer(e.Pointer);
            };
            rowBorder.PointerMoved += (_, e) =>
            {
                if (_draggingTransportId != id) return;
                double y = e.GetCurrentPoint(prioStack).Position.Y;
                if (!dragStarted && Math.Abs(y - dragStartY) < 6) return;
                dragStarted = true;
                rowBorder.Background = new SolidColorBrush(Color.FromArgb(30, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));

                foreach (var (targetId, targetBorder) in rowBorders)
                {
                    if (targetId == id) continue;
                    var transform = targetBorder.TransformToVisual(prioStack);
                    var top = transform.TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                    var bottom = top + targetBorder.ActualHeight;
                    if (y >= top && y < bottom)
                    {
                        var updated = TransportPriorityDefaults.VisibleOrder(_host!.Settings.TransportPriority);
                        int from = updated.IndexOf(id);
                        int to = updated.IndexOf(targetId);
                        if (from >= 0 && to >= 0 && from != to)
                        {
                            updated.RemoveAt(from);
                            updated.Insert(to, id);
                            _draggingTransportId = null;
                            rowBorder.ReleasePointerCapture(e.Pointer);
                            Reorder(updated);
                        }
                        break;
                    }
                }
            };
            rowBorder.PointerReleased += (_, e) =>
            {
                if (_draggingTransportId == id)
                {
                    _draggingTransportId = null;
                    rowBorder.Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
                    rowBorder.ReleasePointerCapture(e.Pointer);
                }
            };
            rowBorder.PointerCanceled += (_, e) =>
            {
                if (_draggingTransportId == id)
                {
                    _draggingTransportId = null;
                    rowBorder.Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
                    rowBorder.ReleasePointerCapture(e.Pointer);
                }
            };

            prioStack.Children.Add(rowBorder);
        }

        prioStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
        var (cloudRow, cloudToggle) = MakeMacToggleRow(
            palette, muted,
            _strings.CloudFallbackTitle,
            _strings.CloudFallbackSubtitle,
            host.Settings.CloudFallbackEnabled,
            _theme,
            v => CloudFallbackChanged?.Invoke(v));
        _cloudFallbackToggle = cloudToggle;
        prioStack.Children.Add(cloudRow);

        if (host.Settings.CloudFallbackEnabled)
        {
            prioStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
            var relayBlock = new StackPanel { Spacing = 8, Padding = new Thickness(14, 12, 14, 14) };
            relayBlock.Children.Add(new TextBlock
            {
                Text = _strings.OwnRelayTitle,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.OnSurfaceBrush
            });
            relayBlock.Children.Add(new TextBlock
            {
                Text = _strings.OwnRelaySubtitle,
                FontSize = 11,
                Foreground = muted,
                TextWrapping = TextWrapping.Wrap
            });

            _relayInputBorder = new Border
            {
                CornerRadius = new CornerRadius(14),
                MinHeight = 46,
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 0, 12, 0)
            };
            _relayTextBox = new TextBox
            {
                Style = plainBoxStyle,
                Text = _relayDraft,
                PlaceholderText = _strings.OwnRelayPlaceholder,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Foreground = palette.OnSurfaceBrush
            };
            _relayTextBox.GotFocus += (_, _) =>
            {
                _relayFocused = true;
                UpdateRelayControlsVisuals(SkeinLinkPalette.ForTheme(_theme));
            };
            _relayTextBox.LostFocus += (_, _) =>
            {
                _relayFocused = false;
                UpdateRelayControlsVisuals(SkeinLinkPalette.ForTheme(_theme));
            };
            _relayTextBox.TextChanged += (_, _) =>
            {
                _relayDraft = _relayTextBox.Text;
                UpdateRelayControlsVisuals(SkeinLinkPalette.ForTheme(_theme));
            };
            _relayInputBorder.Child = _relayTextBox;
            relayBlock.Children.Add(_relayInputBorder);

            var btnRow = new Grid { ColumnSpacing = 8 };
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _relaySaveBtn = new Button
            {
                Style = primaryStyle,
                Content = new TextBlock
                {
                    Text = _strings.SaveButton,
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                    Foreground = palette.PrimaryActionLabelBrush
                },
                Background = palette.PrimaryActionFillBrush,
                Foreground = palette.PrimaryActionLabelBrush,
                CornerRadius = new CornerRadius(14),
                MinHeight = 42,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            _relaySaveBtn.Click += (_, _) =>
            {
                var normalized = CloudRelayConfiguration.NormalizedAddress(_relayDraft);
                if (normalized is null) return;
                _relayDraft = normalized;
                if (_relayTextBox is not null) _relayTextBox.Text = normalized;
                _relayFocused = false;
                RelayAddressSaved?.Invoke(normalized);
            };

            _relayCheckLabel = new TextBlock
            {
                Text = _relayChecking ? _strings.CheckingButton : _strings.CheckButton,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = palette.OnSurfaceBrush
            };
            _relayCheckBtn = new Button
            {
                Style = surfaceStyle,
                Content = _relayCheckLabel,
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                MinHeight = 42,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            _relayCheckBtn.Click += async (_, _) =>
            {
                var normalized = CloudRelayConfiguration.NormalizedAddress(_relayDraft);
                if (normalized is null || CloudRelayConfiguration.TryParseEndpoint(normalized) is null || _host is null) return;
                _relayChecking = true;
                UpdateRelayControlsVisuals(SkeinLinkPalette.ForTheme(_theme));
                bool ok = await _host.CheckRelayReachabilityAsync(normalized);
                DispatcherQueue.TryEnqueue(() =>
                {
                    _relayChecking = false;
                    _relayCheckedAddress = normalized;
                    _relayAvailable = ok;
                    UpdateRelayControlsVisuals(SkeinLinkPalette.ForTheme(_theme));
                });
            };

            Grid.SetColumn(_relaySaveBtn, 0);
            Grid.SetColumn(_relayCheckBtn, 1);
            btnRow.Children.Add(_relaySaveBtn);
            btnRow.Children.Add(_relayCheckBtn);
            relayBlock.Children.Add(btnRow);

            _relayStatusText = new TextBlock
            {
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            relayBlock.Children.Add(_relayStatusText);

            var guideBtn = new Button
            {
                Style = Application.Current.Resources["MacTransparentButtonStyle"] as Style,
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(0, 4, 0, 2),
                Content = new TextBlock
                {
                    Text = _strings.RelaySetupGuideLink,
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                    Foreground = palette.BrandInkBrush,
                    TextDecorations = Windows.UI.Text.TextDecorations.Underline
                }
            };
            guideBtn.Click += (_, _) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo(_strings.RelayGuideUrl) { UseShellExecute = true });
                }
                catch { }
            };
            relayBlock.Children.Add(guideBtn);

            UpdateRelayControlsVisuals(palette);
            prioStack.Children.Add(relayBlock);
        }

        prioCard.Child = prioStack;
        DetailBody.Children.Add(prioCard);

        DetailBody.Children.Add(new TextBlock
        {
            Text = _strings.TransportPriorityHint,
            FontSize = 11,
            Foreground = muted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, -4, 0, 2)
        });
    }

    private void UpdateRelayControlsVisuals(SkeinLinkColorSet palette)
    {
        if (_host is null) return;
        var normalized = CloudRelayConfiguration.NormalizedAddress(_relayDraft);
        var endpoint = CloudRelayConfiguration.TryParseEndpoint(normalized);
        bool invalid = normalized is null;
        string saved = _host.Settings.RelayAddress ?? string.Empty;

        if (_relayInputBorder is not null)
        {
            if (invalid)
            {
                _relayInputBorder.BorderBrush = palette.DangerInkBrush;
                _relayInputBorder.BorderThickness = new Thickness(1.5);
            }
            else if (_relayFocused)
            {
                _relayInputBorder.BorderBrush = palette.SelectionInkBrush;
                _relayInputBorder.BorderThickness = new Thickness(2);
            }
            else
            {
                _relayInputBorder.BorderBrush = palette.SurfaceStrokeBrush;
                _relayInputBorder.BorderThickness = new Thickness(1);
            }
        }

        if (_relaySaveBtn is not null)
        {
            _relaySaveBtn.IsEnabled = !invalid && !string.Equals(normalized, saved, StringComparison.Ordinal);
        }
        if (_relayCheckBtn is not null)
        {
            _relayCheckBtn.IsEnabled = endpoint is not null && !_relayChecking;
        }
        if (_relayCheckLabel is not null)
        {
            _relayCheckLabel.Text = _relayChecking ? _strings.CheckingButton : _strings.CheckButton;
        }
        if (_relayStatusText is not null)
        {
            if (invalid)
            {
                _relayStatusText.Text = _strings.RelayInvalidAddress;
                _relayStatusText.Foreground = palette.DangerInkBrush;
                _relayStatusText.Visibility = Visibility.Visible;
            }
            else if (!string.IsNullOrEmpty(normalized) && string.Equals(normalized, _relayCheckedAddress, StringComparison.Ordinal))
            {
                _relayStatusText.Text = _relayAvailable ? _strings.RelayReachable : _strings.RelayUnreachable;
                _relayStatusText.Foreground = _relayAvailable
                    ? palette.BrandInkBrush
                    : new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
                _relayStatusText.Visibility = Visibility.Visible;
            }
            else
            {
                _relayStatusText.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void AddInfoCard(SkeinLinkColorSet palette, string title, string body)
    {
        var card = MakeCard(palette);
        card.Child = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush },
                new TextBlock { Text = body, FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B)), TextWrapping = TextWrapping.Wrap }
            }
        };
        DetailBody.Children.Add(card);
    }

    private static Border MakeCard(SkeinLinkColorSet palette, double padding = 16) => new()
    {
        CornerRadius = new CornerRadius(14),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(padding),
        Background = palette.SurfaceFillBrush,
        BorderBrush = palette.SurfaceStrokeBrush
    };

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _query = SearchBox.Text;
        Render();
    }

    private void BackToOverview_Click(object sender, RoutedEventArgs e)
    {
        _lockDelayExpanded = false;
        _selectedSection = null;
        Render();
        PageChanged?.Invoke();
    }

    private MacToggleControl? _launchAtLoginToggle;
    private TextBlock? _launchAtLoginNote;
    private Button? _checkUpdatesBtn;
    private TextBlock? _checkUpdatesLabel;
    private Button? _usbSetupBtn;
    public SkeinLink.Core.Updates.AppUpdateStore? Updates { get; set; }
    public event Action? CheckUpdatesRequested;
    public event Action? OpenReleasesRequested;

    private void BuildGeneralDetail(SkeinLinkColorSet palette, SolidColorBrush muted)
    {
        var state = SkeinLink.Platform.Windows.Shell.LaunchAtLogin.GetState();
        var card = MakeCard(palette, padding: 0);
        var stack = new StackPanel();
        var (row, toggle) = MakeMacToggleRow(
            palette, muted,
            _strings.LaunchAtLoginTitle,
            _strings.LaunchAtLoginSubtitle,
            state.IsEffectivelyEnabled,
            _theme,
            enabled =>
            {
                try
                {
                    var next = SkeinLink.Platform.Windows.Shell.LaunchAtLogin.SetEnabled(enabled);
                    _launchAtLoginToggle?.SetState(next.IsEffectivelyEnabled, _theme, animate: true);
                    UpdateGeneralNote(next, palette);
                }
                catch
                {
                    var actual = SkeinLink.Platform.Windows.Shell.LaunchAtLogin.GetState();
                    _launchAtLoginToggle?.SetState(actual.IsEffectivelyEnabled, _theme, animate: true);
                    UpdateGeneralNote(actual, palette);
                    ToastRequested?.Invoke(_strings.LaunchAtLoginError);
                }
            });
        _launchAtLoginToggle = toggle;
        stack.Children.Add(row);

        _launchAtLoginNote = new TextBlock
        {
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(14, 0, 14, 12)
        };
        UpdateGeneralNote(state, palette);
        stack.Children.Add(_launchAtLoginNote);
        stack.Children.Add(new Rectangle { Height = 1, Fill = palette.SurfaceStrokeBrush });
        var (trayRow, _) = MakeMacToggleRow(palette, muted, _strings.ShowTrayIconTitle, null,
            _host!.Settings.ShowTrayIcon, _theme, value => _host.UpdateSettings(cfg => cfg.ShowTrayIcon = value));
        stack.Children.Add(trayRow);
        card.Child = stack;
        DetailBody.Children.Add(card);
    }

    private void UpdateGeneralNote(SkeinLink.Platform.Windows.Shell.LaunchAtLoginState state, SkeinLinkColorSet palette)
    {
        if (_launchAtLoginNote is null) return;
        if (state.Status == SkeinLink.Platform.Windows.Shell.LaunchAtLoginStatus.DisabledByWindows)
        {
            _launchAtLoginNote.Text = _strings.LaunchAtLoginDisabledByWindows;
            _launchAtLoginNote.Foreground = palette.DangerInkBrush;
            _launchAtLoginNote.Visibility = Visibility.Visible;
        }
        else
        {
            _launchAtLoginNote.Text = string.Empty;
            _launchAtLoginNote.Visibility = Visibility.Collapsed;
        }
    }

    private void BuildAboutDetail(SkeinLinkColorSet palette, SolidColorBrush muted)
    {
        var primaryStyle = Application.Current.Resources["MacPrimaryButtonStyle"] as Style;
        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;
        bool checking = Updates?.CheckingManually == true;

        var wrap = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 16, 0, 16)
        };
        wrap.Children.Add(new BrandMarkControl { Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center });
        wrap.Children.Add(new TextBlock
        {
            Text = "Skein Link",
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = palette.OnSurfaceBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        wrap.Children.Add(new TextBlock
        {
            Text = _strings.VersionLabel(AppVersionHelper.InstalledVersion),
            FontSize = 12,
            Foreground = muted,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        var btns = new StackPanel { Spacing = 8, Width = 320, Margin = new Thickness(0, 8, 0, 0) };
        _checkUpdatesLabel = new TextBlock
        {
            Text = checking ? _strings.CheckingForUpdates : _strings.CheckForUpdates,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = palette.PrimaryActionLabelBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _checkUpdatesBtn = new Button
        {
            Content = _checkUpdatesLabel,
            Style = primaryStyle,
            Background = palette.PrimaryActionFillBrush,
            CornerRadius = new CornerRadius(12),
            MinHeight = 40,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = !checking
        };
        _checkUpdatesBtn.Click += (_, _) => CheckUpdatesRequested?.Invoke();
        btns.Children.Add(_checkUpdatesBtn);

        var releasesBtn = new Button
        {
            Content = new TextBlock
            {
                Text = _strings.ReleasesOnGitHub,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = palette.OnSurfaceBrush,
                HorizontalAlignment = HorizontalAlignment.Center
            },
            Style = surfaceStyle,
            Background = palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            MinHeight = 40,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        releasesBtn.Click += (_, _) => OpenReleasesRequested?.Invoke();
        btns.Children.Add(releasesBtn);
        var legal = new Button { Content = _strings.LegalTitle };
        legal.Click += async (_, _) =>
        {
            var panel = new StackPanel { Spacing = 10 };
            var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            var body = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            var scroll = new ScrollViewer { Content = body, Height = 300 };
            panel.Children.Add(picker);
            panel.Children.Add(scroll);
            panel.Children.Add(new HyperlinkButton { Content = "GitHub",
                NavigateUri = new Uri("https://github.com/Freed3310/skein-link-releases") });
            try
            {
                var folder = System.IO.Path.Combine(AppContext.BaseDirectory, "Licenses");
                picker.ItemsSource = System.IO.Directory.GetFiles(folder).Select(f => System.IO.Path.GetFileName(f)).OrderBy(f => f).ToArray();
                picker.SelectionChanged += (_, _) =>
                {
                    if (picker.SelectedItem is not string file) return;
                    try { body.Text = System.IO.File.ReadAllText(System.IO.Path.Combine(folder, file)); }
                    catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                    { body.Text = _strings.LegalError; }
                    scroll.ChangeView(null, 0, null);
                };
                picker.SelectedItem = "NOTICE";
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            { body.Text = _strings.LegalError; }
            await new ContentDialog { XamlRoot = XamlRoot, Title = _strings.LegalTitle,
                Content = panel, CloseButtonText = "OK" }.ShowAsync();
        };
        btns.Children.Add(legal);

        wrap.Children.Add(btns);
        DetailBody.Children.Add(wrap);
    }

    private void LaunchUsbDriverSetup(string serial)
    {
        var script = SkeinLink.Platform.Windows.AoaHelperInfo.FindSetupScriptPath();
        if (string.IsNullOrEmpty(script))
        {
            ToastRequested?.Invoke(_strings.UsbSetupFailed);
            return;
        }
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var sid = identity.User?.Value ?? throw new InvalidOperationException("Missing Windows SID");
            Process.Start(new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -Mode Approve -UserSid {sid} -Serial {serial}"
            });
        }
        catch
        {
            ToastRequested?.Invoke(_strings.UsbSetupFailed);
        }
    }
}

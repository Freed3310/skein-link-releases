using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.App.UI.Views;
using SkeinLink.App.UI.Browser;
using SkeinLink.Core.Control;
using SkeinLink.Core.Files;
using SkeinLink.Core.Focus;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Shell;
using SkeinLink.Transports;
using Windows.Graphics;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace SkeinLink.App;

public enum ActiveSheet
{
    None,
    Settings,
    Device,
    ConnectionInfo,
    Reconnect,
    Tools,
    Sync,
    Focus,
    SendLink,
    Notifications,
    Music,
    RemoteScanResult,
    SendFile,
    PhoneFiles,
    TransferDetail,
    Call,
    Contacts
}

public sealed partial class MainWindow : Window
{
    private const int SwShow = 5;
    private const int SwMinimize = 6;
    private const int SwRestore = 9;
    private const int WmNcMouseLeave = 0x02A2;
    private readonly SkeinLinkHost _host;
    private readonly SkeinLink.Core.Updates.AppUpdateStore? _updates;
    private AppTab _activeTab = AppTab.Home;
    private AppTab _lastRenderedTab = AppTab.Home;
    private ActiveSheet _activeSheet = ActiveSheet.None;
    private string _renderedSheetKey = string.Empty;
    private FocusDuration _chosenFocusDuration = FocusDuration.ThirtyMinutes;
    private string _linkDraft = string.Empty;
    private string? _linkError;
    private string _toolQuery = string.Empty;
    private string? _lastAutoOpenedScanRequestId;
    private bool _showCardPan;
    private bool _allowClose;
    private bool _closingSheet;
    private DispatcherTimer? _toastTimer;
    private DispatcherTimer? _musicTickTimer;
    private DispatcherTimer? _cardPanHideTimer;
    private byte[]? _musicSheetArtworkBytes;
    private bool _isDraggingSeek;
    private bool _isDraggingVolume;
    private long _seekPreviewMs;
    private DateTimeOffset _seekPreviewUntil = DateTimeOffset.MinValue;
    private int _volumePreviewLevel;
    private DateTimeOffset _volumePreviewUntil = DateTimeOffset.MinValue;

    private MacToggleControl? _syncClipToggle;
    private MacToggleControl? _syncOtpToggle;
    private MacToggleControl? _syncNotifToggle;
    private TextBlock? _syncSubtitleText;
    private TextBlock? _focusRemainingText;
    private TextBlock? _deviceStatusText;
    private Button? _deviceCallBtn;
    private Button? _deviceFindBtn;
    private SkeinIcon? _deviceFindIcon;
    private TextBlock? _deviceFindTitle;
    private TextBlock? _deviceFindDetail;
    private Grid? _deviceSoundRow;
    private MacToggleControl? _deviceSoundToggle;
    private Grid? _deviceDndRow;
    private MacToggleControl? _deviceDndToggle;
    private NotificationsPickerView? _sheetNotificationsPicker;
    private Border? _musicSheetArtBorder;
    private SkeinIcon? _musicSheetArtFallback;
    private TextBlock? _musicSheetTitle;
    private TextBlock? _musicSheetArtist;
    private TextBlock? _musicSheetElapsed;
    private TextBlock? _musicSheetDuration;
    private MacSliderControl? _musicSheetSeekSlider;
    private Button? _musicSheetPlayBtn;
    private SkeinIcon? _musicSheetPlayIcon;
    private Button? _musicSheetPrevBtn;
    private Button? _musicSheetNextBtn;
    private Button? _musicSheetLikeBtn;
    private SkeinIcon? _musicSheetLikeIcon;
    private Button? _musicSheetDislikeBtn;
    private SkeinIcon? _musicSheetDislikeIcon;
    private MacSliderControl? _musicSheetVolumeSlider;
    private readonly List<string> _sendFileSelection = [];
    private string? _selectedTransferDetailId;
    private FileBrowserWindow? _fileBrowserWindow;
    private bool _phoneFilesPermissionDenied;

    private readonly UI.Mirror.MirrorController _mirror;

    public MainWindow(SkeinLinkHost host, SkeinLink.Core.Updates.AppUpdateStore? updates = null)
    {
        _host = host;
        _updates = updates;
        _mirror = new UI.Mirror.MirrorController(host, DispatcherQueue);
        InitializeComponent();
        WatchUnlockPower();
        NavControl.AttachShadowReceiver(BottomFade);

        var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }

        ThemeManager.ApplyBackdrop(this, preferAcrylic: false);

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleDragRegion);
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        }

        double scale = GetDpiScale();
        AppWindow.ResizeClient(new SizeInt32(
            (int)Math.Round(560 * scale),
            (int)Math.Round(614 * scale)));
        CenterOnPrimaryWorkArea();

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            if (ExtendsContentIntoTitleBar)
            {
                presenter.IsMinimizable = false;
                MinimizeButton.Visibility = Visibility.Visible;
                MinimizeSurface.PointerEntered += (_, _) => MinimizeHover.Opacity = 0.1;
                MinimizeSurface.PointerExited += (_, _) => MinimizeHover.Opacity = 0;
            }
        }

        AppWindow.Closing += OnAppWindowClosing;

        NavControl.TabSelected += tab =>
        {
            _activeTab = tab;
            Refresh();
        };

        PairingViewControl.RefreshRequested += _host.RefreshVisibleQr;
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated &&
                _host.CurrentPairingPayload?.IsExpired() == true)
                _host.RefreshVisibleQr();
        };
        PairingViewControl.ConfirmSasRequested += () => _host.ConfirmPendingPairing();
        PairingViewControl.RejectSasRequested += () => _host.RejectPendingPairing();
        PairingViewControl.ContinueRequested += () => _host.CompletePairingSuccess();

        HomeViewControl.DeviceRequested += () => OpenSheet(ActiveSheet.Device);
        HomeViewControl.ReconnectRequested += () =>
        {
            if (!_host.IsConnected) OpenSheet(ActiveSheet.Reconnect);
        };
        HomeViewControl.UpdateBannerClicked += () => { if (_updates?.Available is { } rel) OpenExternalUri(rel.PreferredUrl); };
        HomeViewControl.ToolsRequested += () => OpenSheet(ActiveSheet.Tools);
        HomeViewControl.HotspotDismissed += () => ShowToast(new Strings(_host.Settings.Language).HotspotHidden);
        HomeViewControl.HotspotRequested += async () =>
        {
            if (_host.Hotspot == SkeinLink.Core.Control.HotspotState.Active)
                await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:network-wifi"));
            else
                await _host.ToggleHotspotRequestAsync(reopen: true);
        };
        HomeViewControl.SyncRequested += () => OpenSheet(ActiveSheet.Sync);
        HomeViewControl.FocusToggleRequested += () =>
        {
            if (_host.FocusMode.IsActive) _host.FocusMode.Stop();
            else _host.FocusMode.Start();
        };
        HomeViewControl.FocusDurationRequested += () =>
        {
            _chosenFocusDuration = _host.FocusMode.SelectedDuration;
            OpenSheet(ActiveSheet.Focus);
        };
        HomeViewControl.MusicSheetRequested += () => OpenSheet(ActiveSheet.Music);
        HomeViewControl.MusicActionRequested += action =>
        {
            if (_host.CurrentMusic is null) return;
            var actual = action == "play_pause" ? (_host.CurrentMusic.IsPlaying ? "pause" : "play") : action;
            _ = _host.ControlAndroidMusicAsync(actual);
        };
        HomeViewControl.MusicDismissRequested += () => _host.DismissMusicWidget();
        HomeViewControl.CancelRemoteScanRequested += () => _host.CancelRemoteScan();
        HomeViewControl.SendFileRequested += () => OpenSheet(ActiveSheet.SendFile);
        HomeViewControl.DocumentScanRequested += () => _ = _host.StartDocumentScanAsync();
        HomeViewControl.CancelDocumentScanRequested += () => _host.CancelDocumentScan();
        HomeViewControl.DismissDocumentScanRequested += () => _host.DismissDocumentScan();
        HomeViewControl.OpenScannedPdfRequested += _ =>
        {
            if (_host.DocumentScan.FilePath is { } p) _host.OpenLocalFile(p);
        };
        HomeViewControl.RevealScannedPdfRequested += _ =>
        {
            if (_host.DocumentScan.FilePath is { } p) _host.RevealLocalFile(p);
        };

        FilesViewControl.SendFileRequested += () => OpenSheet(ActiveSheet.SendFile);
        FilesViewControl.BrowsePhoneRequested += () => OpenPhoneFilesSheet();
        FilesViewControl.TransferSelected += item =>
        {
            _selectedTransferDetailId = item.Id;
            OpenSheet(ActiveSheet.TransferDetail);
        };
        FilesViewControl.PauseRequested += id => _host.PauseFileTransfer(id);
        FilesViewControl.ResumeRequested += id => _host.ResumeFileTransfer(id);
        FilesViewControl.CancelRequested += id => _host.CancelFileTransfer(id);
        FilesViewControl.ClearRequested += () => _host.ClearFileTransferHistory();

        PhotosViewControl.RefreshRequested += () => _host.RefreshFileBrowserPhotos();
        PhotosViewControl.OpenLibraryRequested += () => OpenFileBrowserWindow(openPhotos: true);
        PhotosViewControl.PreviewRequested += entry => _host.PreviewFileBrowserEntry(entry);

        _host.BrowserThumbnailReady += (id, bytes) =>
            DispatcherQueue.TryEnqueue(() => PhotosViewControl.OnThumbnailReady(id, bytes));
        _host.BrowserPreviewReady += path =>
            DispatcherQueue.TryEnqueue(() => _host.OpenLocalFile(path));

        SettingsViewControl.OwnerHwndProvider = () => WindowNative.GetWindowHandle(this);

        ClipboardViewControl.ToastRequested += ShowToast;
        SettingsViewControl.PageChanged += () =>
        {
            double previousHeight = SheetCard.ActualHeight;
            SheetScroll.ChangeView(null, 0, null, true);
            MotionHelper.ResizeSheet(SheetCard, SheetContent, previousHeight);
        };
        SettingsViewControl.ToastRequested += ShowToast;
        SettingsViewControl.CallSettingsChanged += () => CallSettingsChanged?.Invoke();
        SettingsViewControl.Updates = _updates;
        SettingsViewControl.CheckUpdatesRequested += () => _updates?.CheckManually();
        SettingsViewControl.OpenReleasesRequested += () => OpenExternalUri(SkeinLink.Core.Updates.GitHubReleases.ReleasesPageUrl);

        MoreViewControl.ActionSelected += action =>
        {
            switch (action)
            {
                case MoreAction.Device: OpenSheet(ActiveSheet.Device); break;
                case MoreAction.Tools: OpenSheet(ActiveSheet.Tools); break;
                case MoreAction.Contacts: _ = OpenProtectedContactsAsync(embedded: true); break;
                case MoreAction.Messages: OpenPersonalDataWindow(SkeinLink.Core.Personal.PersonalSection.Messages); break;
                case MoreAction.Notifications: OpenSheet(ActiveSheet.Notifications); break;
                case MoreAction.Sync: OpenSheet(ActiveSheet.Sync); break;
                case MoreAction.Settings: OpenSheet(ActiveSheet.Settings); break;
                default: OpenSheet(ActiveSheet.Tools); break;
            }
        };

        SettingsViewControl.ThemeChanged += mode => _host.UpdateSettings(s => s.Theme = mode);
        SettingsViewControl.LanguageChanged += lang => _host.UpdateSettings(s =>
        {
            s.FollowSystemLanguage = lang is null;
            if (lang.HasValue) s.Language = lang.Value;
        });
        SettingsViewControl.PriorityChanged += order => _host.SetTransportPriority(order);
        SettingsViewControl.CloudFallbackChanged += enabled => _host.SetCloudFallbackEnabled(enabled);
        SettingsViewControl.RelayAddressSaved += addr =>
        {
            if (!_host.SetRelayAddress(addr, enableFallback: true))
            {
                ShowToast(new Strings(_host.Settings.Language).RelayInvalidAddress);
            }
        };
        SettingsViewControl.UnpairRequested += () =>
        {
            CloseSheetImmediate();
            _ = _host.UnpairAsync();
        };

        RootGrid.ActualThemeChanged += (_, _) => Refresh();
        Refresh();
    }

    internal void RunTrayCommand(TrayCommand command)
    {
        if (command == TrayCommand.Clipboard)
        {
            if (_host.IsPaired && !_host.FocusMode.IsActive)
                _host.UpdateSettings(cfg => cfg.ClipboardSyncEnabled = !cfg.ClipboardSyncEnabled);
            return;
        }
        if (command == TrayCommand.Mirror && _host.IsConnected)
        {
            _mirror.Open();
            return;
        }
        ShowAndActivate();
        if (command == TrayCommand.Updates) _updates?.CheckManually();
        if (!_host.IsPaired || _host.AwaitingPairingActivation || _host.PairingSucceeded) return;
        if (_activeSheet == ActiveSheet.ConnectionInfo) StopSignalTimer();
        switch (command)
        {
            case TrayCommand.Settings:
            case TrayCommand.Updates: OpenSheet(ActiveSheet.Settings); break;
            case TrayCommand.Notifications: OpenSheet(ActiveSheet.Notifications); break;
            case TrayCommand.Home:
            case TrayCommand.Files:
                CloseSheet();
                _activeTab = command == TrayCommand.Files ? AppTab.Files : AppTab.Home;
                Refresh();
                break;
        }
    }

    private bool IsEligiblePairedForNavigation =>
        _host.IsPaired && !_host.AwaitingPairingActivation && _host.SasCode is null && !_host.PairingSucceeded;

    private bool PrepareStartPanelNavigation()
    {
        if (!IsEligiblePairedForNavigation) return false;
        ShowAndActivate();
        if ((_activeSheet == ActiveSheet.Call && _callNumberDraft.Length != 0) ||
            (_activeSheet == ActiveSheet.SendFile && _sendFileSelection.Count != 0) ||
            (_activeSheet == ActiveSheet.SendLink && _linkDraft.Length != 0))
        {
            ShowToast(new Strings(_host.Settings.Language).StartPanelDraftNotice);
            return false;
        }
        if (_activeSheet == ActiveSheet.ConnectionInfo) StopSignalTimer();
        return true;
    }

    internal void OpenHomeFromStartPanel()
    {
        if (!PrepareStartPanelNavigation()) return;
        CloseSheetImmediate();
        _activeTab = AppTab.Home;
        Refresh();
    }

    internal void OpenClipboardFromStartPanel()
    {
        if (!PrepareStartPanelNavigation()) return;
        CloseSheetImmediate();
        _activeTab = AppTab.Clipboard;
        Refresh();
    }

    internal void OpenPhotosFromStartPanel()
    {
        if (!PrepareStartPanelNavigation() || !_host.HasBulkConnection) return;
        CloseSheetImmediate();
        _activeTab = AppTab.Photos;
        Refresh();
    }

    internal void OpenSendFilesFromStartPanel()
    {
        if (!PrepareStartPanelNavigation() || !_host.HasBulkConnection) return;
        OpenSheet(ActiveSheet.SendFile);
    }

    internal void OpenCallFromStartPanel()
    {
        if (!IsEligiblePairedForNavigation || !_host.IsConnected) return;
        _ = OpenProtectedContactsAsync(embedded: false);
    }

    internal void OpenMirrorFromStartPanel()
    {
        if (!IsEligiblePairedForNavigation || !_host.HasBulkConnection) return;
        _mirror.OpenAndroid();
    }

    internal void OpenTransferDetailFromStartPanel(string transferId)
    {
        if (!PrepareStartPanelNavigation()) return;
        if (!_host.FileTransfers.Items.Any(i => i.Id == transferId))
        {
            ShowToast(new Strings(_host.Settings.Language).StartPanelItemUnavailableNotice);
            return;
        }
        _selectedTransferDetailId = transferId;
        OpenSheet(ActiveSheet.TransferDetail);
    }

    internal void OpenStartPanelSettingsFromStartPanel()
    {
        if (!PrepareStartPanelNavigation()) return;
        OpenSheet(ActiveSheet.Settings);
        SettingsViewControl.OpenSection("start_menu");
        Refresh();
        SheetScroll.ChangeView(null, 0, null, true);
    }

    public void ShowAndActivate()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        bool wasHidden = !AppWindow.IsVisible;
        bool wasIconic = IsIconic(hwnd);
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        AppWindow.Show();
        if (wasIconic || IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
        UI.StartPanel.StartPanelNative.BringWindowToForeground(hwnd);
        Activate();
        if (wasHidden) SendMessageW(hwnd, WmNcMouseLeave, IntPtr.Zero, IntPtr.Zero);
    }

    public void AllowClose()
    {
        _allowClose = true;
        StopSignalTimer();
    }

    public void ShowToast(string message)
    {
        var effectiveTheme = RootGrid.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        var palette = SkeinLinkPalette.ForTheme(effectiveTheme);
        ToastOverlay.Background = new SolidColorBrush(palette.BackdropMiddle);
        ToastOverlay.BorderBrush = palette.SurfaceStrokeBrush;
        ToastIcon.StrokeBrush = palette.BrandInkBrush;
        ToastText.Text = message;
        ToastText.Foreground = palette.OnSurfaceBrush;
        ToastOverlay.Visibility = Visibility.Visible;
        MotionHelper.AnimateOpacity(ToastOverlay, 1.0, TimeSpan.FromMilliseconds(160));

        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2400) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer?.Stop();
            MotionHelper.AnimateOpacity(ToastOverlay, 0.0, TimeSpan.FromMilliseconds(180));
            var hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            hideTimer.Tick += (_, _) =>
            {
                hideTimer.Stop();
                if (ToastOverlay.Opacity < 0.05) ToastOverlay.Visibility = Visibility.Collapsed;
            };
            hideTimer.Start();
        };
        _toastTimer.Start();
    }

    private void CenterOnPrimaryWorkArea()
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        int x = work.X + Math.Max(0, (work.Width - AppWindow.Size.Width) / 2);
        int y = work.Y + Math.Max(0, (work.Height - AppWindow.Size.Height) / 2);
        AppWindow.Move(new PointInt32(x, y));
    }

    private double GetDpiScale()
    {
        try
        {
            uint dpi = GetDpiForWindow(WindowNative.GetWindowHandle(this));
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
        catch { return 1.0; }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose) return;
        args.Cancel = true;
        _host.StopMicrophoneCheck();
        _host.SetBleRssiRequested(false);
        sender.Hide();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        MinimizeHover.Opacity = 0;
        ShowWindow(WindowNative.GetWindowHandle(this), SwMinimize);
    }

    private void HeaderSettingsButton_Click(object sender, RoutedEventArgs e) => OpenSheet(ActiveSheet.Settings);
    private void SheetClose_Click(object sender, RoutedEventArgs e) => CloseSheet();
    private void SheetScrim_Tapped(object sender, TappedRoutedEventArgs e) => CloseSheet();

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && UpdateDialogOverlay.Visibility == Visibility.Visible)
        {
            _updates?.DismissNotice();
            e.Handled = true;
            return;
        }
        if (e.Key == VirtualKey.Escape && _activeSheet != ActiveSheet.None)
        {
            CloseSheet();
            e.Handled = true;
        }
    }

    private DispatcherTimer? _signalTimer;

    private void StopSignalTimer()
    {
        _signalTimer?.Stop();
        _signalTimer = null;
        _host.CancelBleProximityCalibration();
        _host.SetBleRssiRequested(false);
    }

    private void OpenSheet(ActiveSheet sheet)
    {
        _closingSheet = false;
        _renderedSheetKey = string.Empty;
        if (sheet == ActiveSheet.Settings) SettingsViewControl.ResetToOverview();
        if (sheet == ActiveSheet.SendLink)
        {
            _linkDraft = string.Empty;
            _linkError = null;
        }
        if (sheet == ActiveSheet.Focus)
        {
            _chosenFocusDuration = _host.FocusMode.SelectedDuration;
        }
        if (sheet == ActiveSheet.Tools)
        {
            _toolQuery = string.Empty;
        }
        if (sheet == ActiveSheet.Notifications)
        {
            _sheetNotificationsPicker?.ResetSearch();
        }
        if (sheet == ActiveSheet.RemoteScanResult)
        {
            _showCardPan = false;
            ScheduleCardPanAutoClose();
        }
        else
        {
            StopCardPanAutoClose();
        }
        if (sheet == ActiveSheet.SendFile && _activeSheet != ActiveSheet.SendFile)
        {
            _sendFileSelection.Clear();
        }
        if (sheet == ActiveSheet.Music)
        {
            EnsureMusicTickTimer();
        }
        else
        {
            StopMusicTickTimer();
        }
        double previousHeight = _activeSheet == ActiveSheet.None ? 0 : SheetCard.ActualHeight;
        _activeSheet = sheet;
        SheetOverlay.Visibility = Visibility.Visible;
        Refresh();
        SheetScroll.ChangeView(null, 0, null, true);
        if (previousHeight > 0)
            MotionHelper.ResizeSheet(SheetCard, SheetContent, previousHeight);
        else
            MotionHelper.AttachSheetEntrance(SheetCard, SheetScrim);
    }

    private void CloseSheet()
    {
        if (_activeSheet == ActiveSheet.None || _closingSheet) return;
        var closingKind = _activeSheet;
        if (closingKind == ActiveSheet.ConnectionInfo) StopSignalTimer();
        _closingSheet = true;
        StopMusicTickTimer();
        StopCardPanAutoClose();
        MotionHelper.AttachSheetExit(SheetCard, SheetScrim, () =>
        {
            _closingSheet = false;
            _activeSheet = ActiveSheet.None;
            _renderedSheetKey = string.Empty;
            ClearSheetRefs();
            SheetOverlay.Visibility = Visibility.Collapsed;
            if (closingKind == ActiveSheet.RemoteScanResult && _host.ActiveRemoteScanCard is not null)
            {
                _host.DismissRemoteScanCard();
            }
            Refresh();
        });
    }

    private void CloseSheetImmediate()
    {
        if (_activeSheet == ActiveSheet.ConnectionInfo) StopSignalTimer();
        _closingSheet = false;
        StopMusicTickTimer();
        StopCardPanAutoClose();
        _activeSheet = ActiveSheet.None;
        _renderedSheetKey = string.Empty;
        ClearSheetRefs();
        SheetOverlay.Visibility = Visibility.Collapsed;
    }

    private void ClearSheetRefs()
    {
        _syncClipToggle = null;
        _syncOtpToggle = null;
        _syncNotifToggle = null;
        _syncSubtitleText = null;
        _focusRemainingText = null;
        _deviceStatusText = null;
        _deviceCallBtn = null;
        _deviceFindBtn = null;
        _deviceFindIcon = null;
        _deviceFindTitle = null;
        _deviceFindDetail = null;
        _deviceSoundRow = null;
        _deviceSoundToggle = null;
        _deviceDndRow = null;
        _deviceDndToggle = null;
        _sheetNotificationsPicker = null;
        _musicSheetArtBorder = null;
        _musicSheetArtFallback = null;
        _musicSheetTitle = null;
        _musicSheetArtist = null;
        _musicSheetElapsed = null;
        _musicSheetDuration = null;
        _musicSheetSeekSlider = null;
        _musicSheetPlayBtn = null;
        _musicSheetPlayIcon = null;
        _musicSheetPrevBtn = null;
        _musicSheetNextBtn = null;
        _musicSheetLikeBtn = null;
        _musicSheetLikeIcon = null;
        _musicSheetDislikeBtn = null;
        _musicSheetDislikeIcon = null;
        _musicSheetVolumeSlider = null;
        _musicSheetArtworkBytes = null;
    }

    private void UpdateCaptionButtons(SkeinLinkColorSet palette)
    {
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;
        var tb = AppWindow.TitleBar;
        tb.BackgroundColor = Colors.Transparent;
        tb.InactiveBackgroundColor = Colors.Transparent;
        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        tb.ButtonForegroundColor = palette.OnSurface;
        tb.ButtonInactiveForegroundColor = Color.FromArgb(140, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B);
        tb.ButtonHoverBackgroundColor = Color.FromArgb(24, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B);
        tb.ButtonHoverForegroundColor = palette.OnSurface;
        tb.ButtonPressedBackgroundColor = Color.FromArgb(40, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B);
        tb.ButtonPressedForegroundColor = palette.OnSurface;
    }

    public void Refresh()
    {
        RootGrid.RequestedTheme = ThemeManager.ToElementTheme(_host.Settings.Theme);
        var effectiveTheme = RootGrid.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        var palette = SkeinLinkPalette.ForTheme(effectiveTheme);
        var s = new Strings(_host.Settings.Language);
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));

        UpdateCaptionButtons(palette);
        MinimizeButton.Foreground = palette.OnSurfaceBrush;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MinimizeButton, s.MinimizeWindow);
        ToolTipService.SetToolTip(MinimizeButton, s.MinimizeWindow);
        UpdateDialogOverlayVisuals(_updates?.Notice, s, palette);

        palette.ApplyBackdrop(RootGrid, GlowStartLayer, GlowEndLayer);
        BottomFade.Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = Color.FromArgb(0, palette.BackdropBottom.R, palette.BackdropBottom.G, palette.BackdropBottom.B), Offset = 0 },
                new GradientStop { Color = Color.FromArgb(56, palette.BackdropBottom.R, palette.BackdropBottom.G, palette.BackdropBottom.B), Offset = 0.45 },
                new GradientStop { Color = Color.FromArgb(184, palette.BackdropBottom.R, palette.BackdropBottom.G, palette.BackdropBottom.B), Offset = 0.75 },
                new GradientStop { Color = palette.BackdropBottom, Offset = 1 }
            }
        };

        HeaderTitle.Foreground = palette.OnSurfaceBrush;
        HeaderSettingsButton.Background = palette.SurfaceFillBrush;
        HeaderSettingsButton.BorderBrush = palette.SurfaceStrokeBrush;
        HeaderSettingsButton.BorderThickness = new Thickness(1);
        HeaderSettingsIcon.StrokeBrush = palette.OnSurfaceBrush;
        ToolTipService.SetToolTip(HeaderSettingsButton, s.Settings);

        bool showPairing = !_host.IsPaired || _host.AwaitingPairingActivation || _host.SasCode is not null || _host.PairingSucceeded;
        bool tabChanged = _lastRenderedTab != _activeTab;
        _lastRenderedTab = _activeTab;

        if (showPairing)
        {
            HeaderSettingsButton.Visibility = Visibility.Collapsed;
            NavControl.Visibility = Visibility.Collapsed;
            FocusIndicatorPill.Visibility = Visibility.Collapsed;
            BottomFade.Visibility = Visibility.Collapsed;
            SheetOverlay.Visibility = Visibility.Collapsed;
            PairingViewControl.Visibility = Visibility.Visible;
            HomeViewControl.Visibility = Visibility.Collapsed;
            ClipboardViewControl.Visibility = Visibility.Collapsed;
            FilesViewControl.Visibility = Visibility.Collapsed;
            PhotosViewControl.Visibility = Visibility.Collapsed;
            MoreViewControl.Visibility = Visibility.Collapsed;
            PlaceholderControl.Visibility = Visibility.Collapsed;
            PairingViewControl.Update(_host, s, effectiveTheme);
            return;
        }

        HeaderSettingsButton.Visibility = Visibility.Visible;
        NavControl.Visibility = Visibility.Visible;
        BottomFade.Visibility = Visibility.Visible;
        PairingViewControl.Visibility = Visibility.Collapsed;

        if (_host.FocusMode.IsActive && _activeTab != AppTab.Home)
        {
            FocusIndicatorPill.Visibility = Visibility.Visible;
            FocusIndicatorPill.Background = new SolidColorBrush(palette.BackdropMiddle);
            FocusIndicatorPill.BorderBrush = palette.BrandInkBrush;
            FocusIndicatorIcon.StrokeBrush = palette.BrandInkBrush;
            string timer = _host.FocusMode.ExpiresAtUtc.HasValue ? _host.FocusMode.RemainingText : s.FocusWithoutTimer;
            FocusIndicatorText.Text = $"{s.FocusTitle} · {timer}";
            FocusIndicatorText.Foreground = palette.OnSurfaceBrush;
        }
        else
        {
            FocusIndicatorPill.Visibility = Visibility.Collapsed;
        }

        switch (_activeTab)
        {
            case AppTab.Home:
                HomeViewControl.Visibility = Visibility.Visible;
                ClipboardViewControl.Visibility = Visibility.Collapsed;
                FilesViewControl.Visibility = Visibility.Collapsed;
                PhotosViewControl.Visibility = Visibility.Collapsed;
                MoreViewControl.Visibility = Visibility.Collapsed;
                PlaceholderControl.Visibility = Visibility.Collapsed;
                HomeViewControl.Update(_host, s, effectiveTheme);
                HomeViewControl.UpdateBanner(_updates?.Available, s, effectiveTheme);
                if (tabChanged) HomeViewControl.PlayEntrance();
                break;

            case AppTab.Clipboard:
                HomeViewControl.Visibility = Visibility.Collapsed;
                ClipboardViewControl.Visibility = Visibility.Visible;
                FilesViewControl.Visibility = Visibility.Collapsed;
                PhotosViewControl.Visibility = Visibility.Collapsed;
                MoreViewControl.Visibility = Visibility.Collapsed;
                PlaceholderControl.Visibility = Visibility.Collapsed;
                ClipboardViewControl.Update(_host, s, effectiveTheme);
                if (tabChanged) ClipboardViewControl.PlayEntrance();
                break;

            case AppTab.Files:
                HomeViewControl.Visibility = Visibility.Collapsed;
                ClipboardViewControl.Visibility = Visibility.Collapsed;
                FilesViewControl.Visibility = Visibility.Visible;
                PhotosViewControl.Visibility = Visibility.Collapsed;
                MoreViewControl.Visibility = Visibility.Collapsed;
                PlaceholderControl.Visibility = Visibility.Collapsed;
                FilesViewControl.Update(_host, s, effectiveTheme);
                if (tabChanged) FilesViewControl.PlayEntrance();
                break;

            case AppTab.Photos:
                HomeViewControl.Visibility = Visibility.Collapsed;
                ClipboardViewControl.Visibility = Visibility.Collapsed;
                FilesViewControl.Visibility = Visibility.Collapsed;
                PhotosViewControl.Visibility = Visibility.Visible;
                MoreViewControl.Visibility = Visibility.Collapsed;
                PlaceholderControl.Visibility = Visibility.Collapsed;
                PhotosViewControl.EnsurePhotosLoaded(_host, tabChanged);
                PhotosViewControl.Update(_host, s, effectiveTheme);
                if (tabChanged) PhotosViewControl.PlayEntrance();
                break;

            case AppTab.More:
                HomeViewControl.Visibility = Visibility.Collapsed;
                ClipboardViewControl.Visibility = Visibility.Collapsed;
                FilesViewControl.Visibility = Visibility.Collapsed;
                PhotosViewControl.Visibility = Visibility.Collapsed;
                PlaceholderControl.Visibility = Visibility.Collapsed;
                MoreViewControl.Visibility = Visibility.Visible;
                MoreViewControl.Update(_host, s, effectiveTheme);
                if (tabChanged) MoreViewControl.PlayEntrance();
                break;
        }

        NavControl.Update(_activeTab, [s.NavHome, s.NavClipboard, s.NavFiles, s.NavPhotos, s.NavMore], effectiveTheme);

        if (_host.ActiveRemoteScanCard is { } incomingCard)
        {
            if (_lastAutoOpenedScanRequestId != incomingCard.RequestId)
            {
                _lastAutoOpenedScanRequestId = incomingCard.RequestId;
                if (_activeSheet != ActiveSheet.RemoteScanResult)
                {
                    OpenSheet(ActiveSheet.RemoteScanResult);
                    return;
                }
            }
        }
        else if (_activeSheet == ActiveSheet.RemoteScanResult && !_closingSheet)
        {
            _lastAutoOpenedScanRequestId = null;
            CloseSheetImmediate();
        }
        else
        {
            _lastAutoOpenedScanRequestId = null;
        }

        if (_activeSheet == ActiveSheet.Reconnect && _host.IsConnected)
            CloseSheet();
        else if (_activeSheet == ActiveSheet.ConnectionInfo && !_host.IsConnected && !_closingSheet)
        {
            StopSignalTimer();
            _activeSheet = ActiveSheet.Reconnect;
        }

        if (_activeSheet != ActiveSheet.None && !_closingSheet)
        {
            SheetOverlay.Visibility = Visibility.Visible;
            var scrimTint = effectiveTheme == ElementTheme.Light
                ? Color.FromArgb(80, 15, 23, 42)
                : Color.FromArgb(118, 6, 10, 20);
            if (SheetScrim.Background is not AcrylicBrush current || current.FallbackColor != scrimTint)
                SheetScrim.Background = new AcrylicBrush
                {
                    TintColor = Color.FromArgb(255, scrimTint.R, scrimTint.G, scrimTint.B),
                    TintOpacity = effectiveTheme == ElementTheme.Light ? 0.12 : 0.24,
                    TintLuminosityOpacity = 0.1,
                    FallbackColor = scrimTint
                };
            SheetCard.Background = new SolidColorBrush(palette.BackdropMiddle);
            SheetCard.BorderBrush = palette.SurfaceStrokeBrush;
            SheetTitleText.Foreground = palette.OnSurfaceBrush;
            SheetCloseIcon.StrokeBrush = palette.OnSurfaceBrush;

            if (_activeSheet == ActiveSheet.Settings)
            {
                SheetTitleText.Text = s.Settings;
                SettingsViewControl.Visibility = Visibility.Visible;
                SimpleSheetBody.Visibility = Visibility.Collapsed;
                SettingsViewControl.Update(_host, s, effectiveTheme);
            }
            else
            {
                SettingsViewControl.Visibility = Visibility.Collapsed;
                SimpleSheetBody.Visibility = Visibility.Visible;

                string sheetExtra = _activeSheet switch
                {
                    ActiveSheet.ConnectionInfo => $"{_host.ActiveTransportId}|{_host.UsbNeedsDriver}",
                    ActiveSheet.Reconnect => $"{_host.UsbNeedsDriver}|{_host.BluetoothRadioOn}|{_host.BluetoothRadioAvailable}|{_host.Settings.CloudFallbackEnabled}",
                    ActiveSheet.Tools => $"{_toolQuery}|{_host.CanRemoteScan}|{_host.CanScanDocument}|{_host.IsConnected}|{_host.CanCheckMicrophone}",
                    ActiveSheet.Music => _host.CurrentMusic is { } m
                        ? $"{m.SessionId}|{m.DurationMs > 0}|{m.CanSeekTo}|{m.CanLike}|{m.CanDislike}|{m.CanSetVolume && m.VolumeMax > m.VolumeMin}"
                        : "none",
                    ActiveSheet.RemoteScanResult => $"{_host.ActiveRemoteScanCard?.RequestId}|{_showCardPan}",
                    ActiveSheet.SendFile => $"{_host.HasBulkConnection}|{_host.IsConnected}|{string.Join("|", _sendFileSelection)}",
                    ActiveSheet.PhoneFiles => $"{_phoneFilesOpening}|{_host.FileBrowser.IsLoadingRoot}|{_phoneFilesPermissionDenied}|{_host.FileBrowser.CurrentLocation.Id}|{_host.FileBrowser.IsLoading}|{_host.FileBrowser.IsPreviewLoading}|{_host.FileBrowser.Error}|{_host.FileBrowser.HasMore}|{string.Join(",", _host.FileBrowser.SortedEntries.Select(e => e.EntryId))}",
                    ActiveSheet.TransferDetail => _host.FileTransfers.Items.FirstOrDefault(i => i.Id == _selectedTransferDetailId) is { } td
                        ? $"{td.Id}|{td.State}|{(int)(td.Progress * 100)}|{td.Error}"
                        : "missing",
                    ActiveSheet.Call => $"{_host.IsConnected}|{_host.AndroidDeviceName}",
                    ActiveSheet.Contacts => $"{_host.IsConnected}|{_host.PersonalData.IsLoading}|{_host.PersonalData.Error}|{string.Join(",", _host.PersonalData.Contacts.Select(c => $"{c.ContactId}:{c.DisplayName}:{c.Phones.Count}"))}",
                    _ => string.Empty
                };
                string sheetKey = $"{_activeSheet}|{(int)s.Language}|{(int)effectiveTheme}|{sheetExtra}";
                if (_activeSheet is ActiveSheet.Focus or ActiveSheet.Sync) sheetKey += $"|{_host.FocusMode.IsActive}";
                if (_activeSheet == ActiveSheet.SendLink) sheetKey += $"|{_linkError}";
                if (sheetKey != _renderedSheetKey)
                {
                    _renderedSheetKey = sheetKey;
                    BuildSheetContent(_activeSheet, s, palette, muted, effectiveTheme);
                }
                else
                {
                    UpdateActiveSheetInPlace(s, effectiveTheme);
                }
            }
        }
    }

    private void UpdateActiveSheetInPlace(Strings s, ElementTheme effectiveTheme)
    {
        var palette = SkeinLinkPalette.ForTheme(effectiveTheme);
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var faint = new SolidColorBrush(Color.FromArgb(115, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));

        switch (_activeSheet)
        {
            case ActiveSheet.Sync:
                bool focusOn = _host.FocusMode.IsActive;
                if (_syncSubtitleText is not null)
                    _syncSubtitleText.Text = focusOn ? s.FocusPausedSyncSummary : s.SyncPanelSubtitle;
                _syncClipToggle?.SetState(_host.Settings.ClipboardSyncEnabled, effectiveTheme, isEnabled: !focusOn, animate: true);
                _syncOtpToggle?.SetState(_host.Settings.OneTimeCodeEnabled, effectiveTheme, isEnabled: !focusOn, animate: true);
                _syncNotifToggle?.SetState(_host.Settings.NotificationsEnabled, effectiveTheme, isEnabled: !focusOn, animate: true);
                break;

            case ActiveSheet.Focus:
                if (_focusRemainingText is not null)
                {
                    _focusRemainingText.Text = _host.FocusMode.ExpiresAtUtc.HasValue
                        ? _host.FocusMode.RemainingText
                        : s.FocusUntilOff;
                }
                break;

            case ActiveSheet.Device:
                UpdateDeviceSheetInPlace(s, palette, muted, effectiveTheme);
                break;

            case ActiveSheet.Notifications:
                _sheetNotificationsPicker?.Update(_host, s, effectiveTheme);
                break;

            case ActiveSheet.Music:
                UpdateMusicSheetInPlace(s, palette, faint);
                break;
        }
    }

    private void UpdateDeviceSheetInPlace(Strings s, SkeinLinkColorSet palette, SolidColorBrush muted, ElementTheme effectiveTheme)
    {
        bool connected = _host.IsConnected;
        SheetTitleText.Text = _host.AndroidDeviceName;
        if (_deviceStatusText is not null)
        {
            var baseStatus = connected
                ? s.ConnectedWithChannel(_host.ActiveTransportDisplayName)
                : _host.IsConnectingSecondary
                    ? s.ConnectingStatus
                    : s.Disconnected;
            _deviceStatusText.Text = connected && _host.PeerBatteryLevel.HasValue
                ? baseStatus + s.DeviceBatterySuffix(_host.PeerBatteryLevel.Value)
                : baseStatus;
        }

        if (_deviceCallBtn is not null) _deviceCallBtn.IsEnabled = connected;
        if (_deviceFindBtn is not null) _deviceFindBtn.IsEnabled = _host.CanFindPhone;
        if (_deviceFindIcon is not null) _deviceFindIcon.IconName = _host.IsFindingPhone ? "stop" : "find-android";
        if (_deviceFindTitle is not null) _deviceFindTitle.Text = _host.IsFindingPhone ? s.StopFindAndroid : s.FindAndroid;
        if (_deviceFindDetail is not null) _deviceFindDetail.Text = _host.IsFindingPhone ? s.StopFindAndroidDetail : s.FindAndroidDetail;

        bool soundEnabled = connected && _host.PeerRingerMode is not null;
        if (_deviceSoundRow is not null)
        {
            _deviceSoundRow.Opacity = soundEnabled ? 1.0 : 0.48;
        }
        _deviceSoundToggle?.SetState(_host.PeerRingerMode == "normal", effectiveTheme, isEnabled: soundEnabled, animate: true);

        bool dndEnabled = connected && _host.PeerHasNotificationPolicyAccess == true && _host.PeerIsDoNotDisturbActive.HasValue;
        if (_deviceDndRow is not null)
        {
            _deviceDndRow.Opacity = dndEnabled ? 1.0 : 0.48;
            ToolTipService.SetToolTip(_deviceDndRow,
                _host.PeerHasNotificationPolicyAccess == true ? s.AndroidDnd : s.AndroidDndHint);
        }
        _deviceDndToggle?.SetState(_host.PeerIsDoNotDisturbActive == true, effectiveTheme, isEnabled: dndEnabled, animate: true);
    }

    private void UpdateMusicSheetInPlace(Strings s, SkeinLinkColorSet palette, SolidColorBrush faint)
    {
        if (_host.CurrentMusic is not { } music) return;
        var effTheme = RootGrid.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        if (_musicSheetTitle is not null) _musicSheetTitle.Text = music.Title;
        if (_musicSheetArtist is not null) _musicSheetArtist.Text = string.IsNullOrWhiteSpace(music.Artist) ? music.AppName : music.Artist;
        if (_musicSheetPrevBtn is not null) _musicSheetPrevBtn.IsEnabled = music.CanSkipPrevious;
        if (_musicSheetNextBtn is not null) _musicSheetNextBtn.IsEnabled = music.CanSkipNext;
        if (_musicSheetPlayBtn is not null) _musicSheetPlayBtn.IsEnabled = music.CanPlayPause;
        if (_musicSheetPlayIcon is not null) _musicSheetPlayIcon.IconName = music.IsPlaying ? "pause-fill" : "play-fill";

        if (_musicSheetLikeIcon is not null)
        {
            _musicSheetLikeIcon.IconName = music.IsLiked ? "thumbs-up-fill" : "thumbs-up";
            _musicSheetLikeIcon.StrokeBrush = music.IsLiked ? palette.BrandInkBrush : palette.OnSurfaceBrush;
        }
        if (_musicSheetDislikeIcon is not null)
        {
            _musicSheetDislikeIcon.IconName = music.IsDisliked ? "thumbs-down-fill" : "thumbs-down";
            _musicSheetDislikeIcon.StrokeBrush = music.IsDisliked ? palette.BrandInkBrush : palette.OnSurfaceBrush;
        }

        var now = DateTimeOffset.UtcNow;
        long elapsedMs = _isDraggingSeek || now < _seekPreviewUntil
            ? _seekPreviewMs
            : music.ElapsedMs(_host.MusicStateReceivedAt, now);
        if (_musicSheetElapsed is not null) _musicSheetElapsed.Text = FormatTrackTime(elapsedMs);
        if (_musicSheetDuration is not null) _musicSheetDuration.Text = FormatTrackTime(music.DurationMs);

        if (_musicSheetSeekSlider is not null && !_isDraggingSeek && music.DurationMs > 0)
        {
            _musicSheetSeekSlider.SetRangeAndValue(0, music.DurationMs, Math.Clamp(elapsedMs, 0, music.DurationMs), music.CanSeekTo, effTheme);
        }
        if (_musicSheetVolumeSlider is not null && !_isDraggingVolume)
        {
            int vol = now < _volumePreviewUntil ? _volumePreviewLevel : music.VolumeLevel;
            _musicSheetVolumeSlider.SetRangeAndValue(music.VolumeMin, music.VolumeMax, Math.Clamp(vol, music.VolumeMin, music.VolumeMax), true, effTheme, stepFrequency: 1);
        }

        UpdateMusicSheetArtwork(music.ArtworkJpeg, palette);
    }

    private async void UpdateMusicSheetArtwork(byte[] artwork, SkeinLinkColorSet palette)
    {
        if (_musicSheetArtBorder is null || _musicSheetArtFallback is null) return;
        if (artwork.Length == 0)
        {
            _musicSheetArtworkBytes = null;
            _musicSheetArtBorder.Background = palette.SurfaceFillBrush;
            _musicSheetArtFallback.Visibility = Visibility.Visible;
            return;
        }
        if (_musicSheetArtworkBytes is not null && _musicSheetArtworkBytes.AsSpan().SequenceEqual(artwork)) return;
        _musicSheetArtworkBytes = artwork.ToArray();
        try
        {
            var bmp = new BitmapImage { DecodePixelWidth = 120, DecodePixelHeight = 120 };
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(_musicSheetArtworkBytes.AsBuffer());
            stream.Seek(0);
            await bmp.SetSourceAsync(stream);
            if (_musicSheetArtBorder is not null && _musicSheetArtFallback is not null)
            {
                _musicSheetArtBorder.Background = new ImageBrush { ImageSource = bmp, Stretch = Stretch.UniformToFill };
                _musicSheetArtFallback.Visibility = Visibility.Collapsed;
            }
        }
        catch { }
    }

    private void BuildSheetContent(ActiveSheet sheet, Strings s, SkeinLinkColorSet palette, SolidColorBrush muted, ElementTheme effectiveTheme)
    {
        SimpleSheetBody.Children.Clear();
        SimpleSheetBody.Spacing = sheet == ActiveSheet.Tools ? 2 : 12;
        ClearSheetRefs();
        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;
        var primaryStyle = Application.Current.Resources["MacPrimaryButtonStyle"] as Style;
        var divider = palette.DividerBrush;
        var faint = new SolidColorBrush(Color.FromArgb(115, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));

        switch (sheet)
        {
            case ActiveSheet.Device:
                BuildDeviceSheet(s, palette, muted, faint, divider, surfaceStyle, effectiveTheme);
                break;

            case ActiveSheet.ConnectionInfo:
                SheetTitleText.Text = s.ConnectionInfoTitle;
                SimpleSheetBody.Children.Add(new TextBlock
                {
                    Text = s.ConnectionAvailable(_host.AndroidDeviceName),
                    FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = muted
                });
                bool isBleOnly = _host.ActiveTransportId == SkeinLink.Core.Settings.TransportPriorityDefaults.Ble;
                AddSheetCard(palette, s.ActiveChannelFormat(_host.ActiveTransportDetailedName),
                    isBleOnly ? s.ChannelBleOnlyHint : s.ChannelSupportsFilesHint, muted);
                if (_host.UsbNeedsDriver)
                    AddSheetCard(palette, s.TransportUsbTitle, s.UsbDriverHint, muted);
                break;

            case ActiveSheet.Reconnect:
                SheetTitleText.Text = s.ReconnectTitle;
                var hintBrush = new SolidColorBrush(Color.FromArgb(166, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
                var help = new StackPanel { Spacing = 18, Margin = new Thickness(4, 0, 0, 0) };
                help.Children.Add(new TextBlock { Text = s.NoConnection, FontSize = 13, Foreground = hintBrush });
                void AddHint(string title, string detail, bool issue = true)
                {
                    var section = new StackPanel { Spacing = issue ? 7 : 18 };
                    section.Children.Add(new TextBlock
                    {
                        Text = title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = issue ? palette.BrandInkBrush : palette.OnSurfaceBrush, TextWrapping = TextWrapping.Wrap
                    });
                    section.Children.Add(new TextBlock
                    {
                        Text = detail, FontSize = 13, Foreground = hintBrush, TextWrapping = TextWrapping.Wrap
                    });
                    help.Children.Add(section);
                }
                if (_host.BluetoothRadioAvailable == false)
                    AddHint(s.BluetoothUnavailableHintTitle, s.BluetoothUnavailableHintBody);
                else if (_host.BluetoothRadioOn == false)
                    AddHint(s.BluetoothOffHintTitle, s.BluetoothOffHintBody);
                if (!_host.Settings.CloudFallbackEnabled)
                    AddHint(s.RelayDisabledHintTitle, s.RelayDisabledHintBody);
                if (_host.UsbNeedsDriver)
                    AddHint(s.TransportUsbTitle, s.UsbDriverHint);
                if (help.Children.Count == 1)
                {
                    help.Children.Add(new Rectangle { Height = 1, Fill = divider });
                    AddHint(s.ConnectionSteps, s.DisconnectedHint, issue: false);
                }
                SimpleSheetBody.Children.Add(help);
                break;

            case ActiveSheet.Tools:
                BuildToolsSheet(s, palette, muted, surfaceStyle);
                break;

            case ActiveSheet.Notifications:
                SheetTitleText.Text = s.NotificationsSettingsTitle;
                _sheetNotificationsPicker = new NotificationsPickerView();
                _sheetNotificationsPicker.Update(_host, s, effectiveTheme);
                SimpleSheetBody.Children.Add(_sheetNotificationsPicker);
                break;

            case ActiveSheet.Music:
                BuildMusicSheet(s, palette, muted, faint, divider, surfaceStyle, primaryStyle);
                break;

            case ActiveSheet.RemoteScanResult:
                BuildRemoteScanResultSheet(s, palette, muted, surfaceStyle, primaryStyle);
                break;

            case ActiveSheet.Sync:
                SheetTitleText.Text = s.SyncTitle;
                bool focusOn = _host.FocusMode.IsActive;
                _syncSubtitleText = new TextBlock
                {
                    Text = focusOn ? s.FocusPausedSyncSummary : s.SyncPanelSubtitle,
                    FontSize = 12,
                    Foreground = muted,
                    TextWrapping = TextWrapping.Wrap
                };
                SimpleSheetBody.Children.Add(_syncSubtitleText);

                var syncCard = new Border
                {
                    CornerRadius = new CornerRadius(14),
                    BorderThickness = new Thickness(1),
                    Background = palette.SurfaceFillBrush,
                    BorderBrush = palette.SurfaceStrokeBrush,
                    Padding = new Thickness(0)
                };
                var syncStack = new StackPanel { Spacing = 0 };
                var (clipRow, clipToggle) = MakeSyncToggleRow(palette, muted, "clipboard", s.SyncClipboardLabel, s.SyncClipboardDetail,
                    _host.Settings.ClipboardSyncEnabled, !focusOn, effectiveTheme,
                    v => _host.UpdateSettings(cfg => cfg.ClipboardSyncEnabled = v));
                _syncClipToggle = clipToggle;
                syncStack.Children.Add(clipRow);
                syncStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
                var (otpRow, otpToggle) = MakeSyncToggleRow(palette, muted, "number", s.SyncOtpLabel, s.SyncOtpDetail,
                    _host.Settings.OneTimeCodeEnabled, !focusOn, effectiveTheme,
                    v => _host.UpdateSettings(cfg => cfg.OneTimeCodeEnabled = v));
                _syncOtpToggle = otpToggle;
                syncStack.Children.Add(otpRow);
                syncStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
                var (notifRow, notifToggle) = MakeSyncToggleRow(palette, muted, "bell", s.NotificationsTitle, s.SyncNotificationsDetail,
                    _host.Settings.NotificationsEnabled, !focusOn, effectiveTheme,
                    v => _host.UpdateSettings(cfg => cfg.NotificationsEnabled = v));
                _syncNotifToggle = notifToggle;
                syncStack.Children.Add(notifRow);
                syncCard.Child = syncStack;
                SimpleSheetBody.Children.Add(syncCard);

                var allSyncBtn = new Button
                {
                    Style = surfaceStyle,
                    Content = new TextBlock { Text = s.AllSyncSettings, FontSize = 12, Foreground = palette.OnSurfaceBrush },
                    Background = palette.SurfaceFillBrush,
                    BorderBrush = palette.SurfaceStrokeBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    MinHeight = 39,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                allSyncBtn.Click += (_, _) =>
                {
                    var previousHeight = SheetCard.ActualHeight;
                    _activeSheet = ActiveSheet.Settings;
                    _renderedSheetKey = string.Empty;
                    SettingsViewControl.OpenSection("sync");
                    Refresh();
                    MotionHelper.ResizeSheet(SheetCard, SheetContent, previousHeight);
                };
                SimpleSheetBody.Children.Add(allSyncBtn);

                var notifPickerBtn = new Button
                {
                    Style = surfaceStyle,
                    Content = new TextBlock { Text = s.NotificationsSettingsTitle, FontSize = 12, Foreground = palette.OnSurfaceBrush },
                    Background = palette.SurfaceFillBrush,
                    BorderBrush = palette.SurfaceStrokeBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    MinHeight = 39,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                notifPickerBtn.Click += (_, _) => OpenSheet(ActiveSheet.Notifications);
                SimpleSheetBody.Children.Add(notifPickerBtn);

                if (focusOn)
                {
                    var stopBtn = new Button
                    {
                        Style = primaryStyle,
                        Content = new TextBlock { Text = s.FocusTurnOff, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.PrimaryActionLabelBrush },
                        Background = palette.PrimaryActionFillBrush,
                        CornerRadius = new CornerRadius(11),
                        MinHeight = 41,
                        HorizontalAlignment = HorizontalAlignment.Stretch
                    };
                    stopBtn.Click += (_, _) => _host.FocusMode.Stop();
                    SimpleSheetBody.Children.Add(stopBtn);
                }
                break;

            case ActiveSheet.Focus:
                SheetTitleText.Text = s.FocusSheetTitle;
                SimpleSheetBody.Children.Add(new TextBlock
                {
                    Text = s.FocusDescription,
                    FontSize = 12,
                    Foreground = muted,
                    TextWrapping = TextWrapping.Wrap
                });

                var choices = new Dictionary<FocusDuration, Button>();
                Button Choice(FocusDuration duration, string label)
                {
                    var button = new Button
                    {
                        Style = surfaceStyle,
                        Content = new TextBlock { Text = label, FontSize = 12, Foreground = palette.OnSurfaceBrush },
                        MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Stretch,
                        CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1)
                    };
                    choices.Add(duration, button);
                    button.Click += (_, _) =>
                    {
                        _chosenFocusDuration = duration;
                        UpdateSelection();
                    };
                    return button;
                }

                void UpdateSelection()
                {
                    var ink = palette.BrandIndigo;
                    foreach (var (duration, button) in choices)
                    {
                        bool selected = duration == _chosenFocusDuration;
                        button.Background = selected
                            ? new SolidColorBrush(Color.FromArgb(28, ink.R, ink.G, ink.B))
                            : new SolidColorBrush(Colors.Transparent);
                        button.BorderBrush = selected
                            ? new SolidColorBrush(Color.FromArgb(140, ink.R, ink.G, ink.B))
                            : palette.SurfaceStrokeBrush;
                    }
                }

                Border Surface(Button choice) => new()
                {
                    CornerRadius = choice.CornerRadius, Background = palette.SurfaceFillBrush, Child = choice
                };
                var grid4 = new Grid { ColumnSpacing = 8 };
                FocusDuration[] timed = [FocusDuration.FifteenMinutes, FocusDuration.ThirtyMinutes, FocusDuration.OneHour, FocusDuration.TwoHours];
                for (int i = 0; i < timed.Length; i++)
                {
                    var d = timed[i];
                    grid4.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var cell = Surface(Choice(d, s.FocusMinutes(d.GetMinutes()!.Value)));
                    Grid.SetColumn(cell, i);
                    grid4.Children.Add(cell);
                }
                SimpleSheetBody.Children.Add(grid4);
                SimpleSheetBody.Children.Add(Surface(Choice(FocusDuration.UntilTurnedOff, s.FocusUntilOff)));
                UpdateSelection();

                var infoStack = new StackPanel { Spacing = 4 };
                if (_host.FocusMode.IsActive)
                {
                    _focusRemainingText = new TextBlock
                    {
                        Text = _host.FocusMode.ExpiresAtUtc.HasValue ? _host.FocusMode.RemainingText : s.FocusUntilOff,
                        FontSize = 11.5,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        FontFamily = new FontFamily("Consolas"),
                        Foreground = palette.OnSurfaceBrush
                    };
                    infoStack.Children.Add(_focusRemainingText);
                }
                infoStack.Children.Add(new TextBlock { Text = s.FocusAfterHint, FontSize = 11, Foreground = muted, TextWrapping = TextWrapping.Wrap });
                SimpleSheetBody.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(13),
                    Background = palette.SurfaceFillBrush,
                    BorderBrush = palette.SurfaceStrokeBrush,
                    Child = infoStack
                });

                var applyBtn = new Button
                {
                    Style = primaryStyle,
                    Content = new TextBlock
                    {
                        Text = _host.FocusMode.IsActive ? s.FocusChangeDuration : s.FocusTurnOn,
                        FontSize = 12,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = palette.PrimaryActionLabelBrush
                    },
                    Background = palette.PrimaryActionFillBrush,
                    CornerRadius = new CornerRadius(11),
                    MinHeight = 41,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                applyBtn.Click += (_, _) =>
                {
                    _host.FocusMode.Start(_chosenFocusDuration);
                    CloseSheet();
                };
                SimpleSheetBody.Children.Add(applyBtn);

                if (_host.FocusMode.IsActive)
                {
                    var offBtn = new Button
                    {
                        Style = surfaceStyle,
                        Content = new TextBlock { Text = s.FocusTurnOff, FontSize = 12, Foreground = palette.OnSurfaceBrush },
                        Background = palette.SurfaceFillBrush,
                        BorderBrush = palette.SurfaceStrokeBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        MinHeight = 39,
                        HorizontalAlignment = HorizontalAlignment.Stretch
                    };
                    offBtn.Click += (_, _) =>
                    {
                        _host.FocusMode.Stop();
                        CloseSheet();
                    };
                    SimpleSheetBody.Children.Add(offBtn);
                }
                break;

            case ActiveSheet.SendLink:
                SheetTitleText.Text = s.SendLinkTitle;
                SimpleSheetBody.Children.Add(new TextBlock
                {
                    Text = s.SendLinkDescription(_host.AndroidDeviceName),
                    FontSize = 12,
                    Foreground = muted,
                    TextWrapping = TextWrapping.Wrap
                });

                SimpleSheetBody.Children.Add(new TextBlock { Text = s.LinkFieldLabel, FontSize = 11, Foreground = muted });

                var urlFieldGrid = new Grid { MinHeight = 41 };
                var urlBg = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(1),
                    Background = palette.SurfaceFillBrush,
                    BorderBrush = palette.SurfaceStrokeBrush
                };
                var urlFocusRing = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(2),
                    BorderBrush = palette.SelectionInkBrush,
                    Opacity = 0,
                    IsHitTestVisible = false
                };
                var urlBox = new TextBox
                {
                    Style = Application.Current.Resources["MacPlainTextBoxStyle"] as Style,
                    Text = _linkDraft,
                    PlaceholderText = "https://example.com",
                    Foreground = palette.OnSurfaceBrush,
                    FontSize = 12.5,
                    Margin = new Thickness(12, 0, 12, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                urlBox.GotFocus += (_, _) => MotionHelper.AnimateOpacity(urlFocusRing, 1.0, TimeSpan.FromMilliseconds(160));
                urlBox.LostFocus += (_, _) => MotionHelper.AnimateOpacity(urlFocusRing, 0.0, TimeSpan.FromMilliseconds(160));
                urlFieldGrid.Children.Add(urlBg);
                urlFieldGrid.Children.Add(urlFocusRing);
                urlFieldGrid.Children.Add(urlBox);
                SimpleSheetBody.Children.Add(urlFieldGrid);

                if (!string.IsNullOrEmpty(_linkError))
                {
                    SimpleSheetBody.Children.Add(new TextBlock
                    {
                        Text = _linkError,
                        FontSize = 11,
                        Foreground = palette.DangerInkBrush,
                        TextWrapping = TextWrapping.Wrap
                    });
                }

                var sendBtn = new Button
                {
                    Style = primaryStyle,
                    Content = new TextBlock { Text = s.OpenOnAndroid, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.PrimaryActionLabelBrush },
                    Background = palette.PrimaryActionFillBrush,
                    CornerRadius = new CornerRadius(11),
                    MinHeight = 41,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                sendBtn.IsEnabled = !string.IsNullOrWhiteSpace(_linkDraft);
                urlBox.TextChanged += (_, _) =>
                {
                    _linkDraft = urlBox.Text;
                    sendBtn.IsEnabled = !string.IsNullOrWhiteSpace(_linkDraft);
                };
                sendBtn.Click += async (_, _) =>
                {
                    var (ok, err) = await _host.SendLinkAsync(_linkDraft);
                    if (ok)
                    {
                        CloseSheet();
                        ShowToast(s.LinkSentToast);
                    }
                    else
                    {
                        _linkError = err;
                        _renderedSheetKey = string.Empty;
                        Refresh();
                    }
                };
                SimpleSheetBody.Children.Add(sendBtn);
                break;

            case ActiveSheet.SendFile:
                BuildSendFileSheet(s, palette, muted, surfaceStyle, primaryStyle);
                break;

            case ActiveSheet.PhoneFiles:
                BuildPhoneFilesSheet(s, palette, muted, faint, divider, surfaceStyle);
                break;

            case ActiveSheet.TransferDetail:
                BuildTransferDetailSheet(s, palette, muted, surfaceStyle, primaryStyle);
                break;

            case ActiveSheet.Call:
                BuildCallSheet(s, palette, muted, primaryStyle);
                break;

            case ActiveSheet.Contacts:
                BuildContactsSheet(s, palette, muted, faint, divider, surfaceStyle);
                break;
        }
    }

    private void BuildDeviceSheet(
        Strings s,
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        SolidColorBrush faint,
        SolidColorBrush divider,
        Style? surfaceStyle,
        ElementTheme effectiveTheme)
    {
        SheetTitleText.Text = _host.AndroidDeviceName;
        bool connected = _host.IsConnected;
        var baseStatus = connected
            ? s.ConnectedWithChannel(_host.ActiveTransportDisplayName)
            : _host.IsConnectingSecondary
                ? s.ConnectingStatus
                : s.Disconnected;
        _deviceStatusText = new TextBlock
        {
            Text = connected && _host.PeerBatteryLevel.HasValue
                ? baseStatus + s.DeviceBatterySuffix(_host.PeerBatteryLevel.Value)
                : baseStatus,
            FontSize = 12,
            Foreground = muted,
            Margin = new Thickness(2, 0, 0, 4)
        };
        SimpleSheetBody.Children.Add(_deviceStatusText);

        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Background = palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush,
            Padding = new Thickness(0)
        };
        var stack = new StackPanel { Spacing = 0 };

        var findGrid = new Grid { ColumnSpacing = 12 };
        findGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        findGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        findGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _deviceFindIcon = new SkeinIcon { IconName = _host.IsFindingPhone ? "stop" : "find-android", Width = 28, Height = 28, Margin = new Thickness(-2, 0, -2, 0), StrokeBrush = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center };
        var findText = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        _deviceFindTitle = new TextBlock { Text = _host.IsFindingPhone ? s.StopFindAndroid : s.FindAndroid, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush };
        _deviceFindDetail = new TextBlock { Text = _host.IsFindingPhone ? s.StopFindAndroidDetail : s.FindAndroidDetail, FontSize = 11, Foreground = muted, TextWrapping = TextWrapping.Wrap };
        findText.Children.Add(_deviceFindTitle);
        findText.Children.Add(_deviceFindDetail);
        var findChev = new SkeinIcon { IconName = "next", Width = 11, Height = 11, StrokeBrush = faint, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_deviceFindIcon, 0); Grid.SetColumn(findText, 1); Grid.SetColumn(findChev, 2);
        findGrid.Children.Add(_deviceFindIcon); findGrid.Children.Add(findText); findGrid.Children.Add(findChev);
        _deviceFindBtn = new Button
        {
            Style = surfaceStyle,
            Content = findGrid,
            IsEnabled = _host.CanFindPhone,
            CornerRadius = new CornerRadius(14, 14, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(14, 12, 14, 12),
            MinHeight = 58
        };
        _deviceFindBtn.Click += (_, _) => _ = _host.ToggleFindPhoneAsync();
        stack.Children.Add(_deviceFindBtn);
        stack.Children.Add(new Rectangle { Height = 1, Fill = divider });

        var callGrid = new Grid { ColumnSpacing = 12 };
        callGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        callGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        callGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var callIcon = new SkeinIcon { IconName = "call", Width = 23, Height = 23, StrokeBrush = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center };
        var callText = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        callText.Children.Add(new TextBlock { Text = s.CallAndroid, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush });
        callText.Children.Add(new TextBlock { Text = s.CallAndroidDetail, FontSize = 11, Foreground = muted });
        var callChev = new SkeinIcon { IconName = "next", Width = 11, Height = 11, StrokeBrush = faint, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(callIcon, 0); Grid.SetColumn(callText, 1); Grid.SetColumn(callChev, 2);
        callGrid.Children.Add(callIcon); callGrid.Children.Add(callText); callGrid.Children.Add(callChev);
        _deviceCallBtn = new Button
        {
            Style = surfaceStyle,
            Content = callGrid,
            IsEnabled = connected,
            CornerRadius = new CornerRadius(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(14, 12, 14, 12),
            MinHeight = 58
        };
        _deviceCallBtn.Click += (_, _) =>
        {
            _callNumberDraft = string.Empty;
            OpenSheet(ActiveSheet.Call);
        };
        stack.Children.Add(_deviceCallBtn);
        stack.Children.Add(new Rectangle { Height = 1, Fill = divider });

        bool soundEnabled = connected && _host.PeerRingerMode is not null;
        (_deviceSoundRow, _deviceSoundToggle) = MakeDeviceToggleRow(
            palette, muted, "sound", s.AndroidSound, s.AndroidSoundDetail,
            _host.PeerRingerMode == "normal", soundEnabled, effectiveTheme,
            nextOn => _ = _host.SetAndroidPhoneModeAsync("ringer", nextOn ? "normal" : "vibrate"));
        stack.Children.Add(_deviceSoundRow);
        stack.Children.Add(new Rectangle { Height = 1, Fill = divider });

        bool dndEnabled = connected && _host.PeerHasNotificationPolicyAccess == true && _host.PeerIsDoNotDisturbActive.HasValue;
        (_deviceDndRow, _deviceDndToggle) = MakeDeviceToggleRow(
            palette, muted, "moon", s.AndroidDnd, s.AndroidDndDetail,
            _host.PeerIsDoNotDisturbActive == true, dndEnabled, effectiveTheme,
            nextOn => _ = _host.SetAndroidPhoneModeAsync("dnd", nextOn ? "on" : "off"));
        ToolTipService.SetToolTip(_deviceDndRow,
            _host.PeerHasNotificationPolicyAccess == true ? s.AndroidDnd : s.AndroidDndHint);
        stack.Children.Add(_deviceDndRow);

        card.Child = stack;
        SimpleSheetBody.Children.Add(card);

        var connBtn = new Button
        {
            Style = surfaceStyle,
            Content = new TextBlock { Text = s.ConnectionInfoButton, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = palette.OnSurfaceBrush },
            Background = palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            MinHeight = 40,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        connBtn.Click += (_, _) => OpenSheet(_host.IsConnected ? ActiveSheet.ConnectionInfo : ActiveSheet.Reconnect);
        SimpleSheetBody.Children.Add(connBtn);
    }

    private static (Grid Row, MacToggleControl Toggle) MakeDeviceToggleRow(
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        string iconName,
        string title,
        string detail,
        bool value,
        bool enabled,
        ElementTheme theme,
        Action<bool> onChanged)
    {
        var row = new Grid
        {
            ColumnSpacing = 12,
            Padding = new Thickness(14, 12, 8, 12),
            MinHeight = 58,
            Opacity = enabled ? 1.0 : 0.48
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var ic = new SkeinIcon { IconName = iconName, Width = 23, Height = 23, StrokeBrush = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center };
        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush });
        text.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = muted });

        var toggle = new MacToggleControl { VerticalAlignment = VerticalAlignment.Center };
        toggle.SetState(value, theme, isEnabled: enabled, animate: false);
        toggle.ToggledByUser += onChanged;

        Grid.SetColumn(ic, 0); Grid.SetColumn(text, 1); Grid.SetColumn(toggle, 2);
        row.Children.Add(ic); row.Children.Add(text); row.Children.Add(toggle);
        return (row, toggle);
    }

    private void BuildToolsSheet(Strings s, SkeinLinkColorSet palette, SolidColorBrush muted, Style? surfaceStyle)
    {
        SheetTitleText.Text = s.ToolsTitle;

        var searchGrid = new Grid { MinHeight = 41, Margin = new Thickness(0, 0, 0, 15) };
        var searchBg = new Border { CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1), Background = palette.SurfaceFillBrush, BorderBrush = palette.SurfaceStrokeBrush };
        var searchFocus = new Border { CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(2), BorderBrush = palette.SelectionInkBrush, Opacity = 0, IsHitTestVisible = false };
        var inner = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 0, 12, 0) };
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var sIcon = new SkeinIcon { IconName = "search", Width = 15, Height = 15, StrokeBrush = muted, VerticalAlignment = VerticalAlignment.Center };
        var sBox = new TextBox
        {
            Style = Application.Current.Resources["MacPlainTextBoxStyle"] as Style,
            Text = _toolQuery,
            PlaceholderText = s.ToolSearchPlaceholder,
            Foreground = palette.OnSurfaceBrush,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        sBox.GotFocus += (_, _) => MotionHelper.AnimateOpacity(searchFocus, 1.0, TimeSpan.FromMilliseconds(160));
        sBox.LostFocus += (_, _) => MotionHelper.AnimateOpacity(searchFocus, 0.0, TimeSpan.FromMilliseconds(160));
        sBox.TextChanged += (_, _) =>
        {
            _toolQuery = sBox.Text;
            while (SimpleSheetBody.Children.Count > 1) SimpleSheetBody.Children.RemoveAt(1);
            AppendToolGroups(s, palette, muted, surfaceStyle);
        };
        Grid.SetColumn(sIcon, 0); Grid.SetColumn(sBox, 1);
        inner.Children.Add(sIcon); inner.Children.Add(sBox);
        searchGrid.Children.Add(searchBg); searchGrid.Children.Add(searchFocus); searchGrid.Children.Add(inner);
        SimpleSheetBody.Children.Add(searchGrid);

        AppendToolGroups(s, palette, muted, surfaceStyle);
    }

    private void AppendToolGroups(Strings s, SkeinLinkColorSet palette, SolidColorBrush muted, Style? surfaceStyle)
    {
        bool Matches(string title, string detail)
        {
            if (string.IsNullOrWhiteSpace(_toolQuery)) return true;
            var q = _toolQuery.Trim();
            return title.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                   detail.Contains(q, StringComparison.CurrentCultureIgnoreCase);
        }

        void AddGroup(string title) => SimpleSheetBody.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 10,
            Foreground = muted,
            Margin = new Thickness(4, 15, 0, 6)
        });

        bool any = false;
        if (Matches(s.FocusTitle, s.FocusToolDetail))
        {
            any = true;
            AddGroup(s.ToolGroupConcentrate);
            SimpleSheetBody.Children.Add(MakeToolRow(palette, muted, surfaceStyle, "moon", s.FocusTitle,
                _host.FocusMode.IsActive ? s.FocusPausedSyncSummary : s.FocusToolDetail,
                () => OpenSheet(ActiveSheet.Focus)));
        }

        bool showDoc = Matches(s.ToolDocScanTitle, s.ToolDocScanDetail);
        bool showSend = Matches(s.SendFileTitle, s.SendFileDetail);
        bool showLink = Matches(s.SendLinkTitle, s.SendLinkDetail);
        bool showScan = Matches(s.RemoteScanToolTitle, s.RemoteScanToolDetail);
        bool showWifi = Matches(s.ToolWifiShareTitle, s.ToolWifiShareDetail);
        if (showDoc || showSend || showLink || showScan || showWifi)
        {
            any = true;
            AddGroup(s.ToolGroupTransfer);
            if (showDoc)
                SimpleSheetBody.Children.Add(MakeToolRow(palette, muted, surfaceStyle, "scan", s.ToolDocScanTitle, s.ToolDocScanDetail,
                    _host.CanScanDocument ? () => { CloseSheet(); _ = _host.StartDocumentScanAsync(); } : null));
            if (showSend)
                SimpleSheetBody.Children.Add(MakeToolRow(palette, muted, surfaceStyle, "send", s.SendFileTitle, s.SendFileDetail,
                    _host.IsPaired ? () => OpenSheet(ActiveSheet.SendFile) : null));
            if (showLink)
                SimpleSheetBody.Children.Add(MakeToolRow(palette, muted, surfaceStyle, "link", s.SendLinkTitle, s.SendLinkDetail,
                    _host.IsConnected ? () => OpenSheet(ActiveSheet.SendLink) : null));
            if (showScan)
                SimpleSheetBody.Children.Add(MakeToolRow(palette, muted, surfaceStyle, "barcode", s.RemoteScanToolTitle, s.RemoteScanToolDetail,
                    _host.CanRemoteScan ? () => { CloseSheet(); _ = _host.RequestRemoteScanAsync(); } : null));
            if (showWifi)
                SimpleSheetBody.Children.Add(MakeToolRow(palette, muted, surfaceStyle, "wifi", s.ToolWifiShareTitle, s.ToolWifiShareDetail, () => ShowWifi(s)));
        }

        bool showScreen = Matches(s.SecMirror, s.SecMirrorDetail + " Android PC");
        bool showMic = Matches(s.MicTitle, "VB-CABLE CABLE Output");
        if (showScreen || showMic)
        {
            any = true;
            AddGroup(s.ToolGroupMedia);
            if (showScreen)
                SimpleSheetBody.Children.Add(MakeToolRow(palette, muted, surfaceStyle, "screen", s.SecMirror,
                    s.Language == SkeinLink.Core.Settings.AppLanguage.Ru ? "Android → PC или PC → Android" : "Android → PC or PC → Android",
                    _host.IsConnected ? () => { CloseSheet(); _mirror.Open(); } : null));
            if (showMic) SimpleSheetBody.Children.Add(MakeMicrophoneRow(s, palette, muted, surfaceStyle));
        }

        if (!any)
        {
            SimpleSheetBody.Children.Add(new TextBlock { Text = s.ToolNoMatches, FontSize = 12, Foreground = muted, Margin = new Thickness(4, 16, 4, 8) });
            var resetBtn = new Button
            {
                Style = surfaceStyle,
                Content = new TextBlock { Text = s.ShowAllTools, FontSize = 12, Foreground = palette.OnSurfaceBrush },
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                MinHeight = 38,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            resetBtn.Click += (_, _) => { _toolQuery = string.Empty; _renderedSheetKey = string.Empty; Refresh(); };
            SimpleSheetBody.Children.Add(resetBtn);
        }
    }

    private void BuildMusicSheet(
        Strings s,
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        SolidColorBrush faint,
        SolidColorBrush divider,
        Style? surfaceStyle,
        Style? primaryStyle)
    {
        SheetTitleText.Text = s.SecMusic;
        if (_host.CurrentMusic is not { } music)
        {
            SimpleSheetBody.Children.Add(new TextBlock
            {
                Text = s.WaitingForMusic,
                FontSize = 13,
                Foreground = muted,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 80, 0, 80)
            });
            return;
        }

        var effTheme = RootGrid.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        var root = new StackPanel { Spacing = 18 };

        var head = new Grid { ColumnSpacing = 14, Height = 72 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _musicSheetArtFallback = new SkeinIcon { IconName = "music", Width = 24, Height = 24, StrokeBrush = palette.OnSurfaceBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _musicSheetArtBorder = new Border { Width = 60, Height = 60, CornerRadius = new CornerRadius(14), Background = palette.SurfaceFillBrush, Child = _musicSheetArtFallback };
        var titles = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        _musicSheetTitle = new TextBlock { Text = music.Title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
        _musicSheetArtist = new TextBlock { Text = string.IsNullOrWhiteSpace(music.Artist) ? music.AppName : music.Artist, FontSize = 12, Foreground = muted, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
        titles.Children.Add(_musicSheetTitle);
        titles.Children.Add(_musicSheetArtist);
        Grid.SetColumn(_musicSheetArtBorder, 0); Grid.SetColumn(titles, 1);
        head.Children.Add(_musicSheetArtBorder); head.Children.Add(titles);
        root.Children.Add(head);

        var now = DateTimeOffset.UtcNow;
        long elapsedMs = music.ElapsedMs(_host.MusicStateReceivedAt, now);
        if (music.DurationMs > 0)
        {
            var seekRow = new Grid { ColumnSpacing = 8, Height = 24 };
            seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            _musicSheetElapsed = new TextBlock { Text = FormatTrackTime(elapsedMs), FontSize = 10.5, FontFamily = new FontFamily("Consolas"), Foreground = muted, VerticalAlignment = VerticalAlignment.Center };
            _musicSheetDuration = new TextBlock { Text = FormatTrackTime(music.DurationMs), FontSize = 10.5, FontFamily = new FontFamily("Consolas"), Foreground = muted, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            _musicSheetSeekSlider = new MacSliderControl { VerticalAlignment = VerticalAlignment.Center };
            _musicSheetSeekSlider.SetRangeAndValue(0, music.DurationMs, Math.Clamp(elapsedMs, 0, music.DurationMs), music.CanSeekTo, effTheme);
            _musicSheetSeekSlider.ValuePreviewChanged += v =>
            {
                _isDraggingSeek = true;
                _seekPreviewMs = (long)Math.Round(v);
                if (_musicSheetElapsed is not null) _musicSheetElapsed.Text = FormatTrackTime(_seekPreviewMs);
            };
            _musicSheetSeekSlider.DragCompleted += v =>
            {
                _isDraggingSeek = false;
                long target = (long)Math.Round(v);
                _seekPreviewMs = target;
                _seekPreviewUntil = DateTimeOffset.UtcNow.AddSeconds(3);
                _ = _host.ControlAndroidMusicAsync("seek", positionMs: target);
            };
            Grid.SetColumn(_musicSheetElapsed, 0);
            Grid.SetColumn(_musicSheetSeekSlider, 1);
            Grid.SetColumn(_musicSheetDuration, 2);
            seekRow.Children.Add(_musicSheetElapsed);
            seekRow.Children.Add(_musicSheetSeekSlider);
            seekRow.Children.Add(_musicSheetDuration);
            root.Children.Add(seekRow);
        }
        else
        {
            root.Children.Add(new TextBlock { Text = s.LivePlayback, FontSize = 11, Foreground = muted, HorizontalAlignment = HorizontalAlignment.Center, Height = 24 });
        }

        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 15, HorizontalAlignment = HorizontalAlignment.Center, Height = 44 };
        if (music.CanDislike)
        {
            _musicSheetDislikeIcon = new SkeinIcon { IconName = music.IsDisliked ? "thumbs-down-fill" : "thumbs-down", Width = 15, Height = 15, StrokeBrush = music.IsDisliked ? palette.BrandInkBrush : palette.OnSurfaceBrush };
            _musicSheetDislikeBtn = new Button { Style = surfaceStyle, Content = _musicSheetDislikeIcon, Width = 32, Height = 32, CornerRadius = new CornerRadius(16) };
            _musicSheetDislikeBtn.Click += (_, _) => _ = _host.ControlAndroidMusicAsync("dislike");
            ToolTipService.SetToolTip(_musicSheetDislikeBtn, s.DislikeLabel);
            transport.Children.Add(_musicSheetDislikeBtn);
        }
        else
        {
            transport.Children.Add(new Border { Width = 32, Height = 32 });
        }

        _musicSheetPrevBtn = new Button { Style = surfaceStyle, Content = new SkeinIcon { IconName = "prev", Width = 15, Height = 15, StrokeBrush = palette.OnSurfaceBrush }, Width = 34, Height = 34, CornerRadius = new CornerRadius(17), IsEnabled = music.CanSkipPrevious };
        _musicSheetPrevBtn.Click += (_, _) => _ = _host.ControlAndroidMusicAsync("previous");
        transport.Children.Add(_musicSheetPrevBtn);

        _musicSheetPlayIcon = new SkeinIcon { IconName = music.IsPlaying ? "pause-fill" : "play-fill", Width = 18, Height = 18, StrokeBrush = palette.OnSurfaceBrush };
        _musicSheetPlayBtn = new Button { Style = surfaceStyle, Content = _musicSheetPlayIcon, Background = palette.SurfaceFillBrush, Width = 44, Height = 44, CornerRadius = new CornerRadius(22), IsEnabled = music.CanPlayPause };
        _musicSheetPlayBtn.Click += (_, _) =>
        {
            if (_host.CurrentMusic is { } m) _ = _host.ControlAndroidMusicAsync(m.IsPlaying ? "pause" : "play");
        };
        transport.Children.Add(_musicSheetPlayBtn);

        _musicSheetNextBtn = new Button { Style = surfaceStyle, Content = new SkeinIcon { IconName = "skip-next", Width = 15, Height = 15, StrokeBrush = palette.OnSurfaceBrush }, Width = 34, Height = 34, CornerRadius = new CornerRadius(17), IsEnabled = music.CanSkipNext };
        _musicSheetNextBtn.Click += (_, _) => _ = _host.ControlAndroidMusicAsync("next");
        transport.Children.Add(_musicSheetNextBtn);

        if (music.CanLike)
        {
            _musicSheetLikeIcon = new SkeinIcon { IconName = music.IsLiked ? "thumbs-up-fill" : "thumbs-up", Width = 15, Height = 15, StrokeBrush = music.IsLiked ? palette.BrandInkBrush : palette.OnSurfaceBrush };
            _musicSheetLikeBtn = new Button { Style = surfaceStyle, Content = _musicSheetLikeIcon, Width = 32, Height = 32, CornerRadius = new CornerRadius(16) };
            _musicSheetLikeBtn.Click += (_, _) => _ = _host.ControlAndroidMusicAsync("like");
            ToolTipService.SetToolTip(_musicSheetLikeBtn, s.LikeLabel);
            transport.Children.Add(_musicSheetLikeBtn);
        }
        else
        {
            transport.Children.Add(new Border { Width = 32, Height = 32 });
        }
        root.Children.Add(transport);

        root.Children.Add(new Rectangle { Height = 1, Fill = divider });
        if (music.CanSetVolume && music.VolumeMax > music.VolumeMin)
        {
            var volStack = new StackPanel { Spacing = 8 };
            volStack.Children.Add(new TextBlock { Text = s.AndroidVolume, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = muted });
            var volRow = new Grid { ColumnSpacing = 12 };
            volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            volRow.Children.Add(new SkeinIcon { IconName = "volume-low", Width = 15, Height = 15, StrokeBrush = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center });
            _musicSheetVolumeSlider = new MacSliderControl { VerticalAlignment = VerticalAlignment.Center };
            _musicSheetVolumeSlider.SetRangeAndValue(music.VolumeMin, music.VolumeMax, Math.Clamp(music.VolumeLevel, music.VolumeMin, music.VolumeMax), true, effTheme, stepFrequency: 1);
            _musicSheetVolumeSlider.ValuePreviewChanged += v =>
            {
                _isDraggingVolume = true;
                _volumePreviewLevel = (int)Math.Round(v);
            };
            _musicSheetVolumeSlider.DragCompleted += v =>
            {
                _isDraggingVolume = false;
                int target = (int)Math.Round(v);
                _volumePreviewLevel = target;
                _volumePreviewUntil = DateTimeOffset.UtcNow.AddSeconds(3);
                _ = _host.ControlAndroidMusicAsync("volume", volumeLevel: target);
            };
            Grid.SetColumn(_musicSheetVolumeSlider, 1);
            volRow.Children.Add(_musicSheetVolumeSlider);
            var volHigh = new SkeinIcon { IconName = "volume-high", Width = 15, Height = 15, StrokeBrush = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(volHigh, 2);
            volRow.Children.Add(volHigh);
            volStack.Children.Add(volRow);
            root.Children.Add(volStack);
        }
        else
        {
            root.Children.Add(new TextBlock { Text = s.VolumeUnavailable, FontSize = 11, Foreground = muted, HorizontalAlignment = HorizontalAlignment.Center });
        }

        var hideBtn = new Button
        {
            Style = surfaceStyle,
            Content = new TextBlock { Text = s.HideMusicControls, FontSize = 12, Foreground = palette.OnSurfaceBrush },
            Background = palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            MinHeight = 39,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        hideBtn.Click += (_, _) => { _host.DismissMusicWidget(); CloseSheet(); };
        root.Children.Add(hideBtn);

        SimpleSheetBody.Children.Add(root);
        UpdateMusicSheetArtwork(music.ArtworkJpeg, palette);
    }

    private void BuildRemoteScanResultSheet(
        Strings s,
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        Style? surfaceStyle,
        Style? primaryStyle)
    {
        SheetTitleText.Text = s.RemoteScanSheetTitle;
        if (_host.ActiveRemoteScanCard is not { } card) return;

        string iconName = card.Kind switch
        {
            "card_pan" => "creditcard",
            "wifi" => "wifi",
            "url" or "nfc_uri" => "link",
            "nfc_serial" or "nfc_text" => "find-phone",
            _ => "barcode"
        };
        string title = card.Kind switch
        {
            "card_pan" => s.RemoteScanCardPanTitle,
            "wifi" => s.RemoteScanWifiTitle,
            "url" or "nfc_uri" => s.RemoteScanLinkTitle,
            "nfc_serial" => s.RemoteScanNfcTitle,
            _ => s.RemoteScanCodeTitle
        };
        string subtitle = card.Kind == "card_pan" ? s.RemoteScanCardPanFormat : card.Format;

        var stack = new StackPanel { Spacing = 16 };
        stack.Children.Add(new SkeinIcon { IconName = iconName, Width = 34, Height = 34, StrokeBrush = palette.BrandInkBrush, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });

        var headStack = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        headStack.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush, HorizontalAlignment = HorizontalAlignment.Center });
        if (!string.IsNullOrEmpty(subtitle))
        {
            headStack.Children.Add(new TextBlock { Text = subtitle, FontSize = 11.5, Foreground = muted, HorizontalAlignment = HorizontalAlignment.Center });
        }
        stack.Children.Add(headStack);

        var valueBox = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromArgb(15, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B)),
            MaxHeight = 150,
            Child = new ScrollViewer
            {
                Content = new TextBlock
                {
                    Text = card.Kind == "card_pan" && !_showCardPan ? card.MaskedCardNumber : card.Value,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 13,
                    Foreground = palette.OnSurfaceBrush,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = card.Kind != "card_pan" || _showCardPan,
                    Margin = new Thickness(12)
                }
            }
        };
        stack.Children.Add(valueBox);

        if (card.Kind == "card_pan")
        {
            var togglePanBtn = new Button
            {
                Style = surfaceStyle,
                Content = new TextBlock { Text = _showCardPan ? s.HideCardNumber : s.ShowCardNumber, FontSize = 12, Foreground = palette.OnSurfaceBrush },
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                MinHeight = 38,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            togglePanBtn.Click += (_, _) => { _showCardPan = !_showCardPan; _renderedSheetKey = string.Empty; Refresh(); };
            stack.Children.Add(togglePanBtn);
        }

        var insertBtn = new Button
        {
            Style = primaryStyle,
            Content = new TextBlock { Text = s.InsertLabel, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.PrimaryActionLabelBrush },
            Background = palette.PrimaryActionFillBrush,
            CornerRadius = new CornerRadius(11),
            MinHeight = 41,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        insertBtn.Click += (_, _) => { CloseSheet(); _ = Task.Run(async () => { await Task.Delay(180); _host.InsertRemoteScanValue(); }); };
        stack.Children.Add(insertBtn);

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var copyBtn = new Button
        {
            Style = surfaceStyle,
            Content = new TextBlock { Text = s.Copy, FontSize = 12, Foreground = palette.OnSurfaceBrush },
            Background = palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            MinHeight = 39,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        copyBtn.Click += (_, _) => _host.CopyRemoteScanValue();
        Grid.SetColumn(copyBtn, 0);
        row.Children.Add(copyBtn);

        if (card.IsWebLink)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var openBtn = new Button
            {
                Style = surfaceStyle,
                Content = new TextBlock { Text = s.OpenLabel, FontSize = 12, Foreground = palette.OnSurfaceBrush },
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                MinHeight = 39,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            openBtn.Click += (_, _) => { _host.OpenRemoteScanLink(); CloseSheet(); };
            Grid.SetColumn(openBtn, 1);
            row.Children.Add(openBtn);
        }
        stack.Children.Add(row);
        SimpleSheetBody.Children.Add(stack);
    }

    private void EnsureMusicTickTimer()
    {
        if (_musicTickTimer is not null) return;
        _musicTickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _musicTickTimer.Tick += (_, _) =>
        {
            if (_activeSheet == ActiveSheet.Music && _host.CurrentMusic is { IsPlaying: true })
            {
                var eff = RootGrid.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
                var pal = SkeinLinkPalette.ForTheme(eff);
                var faint = new SolidColorBrush(Color.FromArgb(115, pal.OnSurface.R, pal.OnSurface.G, pal.OnSurface.B));
                UpdateMusicSheetInPlace(new Strings(_host.Settings.Language), pal, faint);
            }
        };
        _musicTickTimer.Start();
    }

    private void StopMusicTickTimer()
    {
        _musicTickTimer?.Stop();
        _musicTickTimer = null;
    }

    private void ScheduleCardPanAutoClose()
    {
        StopCardPanAutoClose();
        if (_host.ActiveRemoteScanCard?.Kind != "card_pan") return;
        _cardPanHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _cardPanHideTimer.Tick += (_, _) =>
        {
            StopCardPanAutoClose();
            if (_activeSheet == ActiveSheet.RemoteScanResult) CloseSheet();
        };
        _cardPanHideTimer.Start();
    }

    private void StopCardPanAutoClose()
    {
        _cardPanHideTimer?.Stop();
        _cardPanHideTimer = null;
    }

    private static string FormatTrackTime(long ms)
    {
        if (ms < 0) ms = 0;
        var ts = TimeSpan.FromMilliseconds(ms);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes}:{ts.Seconds:D2}";
    }

    private Button MakeMicrophoneRow(Strings s, SkeinLinkColorSet palette, SolidColorBrush muted, Style? style)
    {
        var detail = new TextBlock { FontSize = 10.5, Foreground = muted, TextWrapping = TextWrapping.Wrap };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var row = MakeToolRow(palette, muted, style, "mic", s.MicTitle, "", () =>
        {
            if (_host.Microphone.Active) _host.StopMicrophoneCheck();
            else if (_host.Microphone.State == MicState.Permission) _ = OpenMicPermissionsAsync();
            else _ = _host.StartMicrophoneAsync();
        }, detail);
        async Task OpenMicPermissionsAsync()
        {
            await _host.OpenAndroidAppSettingsAsync();
            _host.ClearMicrophonePermissionPrompt();
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(row, "MicButton");

        void Update()
        {
            var status = _host.Microphone;
            row.IsEnabled = status.Active || _host.CanCheckMicrophone;
            detail.Foreground = status.Active ? palette.BrandInkBrush : muted;
            detail.Text = s.MicHelp(status, _host.CanCheckMicrophone);
            if (!timer.IsEnabled) timer.Start();
        }

        timer.Tick += (_, _) => Update();
        row.Loaded += (_, _) => Update();
        row.Unloaded += (_, _) => timer.Stop();
        row.Click += (_, _) => Update();
        return row;
    }

    private static Button MakeToolRow(
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        Style? style,
        string iconName,
        string title,
        string detail,
        Action? onClick,
        TextBlock? liveDetail = null)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badge = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(10),
            Background = palette.SurfaceFillBrush,
            Child = new SkeinIcon { IconName = iconName, Width = 24, Height = 24, StrokeBrush = palette.OnSurfaceBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        var textStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush });
        textStack.Children.Add(liveDetail ?? new TextBlock { Text = detail, FontSize = 10.5, Foreground = muted, TextWrapping = TextWrapping.Wrap });
        var chev = new SkeinIcon { IconName = "next", Width = 11, Height = 11, StrokeBrush = muted, VerticalAlignment = VerticalAlignment.Center };

        Grid.SetColumn(badge, 0); Grid.SetColumn(textStack, 1); Grid.SetColumn(chev, 2);
        row.Children.Add(badge); row.Children.Add(textStack); row.Children.Add(chev);

        var btn = new Button
        {
            Style = style,
            Content = row,
            IsEnabled = onClick is not null,
            CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 9, 10, 9),
            MinHeight = 56
        };
        if (onClick is not null) btn.Click += (_, _) => onClick();
        return btn;
    }

    private static (Grid Row, MacToggleControl Toggle) MakeSyncToggleRow(
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        string iconName,
        string title,
        string detail,
        bool value,
        bool enabled,
        ElementTheme theme,
        Action<bool> onChanged)
    {
        var row = new Grid { ColumnSpacing = 11, Padding = new Thickness(14, 12, 8, 12), MinHeight = 58, Opacity = enabled ? 1.0 : 0.48 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var ic = new SkeinIcon { IconName = iconName, Width = 23, Height = 23, StrokeBrush = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center };
        var st = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        st.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush });
        st.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = muted, TextWrapping = TextWrapping.Wrap });

        var toggle = new MacToggleControl { VerticalAlignment = VerticalAlignment.Center };
        toggle.SetState(value, theme, isEnabled: enabled, animate: false);
        toggle.ToggledByUser += onChanged;

        Grid.SetColumn(ic, 0); Grid.SetColumn(st, 1); Grid.SetColumn(toggle, 2);
        row.Children.Add(ic); row.Children.Add(st); row.Children.Add(toggle);
        return (row, toggle);
    }

    private TextBlock AddSheetCard(SkeinLinkColorSet palette, string title, string body, SolidColorBrush muted, bool mono = false)
    {
        var bodyText = new TextBlock
        {
            Text = body,
            FontSize = mono ? 11 : 12,
            Foreground = muted,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = mono
        };
        if (mono) bodyText.FontFamily = new FontFamily("Consolas");
        SimpleSheetBody.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Background = palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush,
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush },
                    bodyText
                }
            }
        });
        return bodyText;
    }

    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr hWnd);

    private void OpenExternalUri(Uri uri)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void UpdateDialogOverlayVisuals(SkeinLink.Core.Updates.AppUpdateResult? notice, Strings s, SkeinLinkColorSet palette)
    {
        if (notice is null)
        {
            UpdateDialogOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        UpdateDialogScrim.Background = new SolidColorBrush(Color.FromArgb(164, palette.BackdropBottom.R, palette.BackdropBottom.G, palette.BackdropBottom.B));
        UpdateDialogCard.Background = new SolidColorBrush(palette.BackdropMiddle);
        UpdateDialogCard.BorderBrush = palette.GlassBorderBrush;
        UpdateDialogIcon.StrokeBrush = palette.BrandInkBrush;
        UpdateDialogTitle.Foreground = palette.OnSurfaceBrush;
        UpdateDialogMessage.Foreground = muted;
        UpdateDialogPrimaryBtn.Background = palette.PrimaryActionFillBrush;
        UpdateDialogPrimaryText.Foreground = palette.PrimaryActionLabelBrush;
        UpdateDialogSecondaryBtn.Background = palette.SurfaceFillBrush;
        UpdateDialogSecondaryBtn.BorderBrush = palette.SurfaceStrokeBrush;
        UpdateDialogSecondaryBtn.BorderThickness = new Thickness(1);
        UpdateDialogSecondaryText.Foreground = palette.OnSurfaceBrush;

        switch (notice.Status)
        {
            case SkeinLink.Core.Updates.AppUpdateStatus.Available when notice.Release is not null:
                UpdateDialogTitle.Text = s.UpdateAvailableTitle;
                UpdateDialogMessage.Text = s.UpdateAvailableMessage(notice.Release.Version);
                UpdateDialogPrimaryText.Text = s.UpdateGoToDownload;
                UpdateDialogSecondaryText.Text = s.UpdateMaybeLater;
                UpdateDialogSecondaryBtn.Visibility = Visibility.Visible;
                break;
            case SkeinLink.Core.Updates.AppUpdateStatus.UpToDate:
                UpdateDialogTitle.Text = s.UpdateUpToDateTitle;
                UpdateDialogMessage.Text = s.UpdateUpToDateMessage;
                UpdateDialogPrimaryText.Text = s.UpdateGotIt;
                UpdateDialogSecondaryBtn.Visibility = Visibility.Collapsed;
                break;
            case SkeinLink.Core.Updates.AppUpdateStatus.NoWindowsAsset when notice.Release is not null:
                UpdateDialogTitle.Text = s.UpdateNoWindowsAssetTitle;
                UpdateDialogMessage.Text = s.UpdateNoWindowsAssetMessage(notice.Release.Version);
                UpdateDialogPrimaryText.Text = s.UpdateGotIt;
                UpdateDialogSecondaryBtn.Visibility = Visibility.Collapsed;
                break;
            case SkeinLink.Core.Updates.AppUpdateStatus.RateLimited:
                UpdateDialogTitle.Text = s.UpdateUnavailableTitle;
                UpdateDialogMessage.Text = s.UpdateRateLimitedMessage;
                UpdateDialogPrimaryText.Text = s.ReleasesOnGitHub;
                UpdateDialogSecondaryText.Text = s.UpdateMaybeLater;
                UpdateDialogSecondaryBtn.Visibility = Visibility.Visible;
                break;
            case SkeinLink.Core.Updates.AppUpdateStatus.NoPublishedRelease:
                UpdateDialogTitle.Text = s.UpdateUpToDateTitle;
                UpdateDialogMessage.Text = s.UpdateNoPublishedReleaseMessage;
                UpdateDialogPrimaryText.Text = s.UpdateGotIt;
                UpdateDialogSecondaryBtn.Visibility = Visibility.Collapsed;
                break;
            default:
                UpdateDialogTitle.Text = s.UpdateUnavailableTitle;
                UpdateDialogMessage.Text = s.UpdateUnavailableMessage;
                UpdateDialogPrimaryText.Text = s.UpdateGotIt;
                UpdateDialogSecondaryBtn.Visibility = Visibility.Collapsed;
                break;
        }

        UpdateDialogOverlay.Visibility = Visibility.Visible;
    }

    private void UpdateDialogScrim_Tapped(object sender, TappedRoutedEventArgs e) => _updates?.DismissNotice();

    private void UpdateDialogPrimary_Click(object sender, RoutedEventArgs e)
    {
        var notice = _updates?.Notice;
        if (notice?.Status == SkeinLink.Core.Updates.AppUpdateStatus.Available && notice.Release is not null)
        {
            OpenExternalUri(notice.Release.PreferredUrl);
        }
        else if (notice?.Status == SkeinLink.Core.Updates.AppUpdateStatus.RateLimited)
        {
            OpenExternalUri(SkeinLink.Core.Updates.GitHubReleases.ReleasesPageUrl);
        }
        _updates?.DismissNotice();
    }

    private void UpdateDialogSecondary_Click(object sender, RoutedEventArgs e) => _updates?.DismissNotice();
}

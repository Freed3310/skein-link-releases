using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.Core.Control;
using SkeinLink.Core.Files;
using SkeinLink.Transports;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace SkeinLink.App.UI.Views;

public sealed partial class HomeView : UserControl
{
    private byte[]? _lastArtworkBytes;
    private Storyboard? _docScanSweepSb;
    private bool _docScanSweeping;

    public event Action? DeviceRequested;
    public event Action? ReconnectRequested;
    public event Action? UpdateBannerClicked;
    private bool _hotspotDismissed;
    public event Action? HotspotRequested;
    public event Action? HotspotDismissed;

    private void Hotspot_Click(object sender, RoutedEventArgs e) => HotspotRequested?.Invoke();

    private void DismissHotspot_Click(object sender, RoutedEventArgs e)
    {
        _hotspotDismissed = true;
        HotspotHint.Visibility = Visibility.Collapsed;
        HotspotDismissed?.Invoke();
    }

    public event Action? ToolsRequested;
    public event Action? SyncRequested;
    public event Action? FocusToggleRequested;
    public event Action? FocusDurationRequested;
    public event Action? MusicSheetRequested;
    public event Action<string>? MusicActionRequested;
    public event Action? MusicDismissRequested;
    public event Action? CancelRemoteScanRequested;
    public event Action? SendFileRequested;
    public event Action? DocumentScanRequested;
    public event Action? CancelDocumentScanRequested;
    public event Action? DismissDocumentScanRequested;
    public event Action<string>? OpenScannedPdfRequested;
    public event Action<string>? RevealScannedPdfRequested;

    public HomeView()
    {
        InitializeComponent();
    }

    public void PlayEntrance() => MotionHelper.AttachPageEntrance(ContentStack);

    public void Update(SkeinLinkHost host, Strings s, ElementTheme theme)
    {
        var palette = SkeinLinkPalette.ForTheme(theme);
        bool connected = host.IsConnected;
        bool connecting = host.IsConnectingSecondary;
        bool focusActive = host.FocusMode.IsActive;
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var faint = new SolidColorBrush(Color.FromArgb(120, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var divider = new SolidColorBrush(Color.FromArgb(30, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));

        PhoneBadge.Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
            GradientStops =
            {
                new GradientStop { Color = Color.FromArgb(34, 0x5E, 0xEA, 0xD4), Offset = 0 },
                new GradientStop { Color = Color.FromArgb(34, 0x81, 0x8C, 0xF8), Offset = 1 },
            }
        };
        PhoneIcon.SetInk(palette.OnSurfaceBrush, theme);
        DeviceNameText.Text = host.AndroidDeviceName;
        DeviceNameText.Foreground = palette.OnSurfaceBrush;
        DeviceChevron.StrokeBrush = faint;

        StatusDot.Fill = connected
            ? new SolidColorBrush(Color.FromArgb(255, 0x5E, 0xEA, 0xD4))
            : connecting
                ? new SolidColorBrush(Color.FromArgb(200, 0x81, 0x8C, 0xF8))
                : faint;
        StatusText.Text = connected
            ? s.ConnectedWithChannel(host.ActiveTransportDisplayName)
            : connecting
                ? s.ConnectingStatus
                : s.Disconnected;
        StatusText.Foreground = muted;

        var hotspot = host.Hotspot;
        bool visible = HotspotCoordinator.ShowHint(host.ActiveTransportId, hotspot, host.LanConnected, _hotspotDismissed);
        bool entering = visible && HotspotHint.Visibility != Visibility.Visible;
        HotspotHint.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            HotspotHint.Background = new SolidColorBrush(Color.FromArgb(20, palette.BrandInk.R, palette.BrandInk.G, palette.BrandInk.B));
            HotspotHint.BorderBrush = new SolidColorBrush(Color.FromArgb(66, palette.BrandInk.R, palette.BrandInk.G, palette.BrandInk.B));
            HotspotIcon.StrokeBrush = HotspotAction.Foreground = palette.BrandInkBrush;
            HotspotTitle.Text = s.NoSharedWifi;
            HotspotTitle.Foreground = palette.OnSurfaceBrush;
            HotspotDetail.Text = s.HotspotHintText(hotspot);
            HotspotDetail.Foreground = HotspotDismissIcon.StrokeBrush = muted;
            HotspotProgress.IsActive = hotspot == HotspotState.Requesting;
            HotspotProgress.Visibility = HotspotProgress.IsActive ? Visibility.Visible : Visibility.Collapsed;
            HotspotAction.Visibility = HotspotProgress.IsActive ? Visibility.Collapsed : Visibility.Visible;
            HotspotAction.Content = s.HotspotActionTitle(hotspot);
            ToolTipService.SetToolTip(HotspotDismiss, s.HideHotspot);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(HotspotDismiss, s.HideHotspot);
            if (entering) MotionHelper.AttachPageEntrance(HotspotHint);
        }

        if (connected && host.PeerBatteryLevel.HasValue)
        {
            BatteryGroup.Visibility = Visibility.Visible;
            InfoButton.Visibility = Visibility.Collapsed;
            BatteryIcon.IconName = host.PeerIsCharging == true ? "battery-charging" : "battery";
            BatteryIcon.StrokeBrush = muted;
            BatteryText.Text = $"{host.PeerBatteryLevel.Value}%";
            BatteryText.Foreground = muted;
        }
        else if (!connected)
        {
            BatteryGroup.Visibility = Visibility.Collapsed;
            InfoButton.Visibility = Visibility.Visible;
            InfoIcon.StrokeBrush = palette.OnSurfaceBrush;
            ToolTipService.SetToolTip(InfoButton, s.WhyNoConnection);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(InfoButton, s.WhyNoConnection);
        }
        else
        {
            BatteryGroup.Visibility = Visibility.Collapsed;
            InfoButton.Visibility = Visibility.Collapsed;
        }

        foreach (var btn in new[] { SendTileButton, ScanTileButton, AllToolsButton, SyncRowButton })
        {
            btn.Background = palette.SurfaceFillBrush;
            btn.BorderBrush = palette.SurfaceStrokeBrush;
        }

        if (focusActive)
        {
            FocusSurface.Background = new SolidColorBrush(Color.FromArgb(24, palette.BrandInk.R, palette.BrandInk.G, palette.BrandInk.B));
            FocusSurface.BorderBrush = palette.BrandInkBrush;
            FocusTimerText.Visibility = host.FocusMode.ExpiresAtUtc.HasValue ? Visibility.Visible : Visibility.Collapsed;
            FocusTimerText.Text = host.FocusMode.RemainingText;
            FocusTimerText.Foreground = palette.OnSurfaceBrush;
            FocusSubtitleText.Visibility = Visibility.Visible;
            FocusSubtitleText.Text = s.FocusClickToOff;
            FocusSubtitleText.Foreground = muted;
        }
        else
        {
            FocusSurface.Background = palette.SurfaceFillBrush;
            FocusSurface.BorderBrush = palette.SurfaceStrokeBrush;
            FocusTimerText.Visibility = Visibility.Collapsed;
            FocusSubtitleText.Visibility = Visibility.Collapsed;
        }

        SendTileIcon.StrokeBrush = palette.OnSurfaceBrush;
        SendTileArrow.StrokeBrush = faint;
        SendTileTitle.Text = s.SendFileTitle;
        SendTileTitle.Foreground = palette.OnSurfaceBrush;
        SendTileDetail.Text = s.SendFileDetail;
        SendTileDetail.Foreground = muted;

        SendTileButton.IsEnabled = host.IsPaired;
        ScanTileButton.IsEnabled = host.CanScanDocument;
        ScanTileIcon.StrokeBrush = palette.OnSurfaceBrush;
        ScanTileArrow.StrokeBrush = faint;
        ScanTileTitle.Text = s.ScanTitle;
        ScanTileTitle.Foreground = palette.OnSurfaceBrush;
        ScanTileDetail.Text = s.ScanDetail;
        ScanTileDetail.Foreground = muted;

        ToolsHeader.Text = s.ToolsTitle;
        ToolsHeader.Foreground = faint;
        ToolsHint.Text = s.AlwaysAtHand;
        ToolsHint.Foreground = faint;

        FocusIcon.StrokeBrush = focusActive ? palette.BrandInkBrush : palette.OnSurfaceBrush;
        FocusTitle.Text = s.FocusTitle;
        FocusTitle.Foreground = palette.OnSurfaceBrush;
        FocusDivider.Fill = divider;
        FocusChevron.StrokeBrush = muted;

        AllToolsIcon.StrokeBrush = palette.OnSurfaceBrush;
        AllToolsTitle.Text = s.AllTools;
        AllToolsTitle.Foreground = palette.OnSurfaceBrush;

        SyncIcon.IconName = focusActive ? "pause" : "sync";
        SyncIcon.StrokeBrush = palette.OnSurfaceBrush;
        SyncTitle.Text = s.SyncTitle;
        SyncTitle.Foreground = palette.OnSurfaceBrush;

        if (!connected)
        {
            SyncDetail.Text = s.SyncDetailOffline;
        }
        else if (focusActive)
        {
            SyncDetail.Text = s.FocusPausedSyncSummary;
        }
        else
        {
            int count = (host.Settings.ClipboardSyncEnabled ? 1 : 0) +
                        (host.Settings.NotificationsEnabled ? 1 : 0) +
                        (host.Settings.OneTimeCodeEnabled ? 1 : 0);
            SyncDetail.Text = count switch
            {
                0 => s.SyncDetailOff,
                3 => s.SyncDetailOnline,
                _ => s.SyncCountEnabled(count)
            };
        }
        SyncDetail.Foreground = muted;
        SyncChevron.StrokeBrush = faint;

        var docPhase = host.DocumentScan.Phase;
        if (docPhase != DocumentScanPhase.Idle)
        {
            DocScanCard.Visibility = Visibility.Visible;
            DocScanCard.Background = palette.SurfaceFillBrush;
            DocScanCard.BorderBrush = palette.SurfaceStrokeBrush;
            DocScanCloseIcon.StrokeBrush = palette.OnSurfaceBrush;
            DocScanIcon.IconName = docPhase == DocumentScanPhase.Ready ? "file" : "scan";
            DocScanIcon.StrokeBrush = docPhase == DocumentScanPhase.Failed ? palette.DangerInkBrush : palette.OnSurfaceBrush;
            DocScanTitle.Foreground = palette.OnSurfaceBrush;
            DocScanSubtitle.Foreground = muted;
            DocScanHint.Foreground = docPhase == DocumentScanPhase.Failed ? palette.DangerInkBrush : muted;
            DocScanProgressTrack.Background = new SolidColorBrush(Color.FromArgb(28, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
            DocScanProgressFill.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.5),
                EndPoint = new Windows.Foundation.Point(1, 0.5),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(255, 0x5E, 0xEA, 0xD4), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(255, 0x81, 0x8C, 0xF8), Offset = 1 }
                }
            };

            switch (docPhase)
            {
                case DocumentScanPhase.Waiting:
                    DocScanTitle.Text = s.DocScanWaiting;
                    DocScanSubtitle.Text = s.DocScanTtl;
                    DocScanHint.Text = s.DocScanWaitingHint;
                    DocScanHint.Visibility = Visibility.Visible;
                    DocScanProgressTrack.Visibility = Visibility.Visible;
                    DocScanProgressFill.Width = 120;
                    StartDocScanSweep();
                    DocScanReadyActions.Visibility = Visibility.Collapsed;
                    break;
                case DocumentScanPhase.Receiving:
                    StopDocScanSweep();
                    DocScanTitle.Text = s.DocScanReceiving;
                    DocScanSubtitle.Text = $"{(int)(Math.Clamp(host.DocumentScan.Progress, 0, 1) * 100)}%";
                    DocScanHint.Visibility = Visibility.Collapsed;
                    DocScanProgressTrack.Visibility = Visibility.Visible;
                    DocScanProgressFill.Width = Math.Max(10, Math.Clamp(host.DocumentScan.Progress, 0, 1) * 440);
                    DocScanReadyActions.Visibility = Visibility.Collapsed;
                    break;
                case DocumentScanPhase.Ready:
                    StopDocScanSweep();
                    DocScanTitle.Text = s.DocScanReady;
                    DocScanSubtitle.Text = host.DocumentScan.FilePath is { } fp ? Path.GetFileName(fp) : "";
                    DocScanHint.Visibility = Visibility.Collapsed;
                    DocScanProgressTrack.Visibility = Visibility.Collapsed;
                    DocScanOpenPdfText.Text = s.OpenPdfButton;
                    DocScanOpenPdfBtn.Background = palette.PrimaryActionFillBrush;
                    DocScanOpenPdfText.Foreground = palette.PrimaryActionLabelBrush;
                    DocScanRevealText.Text = s.ShowInExplorerButton;
                    DocScanRevealBtn.Background = palette.SurfaceFillBrush;
                    DocScanRevealText.Foreground = palette.OnSurfaceBrush;
                    DocScanReadyActions.Visibility = Visibility.Visible;
                    break;
                case DocumentScanPhase.Failed:
                    StopDocScanSweep();
                    DocScanTitle.Text = s.DocScanFailed;
                    DocScanSubtitle.Text = "";
                    DocScanHint.Text = s.FormatDocScanError(host.DocumentScan.Error);
                    DocScanHint.Visibility = Visibility.Visible;
                    DocScanProgressTrack.Visibility = Visibility.Collapsed;
                    DocScanReadyActions.Visibility = Visibility.Collapsed;
                    break;
            }
        }
        else
        {
            StopDocScanSweep();
            DocScanCard.Visibility = Visibility.Collapsed;
        }

        if (host.IsRemoteScanPending)
        {
            RemoteScanCard.Visibility = Visibility.Visible;
            RemoteScanCard.Background = palette.SurfaceFillBrush;
            RemoteScanCard.BorderBrush = palette.SurfaceStrokeBrush;
            RemoteScanIcon.StrokeBrush = palette.OnSurfaceBrush;
            RemoteScanTitle.Text = s.RemoteScanWaitingTitle;
            RemoteScanTitle.Foreground = palette.OnSurfaceBrush;
            RemoteScanDetail.Text = s.RemoteScanWaitingDetail;
            RemoteScanDetail.Foreground = muted;
            RemoteScanHint.Text = s.RemoteScanWaitingHint;
            RemoteScanHint.Foreground = muted;
            RemoteScanCancelIcon.StrokeBrush = palette.OnSurfaceBrush;
        }
        else
        {
            RemoteScanCard.Visibility = Visibility.Collapsed;
        }

        if (host.ShouldShowMusicWidget && host.CurrentMusic is { } music)
        {
            MusicCard.Visibility = Visibility.Visible;
            if (_lastArtworkBytes is null || music.ArtworkJpeg.Length == 0)
            {
                MusicArtBox.Background = palette.SurfaceFillBrush;
            }
            MusicArtFallback.StrokeBrush = palette.OnSurfaceBrush;
            MusicTitleText.Text = music.Title;
            MusicTitleText.Foreground = palette.OnSurfaceBrush;
            MusicArtistText.Text = string.IsNullOrWhiteSpace(music.Artist) ? music.AppName : music.Artist;
            MusicArtistText.Foreground = muted;

            MusicPrevBtn.IsEnabled = music.CanSkipPrevious;
            MusicPrevIcon.StrokeBrush = music.CanSkipPrevious ? palette.OnSurfaceBrush : faint;
            MusicPlayBtn.IsEnabled = music.CanPlayPause;
            MusicPlayIcon.IconName = music.IsPlaying ? "pause-fill" : "play-fill";
            MusicPlayIcon.StrokeBrush = music.CanPlayPause ? palette.OnSurfaceBrush : faint;
            MusicNextBtn.IsEnabled = music.CanSkipNext;
            MusicNextIcon.StrokeBrush = music.CanSkipNext ? palette.OnSurfaceBrush : faint;
            MusicSlidersIcon.StrokeBrush = palette.OnSurfaceBrush;
            MusicDismissIcon.StrokeBrush = muted;

            ToolTipService.SetToolTip(MusicPrevBtn, s.PreviousTrack);
            ToolTipService.SetToolTip(MusicPlayBtn, music.IsPlaying ? s.PauseLabel : s.PlayLabel);
            ToolTipService.SetToolTip(MusicNextBtn, s.NextTrack);
            ToolTipService.SetToolTip(MusicSlidersBtn, s.PlaybackControlsHelp);
            ToolTipService.SetToolTip(MusicDismissBtn, s.HideMusicControls);

            UpdateArtwork(music.ArtworkJpeg, palette);
        }
        else
        {
            MusicCard.Visibility = Visibility.Collapsed;
        }
    }

    private void StartDocScanSweep()
    {
        if (_docScanSweeping) return;
        bool animationsEnabled = true;
        try { animationsEnabled = new UISettings().AnimationsEnabled; } catch { }
        if (!animationsEnabled)
        {
            StopDocScanSweep();
            return;
        }

        var transform = DocScanProgressFill.RenderTransform as TranslateTransform ?? new TranslateTransform();
        DocScanProgressFill.RenderTransform = transform;

        var sweep = new DoubleAnimation
        {
            From = 0,
            To = Math.Max(120, DocScanProgressTrack.ActualWidth > 160 ? DocScanProgressTrack.ActualWidth - 120 : 320),
            Duration = TimeSpan.FromMilliseconds(1200),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(sweep, transform);
        Storyboard.SetTargetProperty(sweep, "X");

        _docScanSweepSb = new Storyboard();
        _docScanSweepSb.Children.Add(sweep);
        _docScanSweepSb.Begin();
        _docScanSweeping = true;
    }

    private void StopDocScanSweep()
    {
        if (_docScanSweepSb is not null)
        {
            _docScanSweepSb.Stop();
            _docScanSweepSb = null;
        }
        if (DocScanProgressFill.RenderTransform is TranslateTransform t) t.X = 0;
        _docScanSweeping = false;
    }

    private async void UpdateArtwork(byte[] artwork, SkeinLinkColorSet palette)
    {
        if (artwork.Length == 0)
        {
            _lastArtworkBytes = null;
            MusicArtBox.Background = palette.SurfaceFillBrush;
            MusicArtFallback.Visibility = Visibility.Visible;
            return;
        }
        if (_lastArtworkBytes is not null && _lastArtworkBytes.AsSpan().SequenceEqual(artwork))
        {
            return;
        }
        _lastArtworkBytes = artwork.ToArray();
        try
        {
            var bmp = new BitmapImage { DecodePixelWidth = 68, DecodePixelHeight = 68 };
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(_lastArtworkBytes.AsBuffer());
            stream.Seek(0);
            await bmp.SetSourceAsync(stream);
            MusicArtBox.Background = new ImageBrush { ImageSource = bmp, Stretch = Stretch.UniformToFill };
            MusicArtFallback.Visibility = Visibility.Collapsed;
        }
        catch
        {
            MusicArtBox.Background = palette.SurfaceFillBrush;
            MusicArtFallback.Visibility = Visibility.Visible;
        }
    }

    private void InfoButton_Click(object sender, RoutedEventArgs e) => ReconnectRequested?.Invoke();
    private void DeviceCard_Click(object sender, RoutedEventArgs e) => DeviceRequested?.Invoke();
    private void SendTile_Click(object sender, RoutedEventArgs e) => SendFileRequested?.Invoke();
    private void ScanTile_Click(object sender, RoutedEventArgs e) => DocumentScanRequested?.Invoke();
    private void DocScanDismiss_Click(object sender, RoutedEventArgs e)
    {
        if (DocScanProgressTrack.Visibility == Visibility.Visible) CancelDocumentScanRequested?.Invoke();
        else DismissDocumentScanRequested?.Invoke();
    }
    private void DocScanOpenPdf_Click(object sender, RoutedEventArgs e) => OpenScannedPdfRequested?.Invoke(string.Empty);
    private void DocScanReveal_Click(object sender, RoutedEventArgs e) => RevealScannedPdfRequested?.Invoke(string.Empty);
    private void FocusToggle_Click(object sender, RoutedEventArgs e) => FocusToggleRequested?.Invoke();
    private void FocusDuration_Click(object sender, RoutedEventArgs e) => FocusDurationRequested?.Invoke();
    private void Tools_Click(object sender, RoutedEventArgs e) => ToolsRequested?.Invoke();
    private void Sync_Click(object sender, RoutedEventArgs e) => SyncRequested?.Invoke();
    private void CancelRemoteScan_Click(object sender, RoutedEventArgs e) => CancelRemoteScanRequested?.Invoke();
    private void MusicOpen_Click(object sender, RoutedEventArgs e) => MusicSheetRequested?.Invoke();
    private void MusicPrev_Click(object sender, RoutedEventArgs e) => MusicActionRequested?.Invoke("previous");
    private void MusicPlayPause_Click(object sender, RoutedEventArgs e) => MusicActionRequested?.Invoke("play_pause");
    private void MusicNext_Click(object sender, RoutedEventArgs e) => MusicActionRequested?.Invoke("next");
    private void MusicDismiss_Click(object sender, RoutedEventArgs e) => MusicDismissRequested?.Invoke();

    public void UpdateBanner(SkeinLink.Core.Updates.AppRelease? release, Strings s, ElementTheme theme)
    {
        if (release is null)
        {
            UpdateBannerBtn.Visibility = Visibility.Collapsed;
            return;
        }
        var palette = SkeinLinkPalette.ForTheme(theme);
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var faint = new SolidColorBrush(Color.FromArgb(115, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        UpdateBannerBtn.Background = palette.SurfaceFillBrush;
        UpdateBannerBtn.BorderBrush = palette.SurfaceStrokeBrush;
        UpdateBannerBtn.BorderThickness = new Thickness(1);
        UpdateBannerIcon.StrokeBrush = palette.BrandInkBrush;
        UpdateBannerTitle.Text = s.UpdateAvailableTitle;
        UpdateBannerTitle.Foreground = palette.OnSurfaceBrush;
        UpdateBannerDetail.Text = s.UpdateAvailableMessage(release.Version);
        UpdateBannerDetail.Foreground = muted;
        UpdateBannerChevron.StrokeBrush = faint;
        bool entering = UpdateBannerBtn.Visibility != Visibility.Visible;
        UpdateBannerBtn.Visibility = Visibility.Visible;
        if (entering) MotionHelper.AttachPageEntrance(UpdateBannerBtn);
    }

    private void UpdateBanner_Click(object sender, RoutedEventArgs e) => UpdateBannerClicked?.Invoke();
}

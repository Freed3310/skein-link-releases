using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.Core.Clipboard;
using SkeinLink.Core.Settings;
using SkeinLink.Core.StartPanel;
using SkeinLink.Transports;
using WinRT.Interop;
using InputNative = SkeinLink.Platform.Windows.Control.Win32InputNative;
using static SkeinLink.App.UI.StartPanel.StartPanelNative;

namespace SkeinLink.App.UI.StartPanel;

internal interface IStartPanelActions
{
    void OpenCall();
    void OpenPhotos();
    void OpenSendFiles();
    void OpenMirror();
    void OpenClipboard();
    Task ToggleFindAndroidAsync();
    Task<bool> CopyRecentClipboardEntryAsync(ClipboardHistoryEntry entry);
    void OpenTransferDetail(string transferId);
    void OpenHome();
    void OpenStartMenuSettings();
}

public sealed partial class StartPanelWindow : Window
{
    private const double OpenAnimDurationMs = 192.0;
    private const double OpenAnimPower = 2.7;
    private const double CloseAnimDurationMs = 192.0;
    private const double CloseAnimPhaseAdvanceMs = 16.0;
    private const double CloseAnimPower = 3.1;
    private const double ColdRevealDurationMs = 110.0;

    private static readonly UIntPtr SubclassId = new(2603);

    private enum MotionKind { SlideUp, SlideDown, ColdReveal }

    private sealed record MotionJob(
        int Generation,
        MotionKind Kind,
        long StartTicks,
        double DurationMs,
        double PhaseAdvanceMs,
        int StartY,
        string Reason,
        int TurnDistance);

    private sealed class InteractiveRowVisual
    {
        public required Button Button { get; init; }
        public required Grid OuterWrapper { get; init; }
        public SkeinIcon? Icon { get; init; }
        public AndroidDeviceIcon? DeviceIcon { get; init; }
        public StartPanelRecentGlyph? RecentGlyph { get; init; }
        public TextBlock? PrimaryText { get; init; }
        public TextBlock? SecondaryText { get; init; }
        public TextBlock? TrailingText { get; init; }
        public string? DisabledReason { get; set; }
        public bool IsEnabledRow { get; set; } = true;
        public bool IsHovered { get; set; }
        public bool IsPressed { get; set; }
        public bool IsActiveHighlight { get; set; }
        public bool UseNeutralActiveFill { get; init; }
        public bool IsActionRow { get; init; }
    }

    private readonly SkeinLinkHost _host;
    private readonly IStartPanelActions _actions;
    private readonly bool _isWin10Style;
    private readonly IntPtr _hwnd;
    private readonly SubclassProc _subclassProc;

    private readonly object _motionLock = new();
    private readonly DispatcherQueue _queue;
    private readonly Thread _motionThread;
    private bool _motionStop;
    private bool _tickQueued;
    private MotionJob? _activeJob;
    private int _motionGeneration;
    private readonly TranslateTransform _slide = new();
    private double _scale = 1.0;
    private bool _clipped;
    private bool _shadowSuppressed;
    private int _currentY;
    private bool _isVisibleTarget;
    private double _lastHeightDip = 720;

    private RECT _targetRect;
    private RECT _workArea;
    private PlacementSide _side = PlacementSide.Right;

    private StartPanelAcrylicBackdrop? _acrylicBackdrop;
    private bool _acrylicActive;
    private ElementTheme _appliedEffectiveTheme = ElementTheme.Default;
    private StartPanelThemeTokens _tokens;
    private bool _isMoreMenuOpen;
    private bool _findInFlight;
    private int _peerGeneration;
    private bool _navDispatching;
    private string? _lastPeerId;
    private bool _lastConnected;
    private StartPanelLayoutState? _lastLayout;

    private readonly Dictionary<StartPanelActionKind, InteractiveRowVisual> _actionRows = new();
    private readonly List<InteractiveRowVisual> _staticRows = [];
    private readonly List<(StartPanelRecentItem Item, InteractiveRowVisual Visual)> _recentRows = [];
    private InteractiveRowVisual? _brandRowVisual;
    private InteractiveRowVisual? _moreRowVisual;
    private InteractiveRowVisual? _settingsRowVisual;
    private readonly DispatcherQueueTimer _noticeTimer;
    private bool _disposed;

    public IntPtr Hwnd => _hwnd;

    internal StartPanelWindow(SkeinLinkHost host, IStartPanelActions actions, bool isWin10Style)
    {
        _host = host;
        _actions = actions;
        _isWin10Style = isWin10Style;

        InitializeComponent();
        RootGrid.RenderTransform = _slide;
        RootGrid.RequestedTheme = ThemeManager.ToElementTheme(host.Settings.Theme);
        RootGrid.SizeChanged += (_, e) => ApplyHeightDensity(e.NewSize.Height);

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png");
        if (File.Exists(iconPath))
        {
            BrandAppIcon.Source = new BitmapImage(new Uri(iconPath));
        }

        _appliedEffectiveTheme = ResolveEffectiveTheme(host.Settings.Theme);
        _tokens = StartPanelTheme.Resolve(_appliedEffectiveTheme, _isWin10Style);

        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }
        appWindow.IsShownInSwitchers = false;

        int style = GetWindowLong(_hwnd, GWL_STYLE);
        SetWindowLong(_hwnd, GWL_STYLE, style & ~(WS_CAPTION | WS_THICKFRAME));

        int ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
        ex = (ex & ~(WS_EX_WINDOWEDGE | WS_EX_APPWINDOW)) | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE;
        SetWindowLong(_hwnd, GWL_EXSTYLE, ex);

        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);

        int border = DWMWA_COLOR_NONE;
        DwmSetWindowAttribute(_hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
        int cornerPolicy = _isWin10Style ? DWMWCP_DONOTROUND : DWMWCP_ROUND;
        DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPolicy, sizeof(int));
        int disableTransitions = 1;
        DwmSetWindowAttribute(_hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref disableTransitions, sizeof(int));

        ConfigureBackdrop();

        _queue = DispatcherQueue;
        _noticeTimer = _queue.CreateTimer();
        _noticeTimer.IsRepeating = false;
        _noticeTimer.Interval = TimeSpan.FromMilliseconds(2600);
        _noticeTimer.Tick += (_, _) => NoticeBanner.Visibility = Visibility.Collapsed;

        BuildStaticRows();
        ApplyThemeTokens();
        UpdateFromHost(host);

        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (_disposed) return;
            var next = ResolveEffectiveTheme(_host.Settings.Theme);
            if (next != _appliedEffectiveTheme)
            {
                _appliedEffectiveTheme = next;
                _tokens = StartPanelTheme.Resolve(next, _isWin10Style);
                ApplyThemeTokens();
            }
        };

        _subclassProc = WindowSubclassProc;
        SetWindowSubclass(_hwnd, _subclassProc, SubclassId, UIntPtr.Zero);

        SetWindowPos(_hwnd, HWND_TOPMOST, -32000, -32000, 560, 1452, SWP_NOACTIVATE | SWP_HIDEWINDOW);

        _motionThread = new Thread(MotionLoop)
        {
            Name = "SkeinLink.StartPanelMotion",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        _motionThread.Start();
    }

    private ElementTheme ResolveEffectiveTheme(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => ElementTheme.Light,
        AppThemeMode.Dark => ElementTheme.Dark,
        _ => RootGrid.ActualTheme == ElementTheme.Dark ? ElementTheme.Dark : ElementTheme.Light
    };

    private void ConfigureBackdrop()
    {
        _acrylicActive = false;
        try
        {
            if (DesktopAcrylicController.IsSupported())
            {
                _acrylicBackdrop = new StartPanelAcrylicBackdrop(_tokens);
                SystemBackdrop = _acrylicBackdrop;
                _acrylicActive = true;
            }
            else
            {
                SystemBackdrop = null;
            }
        }
        catch
        {
            SystemBackdrop = null;
            _acrylicActive = false;
        }
    }

    private void BuildStaticRows()
    {
        ActionsPanel.Children.Clear();
        _actionRows.Clear();
        _staticRows.Clear();

        var specs = new (StartPanelActionKind Kind, string AutoId, string IconName, double IconSize, bool UseDeviceIcon)[]
        {
            (StartPanelActionKind.Call, "StartPanel_Action_Call", "call", 18, false),
            (StartPanelActionKind.Photos, "StartPanel_Action_Photos", "photo", 18, false),
            (StartPanelActionKind.SendFiles, "StartPanel_Action_SendFiles", "send", 18, false),
            (StartPanelActionKind.Mirror, "StartPanel_Action_Mirror", string.Empty, 18, true),
            (StartPanelActionKind.Clipboard, "StartPanel_Action_Clipboard", "clipboard", 18, false),
            (StartPanelActionKind.FindAndroid, "StartPanel_Action_FindAndroid", "find-android", 20, false)
        };

        var rowStyle = (Style)Application.Current.Resources["StartPanelRowButtonStyle"];

        foreach (var (kind, autoId, iconName, iconSize, useDeviceIcon) in specs)
        {
            SkeinIcon? icon = null;
            AndroidDeviceIcon? deviceIcon = null;
            var iconBox = new Grid
            {
                Width = 22,
                Height = 22,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (useDeviceIcon)
            {
                deviceIcon = new AndroidDeviceIcon
                {
                    Width = 11,
                    Height = 18,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                iconBox.Children.Add(deviceIcon);
            }
            else
            {
                icon = new SkeinIcon
                {
                    IconName = iconName,
                    Width = iconSize,
                    Height = iconSize,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                iconBox.Children.Add(icon);
            }

            var label = new TextBlock
            {
                FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            };

            var contentGrid = new Grid();
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(iconBox, 0);
            Grid.SetColumn(label, 1);
            contentGrid.Children.Add(iconBox);
            contentGrid.Children.Add(label);

            var button = new Button
            {
                Style = rowStyle,
                Height = 35,
                Padding = new Thickness(11, 0, 12, 0),
                Content = contentGrid
            };
            AutomationProperties.SetAutomationId(button, autoId);

            var wrapper = new Grid
            {
                Margin = new Thickness(10, 0, 10, 0),
                Background = new SolidColorBrush(Colors.Transparent)
            };
            wrapper.Children.Add(button);

            var visual = new InteractiveRowVisual
            {
                Button = button,
                OuterWrapper = wrapper,
                Icon = icon,
                DeviceIcon = deviceIcon,
                PrimaryText = label,
                IsActionRow = true
            };
            var capturedKind = kind;
            AttachRowInteraction(visual, () => HandleActionClick(capturedKind));
            _actionRows[kind] = visual;
            _staticRows.Add(visual);
            ActionsPanel.Children.Add(wrapper);
        }

        _brandRowVisual = new InteractiveRowVisual
        {
            Button = BrandButton,
            OuterWrapper = FooterBar,
            PrimaryText = BrandLabelText,
            IsEnabledRow = true
        };
        AttachRowInteraction(_brandRowVisual, HandleBrandClick);
        _staticRows.Add(_brandRowVisual);

        _moreRowVisual = new InteractiveRowVisual
        {
            Button = MoreButton,
            OuterWrapper = FooterBar,
            Icon = MoreIcon,
            IsEnabledRow = true,
            UseNeutralActiveFill = true
        };
        AttachRowInteraction(_moreRowVisual, HandleMoreButtonClick);
        _staticRows.Add(_moreRowVisual);

        _settingsRowVisual = new InteractiveRowVisual
        {
            Button = SettingsMenuItem,
            OuterWrapper = MoreMenuOverlay,
            Icon = SettingsIcon,
            PrimaryText = SettingsLabelText,
            IsEnabledRow = true
        };
        AttachRowInteraction(_settingsRowVisual, HandleSettingsClick);
        _staticRows.Add(_settingsRowVisual);
    }

    internal void ResetForPeerChange()
    {
        if (_disposed) return;
        _findInFlight = false;
        _peerGeneration++;
        ClearPointerStates();
        CloseMoreMenu();
        NoticeBanner.Visibility = Visibility.Collapsed;
        DisabledTooltipBanner.Visibility = Visibility.Collapsed;
        _noticeTimer.Stop();
        RecentPanel.Children.Clear();
        _recentRows.Clear();
    }

    internal void UpdateFromHost(SkeinLinkHost host)
    {
        if (_disposed) return;

        string? peerId = host.PairedAndroidFingerprintHex;
        if (!string.Equals(_lastPeerId, peerId, StringComparison.OrdinalIgnoreCase))
        {
            _lastPeerId = peerId;
            ResetForPeerChange();
        }

        var requestedTheme = ThemeManager.ToElementTheme(host.Settings.Theme);
        if (RootGrid.RequestedTheme != requestedTheme)
        {
            RootGrid.RequestedTheme = requestedTheme;
        }
        var nextEffective = ResolveEffectiveTheme(host.Settings.Theme);
        bool themeChanged = nextEffective != _appliedEffectiveTheme;
        if (themeChanged)
        {
            _appliedEffectiveTheme = nextEffective;
            _tokens = StartPanelTheme.Resolve(nextEffective, _isWin10Style);
            ApplyThemeTokens();
        }

        var s = new Strings(host.Settings.Language);
        bool isPaired = host.IsPaired;
        bool isConnected = isPaired && host.IsConnected;
        var visibility = StartPanelVisibilityOptions.FromSettings(host.Settings);
        var layout = StartPanelLayoutState.Compute(visibility, isConnected, host.PeerBatteryLevel);
        _lastLayout = layout;

        HeaderSection.Visibility = layout.ShowHeaderGroup ? Visibility.Visible : Visibility.Collapsed;
        PhoneIllustration.Visibility = layout.ShowDeviceImage ? Visibility.Visible : Visibility.Collapsed;
        if (_lastConnected != isConnected || themeChanged)
        {
            PhoneIllustration.UpdateVisualState(isConnected, _tokens.IsDark);
        }

        DeviceNameText.Visibility = layout.ShowDeviceName ? Visibility.Visible : Visibility.Collapsed;
        string deviceName = isPaired ? host.AndroidDeviceName : string.Empty;
        if (DeviceNameText.Text != deviceName)
        {
            DeviceNameText.Text = deviceName;
            ToolTipService.SetToolTip(DeviceNameText, string.IsNullOrEmpty(deviceName) ? null : deviceName);
        }

        StatusRow.Visibility = layout.ShowStatusRow ? Visibility.Visible : Visibility.Collapsed;
        ConnectionStatusGroup.Visibility = layout.ShowConnectionStatus ? Visibility.Visible : Visibility.Collapsed;
        StatusDot.Fill = isConnected ? _tokens.ConnectedDotBrush : _tokens.DisconnectedDotBrush;
        string statusText = isConnected ? s.StartPanelConnected : s.StartPanelDisconnected;
        if (ConnectionStatusText.Text != statusText) ConnectionStatusText.Text = statusText;
        ConnectionStatusText.Foreground = isConnected ? _tokens.TextPrimaryBrush : _tokens.TextSecondaryBrush;

        BatteryGroup.Visibility = layout.ShowBattery ? Visibility.Visible : Visibility.Collapsed;
        StatusPipe.Visibility = layout.ShowStatusPipe ? Visibility.Visible : Visibility.Collapsed;
        if (layout.ShowBattery && layout.EffectiveBatteryPercent.HasValue)
        {
            string desiredBatteryIcon = host.PeerIsCharging == true ? "battery-charging" : "battery";
            if (BatteryIcon.IconName != desiredBatteryIcon) BatteryIcon.IconName = desiredBatteryIcon;
            string batText = $"{layout.EffectiveBatteryPercent.Value}%";
            if (BatteryText.Text != batText) BatteryText.Text = batText;
        }
        else if (BatteryText.Text.Length > 0)
        {
            BatteryText.Text = string.Empty;
        }

        DividerTop.Visibility = layout.ShowTopDivider ? Visibility.Visible : Visibility.Collapsed;
        ApplyHeaderSpacing(layout, _lastHeightDip);

        ActionsPanel.Visibility = layout.ShowActionsGroup ? Visibility.Visible : Visibility.Collapsed;
        string disconnectedReason = s.StartPanelDisconnectedReason;
        bool bulk = isConnected && host.HasBulkConnection;
        string? bulkReason = !isConnected ? disconnectedReason : bulk ? null : s.ExplorerOffline;
        bool finding = isConnected && host.IsFindingPhone;

        UpdateActionRow(StartPanelActionKind.Call, visibility.ShowActionCall, isPaired && isConnected,
            s.StartPanelActionCall, isConnected ? null : disconnectedReason, "call", 18, false);
        UpdateActionRow(StartPanelActionKind.Photos, visibility.ShowActionPhotos, bulk,
            s.StartPanelActionPhotos, bulkReason, "photo", 18, false);
        UpdateActionRow(StartPanelActionKind.SendFiles, visibility.ShowActionSendFiles, bulk,
            s.StartPanelActionSendFiles, bulkReason, "send", 18, false);
        UpdateActionRow(StartPanelActionKind.Mirror, visibility.ShowActionMirror, bulk,
            s.StartPanelActionMirror, bulkReason, string.Empty, 18, false);
        UpdateActionRow(StartPanelActionKind.Clipboard, visibility.ShowActionClipboard, isPaired,
            s.StartPanelActionClipboard, null, "clipboard", 18, false);
        UpdateActionRow(StartPanelActionKind.FindAndroid, visibility.ShowActionFindAndroid, isPaired && host.CanFindPhone,
            finding ? s.StartPanelActionStopFind : s.StartPanelActionFindAndroid,
            host.CanFindPhone ? null : disconnectedReason,
            finding ? "stop" : "find-android",
            finding ? 15 : 20,
            finding);

        DividerMiddle.Visibility = layout.ShowMiddleDivider ? Visibility.Visible : Visibility.Collapsed;

        RecentSection.Visibility = layout.ShowRecentGroup ? Visibility.Visible : Visibility.Collapsed;
        if (RecentHeadingText.Text != s.StartPanelRecentHeading)
            RecentHeadingText.Text = s.StartPanelRecentHeading;
        if (EmptyRecentText.Text != s.StartPanelRecentEmpty)
            EmptyRecentText.Text = s.StartPanelRecentEmpty;

        if (layout.ShowRecentGroup)
        {
            var recentItems = StartPanelRecentSelector.Select(
                host.ClipboardHistory.Entries,
                host.FileTransfers.Items,
                visibility,
                isPaired,
                peerId,
                host.Settings.StartPanelPairEpochMs);
            UpdateRecentRows(recentItems, host, s);
        }
        else if (_recentRows.Count > 0 || RecentPanel.Children.Count > 0)
        {
            RecentPanel.Children.Clear();
            _recentRows.Clear();
            EmptyRecentPanel.Visibility = Visibility.Collapsed;
            RecentPanel.Visibility = Visibility.Collapsed;
        }

        MiddleScrollViewer.Visibility = layout.ShowEmptySelectionHint ? Visibility.Collapsed : Visibility.Visible;
        EmptyConfigPanel.Visibility = layout.ShowEmptySelectionHint ? Visibility.Visible : Visibility.Collapsed;
        if (EmptyConfigText.Text != s.StartPanelEmptyConfigHint)
            EmptyConfigText.Text = s.StartPanelEmptyConfigHint;

        AutomationProperties.SetName(BrandButton, s.StartPanelOpenAppName);
        AutomationProperties.SetName(MoreButton, s.StartPanelMoreName);
        if (SettingsLabelText.Text != s.Settings) SettingsLabelText.Text = s.Settings;
        AutomationProperties.SetName(SettingsMenuItem, s.Settings);

        _lastConnected = isConnected;
    }

    private void UpdateActionRow(
        StartPanelActionKind kind,
        bool isVisible,
        bool isEnabled,
        string label,
        string? disabledReason,
        string iconName,
        double iconSize,
        bool isActive)
    {
        if (!_actionRows.TryGetValue(kind, out var row)) return;

        row.OuterWrapper.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
        if (!isVisible)
        {
            row.IsHovered = false;
            row.IsPressed = false;
            return;
        }

        bool visualChanged = row.IsEnabledRow != isEnabled || row.IsActiveHighlight != isActive;
        row.IsEnabledRow = isEnabled;
        row.DisabledReason = isEnabled ? null : disabledReason;
        row.IsActiveHighlight = isActive;

        if (!isEnabled && (row.IsHovered || row.IsPressed))
        {
            row.IsHovered = false;
            row.IsPressed = false;
            visualChanged = true;
        }

        if (row.PrimaryText is not null && row.PrimaryText.Text != label)
        {
            row.PrimaryText.Text = label;
            AutomationProperties.SetName(row.Button, label);
        }
        AutomationProperties.SetHelpText(row.Button, row.DisabledReason ?? string.Empty);

        if (row.Icon is not null && !string.IsNullOrEmpty(iconName))
        {
            if (row.Icon.IconName != iconName) row.Icon.IconName = iconName;
            if (Math.Abs(row.Icon.Width - iconSize) > 0.1)
            {
                row.Icon.Width = iconSize;
                row.Icon.Height = iconSize;
            }
        }

        if (visualChanged)
        {
            UpdateRowVisual(row);
        }
    }

    private void UpdateRecentRows(IReadOnlyList<StartPanelRecentItem> items, SkeinLinkHost host, Strings s)
    {
        if (items.Count == 0)
        {
            if (_recentRows.Count > 0 || RecentPanel.Children.Count > 0)
            {
                RecentPanel.Children.Clear();
                _recentRows.Clear();
            }
            RecentPanel.Visibility = Visibility.Collapsed;
            EmptyRecentPanel.Visibility = Visibility.Visible;
            return;
        }

        RecentPanel.Visibility = Visibility.Visible;
        EmptyRecentPanel.Visibility = Visibility.Collapsed;

        bool sameStructure = items.Count == _recentRows.Count;
        if (sameStructure)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (_recentRows[i].Item.StableId != items[i].StableId ||
                    _recentRows[i].Item.Kind != items[i].Kind)
                {
                    sameStructure = false;
                    break;
                }
            }
        }

        if (sameStructure)
        {
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var row = _recentRows[i].Visual;
                _recentRows[i] = (item, row);
                ApplyRecentRowText(row, item, host, s);
            }
            return;
        }

        RecentPanel.Children.Clear();
        _recentRows.Clear();

        var rowStyle = (Style)Application.Current.Resources["StartPanelRowButtonStyle"];

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var glyph = new StartPanelRecentGlyph
            {
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            var title = new TextBlock
            {
                FontSize = 13.5,
                FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            };
            var subtitle = new TextBlock
            {
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                Margin = new Thickness(0, 1, 0, 0)
            };
            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(title);
            textStack.Children.Add(subtitle);

            var time = new TextBlock
            {
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8, 2, 0, 0)
            };

            var contentGrid = new Grid();
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(glyph, 0);
            Grid.SetColumn(textStack, 1);
            Grid.SetColumn(time, 2);
            contentGrid.Children.Add(glyph);
            contentGrid.Children.Add(textStack);
            contentGrid.Children.Add(time);

            var button = new Button
            {
                Style = rowStyle,
                MinHeight = 48,
                Padding = new Thickness(10, 6, 10, 6),
                CornerRadius = _tokens.RowCornerRadius,
                Content = contentGrid
            };
            AutomationProperties.SetAutomationId(button, $"StartPanel_Recent_{i}");

            var wrapper = new Grid
            {
                Margin = new Thickness(10, 0, 10, 0),
                Background = new SolidColorBrush(Colors.Transparent)
            };
            wrapper.Children.Add(button);

            var visual = new InteractiveRowVisual
            {
                Button = button,
                OuterWrapper = wrapper,
                RecentGlyph = glyph,
                PrimaryText = title,
                SecondaryText = subtitle,
                TrailingText = time,
                IsEnabledRow = true
            };
            ApplyRecentRowText(visual, item, host, s);
            UpdateRowVisual(visual);

            var capturedKind = item.Kind;
            var capturedSourceId = item.SourceId;
            AttachRowInteraction(visual, () => HandleRecentClick(capturedKind, capturedSourceId));

            _recentRows.Add((item, visual));
            RecentPanel.Children.Add(wrapper);
        }
    }

    private void ApplyRecentRowText(InteractiveRowVisual visual, StartPanelRecentItem item, SkeinLinkHost host, Strings s)
    {
        string titleText = item.Kind == StartPanelRecentKind.CopiedImage ? s.ClipboardImageLabel : item.SingleLineTitle;
        string subtitleText = item.Kind != StartPanelRecentKind.ReceivedFile
            ? s.ClipboardFromDevice(item.ClipboardSource == ClipboardHistorySource.Remote ? host.AndroidDeviceName : host.MachineName)
            : s.StartPanelFileReceived;
        string timeText = FormatEventTime(item.TimestampMs);

        if (visual.PrimaryText is not null && visual.PrimaryText.Text != titleText)
            visual.PrimaryText.Text = titleText;
        if (visual.SecondaryText is not null && visual.SecondaryText.Text != subtitleText)
            visual.SecondaryText.Text = subtitleText;
        if (visual.TrailingText is not null && visual.TrailingText.Text != timeText)
            visual.TrailingText.Text = timeText;
        visual.RecentGlyph?.Configure(item, host, _tokens.IsDark);
        AutomationProperties.SetName(visual.Button, $"{titleText} — {subtitleText}");
    }

    private static string FormatEventTime(long timestampMs)
    {
        try
        {
            var local = DateTimeOffset.FromUnixTimeMilliseconds(timestampMs).ToLocalTime();
            var now = DateTimeOffset.Now;
            return local.Date == now.Date
                ? local.ToString("HH:mm")
                : local.ToString("dd.MM");
        }
        catch
        {
            return string.Empty;
        }
    }

    private void AttachRowInteraction(InteractiveRowVisual visual, Action onInvoke)
    {
        var btn = visual.Button;
        btn.PointerEntered += (_, _) =>
        {
            if (!visual.IsEnabledRow)
            {
                if (!string.IsNullOrEmpty(visual.DisabledReason))
                {
                    DisabledTooltipText.Text = visual.DisabledReason;
                    try
                    {
                        var pt = btn.TransformToVisual(LayoutGrid).TransformPoint(new Windows.Foundation.Point(0, btn.ActualHeight));
                        double maxTop = Math.Max(12, LayoutGrid.ActualHeight - 96);
                        double top = Math.Clamp(pt.Y + 4, 12, maxTop);
                        DisabledTooltipBanner.Margin = new Thickness(18, top, 18, 0);
                    }
                    catch
                    {
                        DisabledTooltipBanner.Margin = new Thickness(18, 220, 18, 0);
                    }
                    DisabledTooltipBanner.Visibility = Visibility.Visible;
                }
                return;
            }
            DisabledTooltipBanner.Visibility = Visibility.Collapsed;
            visual.IsHovered = true;
            UpdateRowVisual(visual);
        };
        btn.PointerExited += (_, _) =>
        {
            if (!visual.IsEnabledRow)
            {
                DisabledTooltipBanner.Visibility = Visibility.Collapsed;
                return;
            }
            visual.IsHovered = false;
            visual.IsPressed = false;
            UpdateRowVisual(visual);
        };
        btn.PointerCanceled += (_, _) =>
        {
            DisabledTooltipBanner.Visibility = Visibility.Collapsed;
            visual.IsHovered = false;
            visual.IsPressed = false;
            UpdateRowVisual(visual);
        };
        btn.PointerCaptureLost += (_, _) =>
        {
            visual.IsPressed = false;
            UpdateRowVisual(visual);
        };
        btn.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            if (!visual.IsEnabledRow) return;
            visual.IsPressed = true;
            UpdateRowVisual(visual);
        }), true);
        btn.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
        {
            visual.IsPressed = false;
            UpdateRowVisual(visual);
        }), true);
        btn.Click += (_, _) =>
        {
            if (_disposed || !visual.IsEnabledRow) return;
            onInvoke();
        };
    }

    private void ApplyThemeTokens()
    {
        int isDark = _tokens.IsDark ? 1 : 0;
        DwmSetWindowAttribute(_hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref isDark, sizeof(int));
        _acrylicBackdrop?.UpdateTokens(_tokens);

        RootGrid.Background = _acrylicActive ? new SolidColorBrush(Colors.Transparent) : _tokens.FallbackBrush;
        PanelFrameBorder.CornerRadius = _tokens.WindowCornerRadius;
        PanelFrameBorder.BorderBrush = _tokens.FrameBorderBrush;
        PanelFrameBorder.Background = _acrylicActive ? _tokens.SurfaceTintBrush : _tokens.FallbackBrush;

        bool useInnerHighlight = !_tokens.IsWin10 && !_tokens.IsDark;
        PanelInnerHighlight.CornerRadius = useInnerHighlight ? new CornerRadius(7) : new CornerRadius(0);
        PanelInnerHighlight.BorderBrush = _tokens.InnerHighlightBrush;
        PanelInnerHighlight.BorderThickness = useInnerHighlight ? new Thickness(1) : new Thickness(0);

        var primaryBrush = _tokens.TextPrimaryBrush;
        var secondaryBrush = _tokens.TextSecondaryBrush;
        var iconBrush = _tokens.IconPrimaryBrush;
        var dividerBrush = _tokens.DividerBrush;

        PhoneIllustration.UpdateVisualState(_host.IsConnected, _tokens.IsDark);

        DeviceNameText.Foreground = primaryBrush;
        DeviceNameText.FontFamily = _tokens.DisplayFont;
        StatusDot.Fill = _host.IsConnected ? _tokens.ConnectedDotBrush : _tokens.DisconnectedDotBrush;
        ConnectionStatusText.Foreground = _host.IsConnected ? primaryBrush : secondaryBrush;
        StatusPipe.Background = dividerBrush;
        BatteryIcon.StrokeBrush = iconBrush;
        BatteryText.Foreground = primaryBrush;

        DividerTop.Background = dividerBrush;
        DividerMiddle.Background = dividerBrush;
        DividerBottom.Background = dividerBrush;

        RecentHeadingText.Foreground = primaryBrush;
        RecentHeadingText.FontFamily = _tokens.DisplayFont;
        EmptyRecentIcon.StrokeBrush = secondaryBrush;
        EmptyRecentText.Foreground = secondaryBrush;
        EmptyConfigIcon.StrokeBrush = secondaryBrush;
        EmptyConfigText.Foreground = secondaryBrush;

        NoticeBanner.Background = _tokens.NoticeBackgroundBrush;
        NoticeBanner.BorderBrush = _tokens.NoticeBorderBrush;
        NoticeBanner.CornerRadius = _tokens.RowCornerRadius;
        NoticeIcon.StrokeBrush = primaryBrush;
        NoticeText.Foreground = primaryBrush;

        DisabledTooltipBanner.Background = _tokens.TooltipBackgroundBrush;
        DisabledTooltipBanner.BorderBrush = _tokens.TooltipBorderBrush;
        DisabledTooltipBanner.CornerRadius = _tokens.RowCornerRadius;
        DisabledTooltipIcon.StrokeBrush = secondaryBrush;
        DisabledTooltipText.Foreground = primaryBrush;

        MoreMenuPopup.Background = _tokens.PopupBackgroundBrush;
        MoreMenuPopup.BorderBrush = _tokens.PopupBorderBrush;
        MoreMenuPopup.CornerRadius = _tokens.PopupCornerRadius;

        foreach (var row in _staticRows)
        {
            row.Button.CornerRadius = row == _settingsRowVisual && _tokens.IsWin10
                ? new CornerRadius(2)
                : _tokens.RowCornerRadius;
            UpdateRowVisual(row);
        }
        foreach (var (_, row) in _recentRows)
        {
            row.Button.CornerRadius = _tokens.RowCornerRadius;
            UpdateRowVisual(row);
        }
    }

    private void UpdateRowVisual(InteractiveRowVisual row)
    {
        var elementTheme = _tokens.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        if (!row.IsEnabledRow)
        {
            row.Button.Opacity = 0.42;
            row.Button.Background = new SolidColorBrush(Colors.Transparent);
            if (row.Icon is not null) row.Icon.StrokeBrush = _tokens.IconPrimaryBrush;
            row.DeviceIcon?.SetInk(_tokens.IconPrimaryBrush, elementTheme);
            if (row.PrimaryText is not null) row.PrimaryText.Foreground = _tokens.TextPrimaryBrush;
            if (row.SecondaryText is not null) row.SecondaryText.Foreground = _tokens.TextSecondaryBrush;
            if (row.TrailingText is not null) row.TrailingText.Foreground = _tokens.TextSecondaryBrush;
            return;
        }

        row.Button.Opacity = 1.0;

        if (row.IsPressed)
            row.Button.Background = _tokens.RowPressedBrush;
        else if (row.IsHovered)
            row.Button.Background = _tokens.RowHoverBrush;
        else if (row.IsActiveHighlight)
            row.Button.Background = row.UseNeutralActiveFill ? _tokens.RowHoverBrush : _tokens.RowActiveBrush;
        else
            row.Button.Background = new SolidColorBrush(Colors.Transparent);

        bool accentInk = row.IsActiveHighlight && !row.UseNeutralActiveFill;
        var fg = accentInk ? _tokens.RowActiveInkBrush : _tokens.TextPrimaryBrush;
        var iconFg = accentInk ? _tokens.RowActiveInkBrush : _tokens.IconPrimaryBrush;
        if (row.Icon is not null) row.Icon.StrokeBrush = iconFg;
        row.DeviceIcon?.SetInk(iconFg, elementTheme);
        if (row.PrimaryText is not null) row.PrimaryText.Foreground = fg;
        if (row.SecondaryText is not null) row.SecondaryText.Foreground = _tokens.TextSecondaryBrush;
        if (row.TrailingText is not null) row.TrailingText.Foreground = _tokens.TextSecondaryBrush;
    }

    private void ApplyHeaderSpacing(StartPanelLayoutState layout, double heightDip)
    {
        bool compact = heightDip > 0 && heightDip < 500;
        bool medium = heightDip >= 500 && heightDip < 640;

        double topPad = compact ? 8 : medium ? 12 : 18;
        double bottomPad = layout.ShowStatusRow ? 0 : (compact ? 8 : 14);
        HeaderSection.Padding = new Thickness(0, topPad, 0, bottomPad);

        double nameTop = layout.ShowDeviceImage ? (compact ? 5 : medium ? 8 : 12) : 0;
        DeviceNameText.Margin = new Thickness(18, nameTop, 18, 0);

        double statusTop = layout.ShowDeviceImage || layout.ShowDeviceName ? (compact ? 2 : medium ? 4 : 5) : 0;
        double statusBottom = compact ? 8 : medium ? 10 : 14;
        StatusRow.Margin = new Thickness(16, statusTop, 16, statusBottom);
    }

    private void ApplyHeightDensity(double heightDip)
    {
        if (heightDip <= 0) return;
        _lastHeightDip = heightDip;

        if (heightDip < 500)
        {
            PhoneIllustration.Width = 36;
            PhoneIllustration.Height = 64;
            DeviceNameText.FontSize = 15.5;
            ActionsPanel.Margin = new Thickness(0, 4, 0, 4);
            ActionsPanel.Spacing = 1;
            DividerMiddle.Margin = new Thickness(18, 2, 18, 8);
            RecentHeadingText.Margin = new Thickness(22, 0, 22, 4);
            FooterBar.Padding = new Thickness(10, 5, 10, 6);
            BrandButton.Height = 34;
            MoreMenuPopup.Margin = new Thickness(0, 0, 12, 46);
            foreach (var r in _actionRows.Values) r.Button.Height = 30;
        }
        else if (heightDip < 640)
        {
            PhoneIllustration.Width = 48;
            PhoneIllustration.Height = 86;
            DeviceNameText.FontSize = 17;
            ActionsPanel.Margin = new Thickness(0, 6, 0, 6);
            ActionsPanel.Spacing = 1;
            DividerMiddle.Margin = new Thickness(18, 3, 18, 10);
            RecentHeadingText.Margin = new Thickness(22, 0, 22, 6);
            FooterBar.Padding = new Thickness(10, 7, 10, 8);
            BrandButton.Height = 36;
            MoreMenuPopup.Margin = new Thickness(0, 0, 12, 50);
            foreach (var r in _actionRows.Values) r.Button.Height = 32;
        }
        else
        {
            PhoneIllustration.Width = 62;
            PhoneIllustration.Height = 114;
            DeviceNameText.FontSize = 19;
            ActionsPanel.Margin = new Thickness(0, 6, 0, 8);
            ActionsPanel.Spacing = 2;
            DividerMiddle.Margin = new Thickness(18, 4, 18, 12);
            RecentHeadingText.Margin = new Thickness(22, 0, 22, 8);
            FooterBar.Padding = new Thickness(10, 9, 10, 10);
            BrandButton.Height = 40;
            MoreMenuPopup.Margin = new Thickness(0, 0, 12, 56);
            foreach (var r in _actionRows.Values) r.Button.Height = 35;
        }

        if (_lastLayout is not null)
        {
            ApplyHeaderSpacing(_lastLayout, heightDip);
        }
    }

    private bool CurrentPair => !_disposed && _host.Settings.StartPanelEnabled &&
        _host.IsPaired && _lastPeerId is not null &&
        string.Equals(_lastPeerId, _host.PairedAndroidFingerprintHex, StringComparison.OrdinalIgnoreCase);

    private async void HandleActionClick(StartPanelActionKind kind)
    {
        if (_disposed) return;
        CloseMoreMenu();

        var visibility = StartPanelVisibilityOptions.FromSettings(_host.Settings);
        if (!CurrentPair || !visibility.IsActionVisible(kind))
        {
            UpdateFromHost(_host);
            return;
        }

        if (kind == StartPanelActionKind.FindAndroid)
        {
            if (!_host.CanFindPhone || _findInFlight) return;
            int generation = _peerGeneration;
            _findInFlight = true;
            try
            {
                await _actions.ToggleFindAndroidAsync();
            }
            finally
            {
                if (!_disposed && generation == _peerGeneration)
                {
                    _findInFlight = false;
                    UpdateFromHost(_host);
                }
            }
            return;
        }

        bool requiresBulk = kind is StartPanelActionKind.Photos
            or StartPanelActionKind.SendFiles
            or StartPanelActionKind.Mirror;
        bool Available() => kind == StartPanelActionKind.Clipboard ||
            (_host.IsConnected && (!requiresBulk || _host.HasBulkConnection));
        if (!Available())
        {
            UpdateFromHost(_host);
            return;
        }

        DispatchExternalNavigation(() =>
        {
            if (!StartPanelVisibilityOptions.FromSettings(_host.Settings).IsActionVisible(kind) ||
                !Available()) return;
            switch (kind)
            {
                case StartPanelActionKind.Call: _actions.OpenCall(); break;
                case StartPanelActionKind.Photos: _actions.OpenPhotos(); break;
                case StartPanelActionKind.SendFiles: _actions.OpenSendFiles(); break;
                case StartPanelActionKind.Mirror: _actions.OpenMirror(); break;
                case StartPanelActionKind.Clipboard: _actions.OpenClipboard(); break;
            }
        }, $"nav:{kind}");
    }

    private async void HandleRecentClick(StartPanelRecentKind kind, string sourceId)
    {
        if (!CurrentPair) return;
        CloseMoreMenu();

        var s = new Strings(_host.Settings.Language);
        var visibility = StartPanelVisibilityOptions.FromSettings(_host.Settings);
        string? peerId = _host.PairedAndroidFingerprintHex;
        long epoch = _host.Settings.StartPanelPairEpochMs;

        if (kind is StartPanelRecentKind.CopiedText or StartPanelRecentKind.CopiedImage)
        {
            var entry = StartPanelRecentSelector.TryResolveClipboardEntry(
                _host.ClipboardHistory.Entries, sourceId, visibility, _host.IsPaired, peerId, epoch);
            if (entry is null || entry.IsImage != (kind == StartPanelRecentKind.CopiedImage))
            {
                UpdateFromHost(_host);
                ShowInlineNotice(s.StartPanelItemUnavailableNotice, success: false);
                return;
            }

            int generation = _peerGeneration;
            bool copied = await _actions.CopyRecentClipboardEntryAsync(entry);
            if (!CurrentPair || generation != _peerGeneration) return;
            ShowInlineNotice(copied ? s.StartPanelCopiedNotice : s.StartPanelCopyFailedNotice, success: copied);
            return;
        }

        if (kind == StartPanelRecentKind.ReceivedFile)
        {
            var transfer = StartPanelRecentSelector.TryResolveReceivedFile(
                _host.FileTransfers.Items, sourceId, visibility, _host.IsPaired, peerId, epoch);
            if (transfer is null)
            {
                UpdateFromHost(_host);
                ShowInlineNotice(s.StartPanelItemUnavailableNotice, success: false);
                return;
            }

            string transferId = transfer.Id;
            DispatchExternalNavigation(() =>
            {
                if (StartPanelRecentSelector.TryResolveReceivedFile(_host.FileTransfers.Items, transferId,
                    StartPanelVisibilityOptions.FromSettings(_host.Settings), CurrentPair, peerId, epoch) is not null)
                    _actions.OpenTransferDetail(transferId);
            }, "nav:transfer");
        }
    }

    private void HandleBrandClick()
    {
        if (_disposed) return;
        CloseMoreMenu();
        DispatchExternalNavigation(_actions.OpenHome, "nav:home");
    }

    private void HandleMoreButtonClick()
    {
        if (_disposed) return;
        _isMoreMenuOpen = !_isMoreMenuOpen;
        MoreMenuOverlay.Visibility = _isMoreMenuOpen ? Visibility.Visible : Visibility.Collapsed;
        if (_moreRowVisual is not null)
        {
            _moreRowVisual.IsActiveHighlight = _isMoreMenuOpen;
            UpdateRowVisual(_moreRowVisual);
        }
    }

    private void MoreMenuBackdrop_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        CloseMoreMenu();
    }

    private void HandleSettingsClick()
    {
        if (_disposed) return;
        CloseMoreMenu();
        DispatchExternalNavigation(_actions.OpenStartMenuSettings, "nav:settings");
    }

    private void DispatchExternalNavigation(Action action, string reason)
    {
        if (_navDispatching || !CurrentPair) return;
        _navDispatching = true;
        int generation = _peerGeneration;
        HidePanel(reason, HideAnimationStyle.Instant, 0);
        var shell = GetForegroundWindow();
        bool dismiss = StartMenuMonitor.IsStartForeground(shell);
        if (!_queue.TryEnqueue(async () =>
        {
            try
            {
                if (generation != _peerGeneration || !CurrentPair) return;
                if (dismiss && GetForegroundWindow() == shell)
                {
                    const ushort escape = (ushort)InputNative.VK_ESCAPE;
                    InputNative.INPUT[] keys = [InputNative.MakeKeyInput(escape, 0, 0),
                        InputNative.MakeKeyInput(escape, 0, InputNative.KEYEVENTF_KEYUP)];
                    if (InputNative.SendInput(2, keys, System.Runtime.InteropServices.Marshal.SizeOf<InputNative.INPUT>()) == 2)
                    {
                        for (int i = 0; i < 20 && GetForegroundWindow() == shell && !_disposed; i++)
                            await Task.Delay(16);
                    }
                }
                if (generation == _peerGeneration && CurrentPair) action();
            }
            finally { _navDispatching = false; }
        })) _navDispatching = false;
    }

    private void CloseMoreMenu()
    {
        if (!_isMoreMenuOpen) return;
        _isMoreMenuOpen = false;
        MoreMenuOverlay.Visibility = Visibility.Collapsed;
        if (_moreRowVisual is not null)
        {
            _moreRowVisual.IsActiveHighlight = false;
            UpdateRowVisual(_moreRowVisual);
        }
    }

    private void ShowInlineNotice(string message, bool success)
    {
        DisabledTooltipBanner.Visibility = Visibility.Collapsed;
        NoticeIcon.IconName = success ? "check" : "info";
        NoticeText.Text = message;
        NoticeBanner.Visibility = Visibility.Visible;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private IntPtr WindowSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, UIntPtr dwRefData)
    {
        if (uMsg == WM_MOUSEACTIVATE)
        {
            return (IntPtr)MA_NOACTIVATE;
        }
        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private static IntPtr ResolveInsertAfter(RECT targetRect)
    {
        IntPtr targetMon = MonitorFromRect(ref targetRect, MONITOR_DEFAULTTONEAREST);

        IntPtr FindMatchingTray(string className)
        {
            IntPtr cur = IntPtr.Zero;
            while ((cur = FindWindowEx(IntPtr.Zero, cur, className, null)) != IntPtr.Zero)
            {
                if (!IsWindowVisible(cur)) continue;
                int ex = GetWindowLong(cur, GWL_EXSTYLE);
                if ((ex & WS_EX_TOPMOST) == 0) continue;
                if (targetMon == IntPtr.Zero || MonitorFromWindow(cur, MONITOR_DEFAULTTONEAREST) == targetMon)
                    return cur;
            }
            return IntPtr.Zero;
        }

        IntPtr tray = FindMatchingTray("Shell_TrayWnd");
        if (tray != IntPtr.Zero) return tray;
        tray = FindMatchingTray("Shell_SecondaryTrayWnd");
        if (tray != IntPtr.Zero) return tray;
        return HWND_TOPMOST;
    }

    private void SuppressShadow(bool suppress)
    {
        if (_isWin10Style) return;
        if (_shadowSuppressed == suppress) return;
        int policy = suppress ? DWMWCP_DONOTROUND : DWMWCP_ROUND;
        if (DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref policy, sizeof(int)) >= 0)
            _shadowSuppressed = suppress;
    }

    private bool Place(int y, int width)
    {
        if (y >= _workArea.Bottom)
        {
            if (!Clip(0, 0, 0, 0)) return FailFrame();
            return HideWindow();
        }
        int offset = y - _targetRect.Top;
        int left = _side == PlacementSide.Left ? _targetRect.Width - width : 0;
        bool moving = offset != 0 || width != _targetRect.Width;
        int height = moving ? _workArea.Bottom - _targetRect.Top : _targetRect.Height;
        bool needsBounds = !IsWindowVisible(_hwnd) || !GetWindowRect(_hwnd, out RECT current)
            || current.Left != _targetRect.Left || current.Top != _targetRect.Top
            || current.Width != _targetRect.Width || current.Height != height;
        _slide.Y = offset / _scale;
        if (moving) SuppressShadow(true);
        if (moving && !Clip(left, offset, width, height)) return FailFrame();
        if (needsBounds)
        {
            var anchor = ResolveInsertAfter(_targetRect);
            if (!SetWindowPos(_hwnd, anchor, _targetRect.Left, _targetRect.Top,
                _targetRect.Width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW)
                || !GetWindowRect(_hwnd, out RECT actual) || actual.Bottom != _targetRect.Top + height
                || actual.Top != _targetRect.Top || actual.Width != _targetRect.Width || actual.Left != _targetRect.Left)
                return FailFrame();
        }
        if (!moving && _clipped)
        {
            if (SetWindowRgn(_hwnd, IntPtr.Zero, true) == 0) return FailFrame();
            _clipped = false;
        }
        if (!moving) SuppressShadow(false);
        _currentY = y;
        return true;
    }

    private bool Clip(int left, int offset, int width, int height)
    {
        int diameter = (int)Math.Round(16 * _scale);
        IntPtr region;
        if (width == 0)
        {
            region = CreateRectRgn(0, 0, 0, 0);
        }
        else if (_isWin10Style)
        {
            region = CreateRectRgn(0, offset, _targetRect.Width, offset + _targetRect.Height);
        }
        else
        {
            region = CreateRoundRectRgn(0, offset, _targetRect.Width + 1,
                offset + _targetRect.Height + 1, diameter, diameter);
        }
        if (region == IntPtr.Zero) return false;
        var bounds = width == 0 ? IntPtr.Zero : CreateRectRgn(left, offset, left + width, height);
        try
        {
            if (width != 0 && (bounds == IntPtr.Zero || CombineRgn(region, region, bounds, RGN_AND) <= 1)) return false;
            if (SetWindowRgn(_hwnd, region, true) == 0) return false;
            region = IntPtr.Zero;
            _clipped = true;
            return true;
        }
        finally
        {
            if (region != IntPtr.Zero) DeleteObject(region);
            if (bounds != IntPtr.Zero) DeleteObject(bounds);
        }
    }

    private bool FailFrame()
    {
        HideWindow();
        return false;
    }

    private bool HideWindow()
    {
        if (!SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_HIDEWINDOW)
            || IsWindowVisible(_hwnd))
        {
            return false;
        }
        _currentY = _workArea.Bottom;
        return true;
    }

    internal void ShowAt(PlacementResult placement, string reason, long elapsedSinceUncloakMs)
    {
        if (_disposed) return;

        UpdateFromHost(_host);

        bool wasTargetVisible = _isVisibleTarget && IsWindowVisible(_hwnd);
        bool sameRect = _targetRect.Left == placement.PanelRect.Left
            && _targetRect.Top == placement.PanelRect.Top
            && _targetRect.Right == placement.PanelRect.Right
            && _targetRect.Bottom == placement.PanelRect.Bottom;

        _targetRect = placement.PanelRect;
        _workArea = placement.WorkArea;
        _side = placement.Side;
        double scale = placement.Dpi / 96.0;
        _scale = scale;
        double widthDip = _targetRect.Width / scale;
        double heightDip = _targetRect.Height / scale;
        RootGrid.Width = widthDip;
        RootGrid.Height = heightDip;
        RootGrid.VerticalAlignment = VerticalAlignment.Top;
        ApplyHeightDensity(heightDip);

        if (wasTargetVisible && sameRect)
        {
            return;
        }

        bool reverse = !_isVisibleTarget && IsWindowVisible(_hwnd);
        _isVisibleTarget = true;
        CancelMotion();
        if (wasTargetVisible)
        {
            Place(_targetRect.Top, _targetRect.Width);
            return;
        }

        bool cold = !reverse && elapsedSinceUncloakMs >= 130;
        int from = reverse ? Math.Clamp(_currentY, _targetRect.Top, _workArea.Bottom) : _workArea.Bottom;
        double duration = reverse ? Math.Max(55, OpenAnimDurationMs * (from - _targetRect.Top)
            / Math.Max(1, _workArea.Bottom - _targetRect.Top)) : OpenAnimDurationMs;
        long start = Stopwatch.GetTimestamp();
        if (cold && !Place(_targetRect.Top, Math.Max(1, _targetRect.Width / 5))) return;
        BeginMotion(cold ? MotionKind.ColdReveal : MotionKind.SlideUp, start,
            cold ? ColdRevealDurationMs : duration, cold ? 8 : reverse ? 0 : 8 + elapsedSinceUncloakMs,
            from, reason);
    }

    internal void HidePanel(string reason, HideAnimationStyle style, long foregroundLeadMs)
    {
        if (_disposed) return;
        CloseMoreMenu();
        NoticeBanner.Visibility = Visibility.Collapsed;
        DisabledTooltipBanner.Visibility = Visibility.Collapsed;
        _noticeTimer.Stop();
        ClearPointerStates();

        var opening = _activeJob;
        _isVisibleTarget = false;
        CancelMotion();
        if (!IsWindowVisible(_hwnd)) return;
        if (style != HideAnimationStyle.SlideDown)
        {
            if (!HideWindow())
                BeginMotion(MotionKind.SlideDown, Stopwatch.GetTimestamp(), 1, 1, _currentY, reason);
            return;
        }

        int from = Math.Clamp(_currentY, _targetRect.Top, _workArea.Bottom);
        int turn = 0;
        if (opening?.Kind == MotionKind.SlideUp)
        {
            double progress = Math.Clamp((Stopwatch.GetElapsedTime(opening.StartTicks).TotalMilliseconds
                + opening.PhaseAdvanceMs) / opening.DurationMs, 0, 1);
            int next = _targetRect.Top + (int)Math.Round((opening.StartY - _targetRect.Top)
                * Math.Pow(1 - progress, OpenAnimPower));
            turn = Math.Max(0, from - next);
        }
        double tick = CloseAnimPhaseAdvanceMs;
        double phase = opening?.Kind == MotionKind.SlideUp ? tick / 2 : tick;
        double advance = phase + Math.Clamp(foregroundLeadMs - 2 * tick, 0, 2 * tick);
        BeginMotion(MotionKind.SlideDown, Stopwatch.GetTimestamp(),
            CloseAnimDurationMs, advance, from, reason, turn);
    }

    private void ClearPointerStates()
    {
        foreach (var row in _staticRows)
        {
            if (row.IsHovered || row.IsPressed)
            {
                row.IsHovered = false;
                row.IsPressed = false;
                UpdateRowVisual(row);
            }
        }
        foreach (var (_, row) in _recentRows)
        {
            if (row.IsHovered || row.IsPressed)
            {
                row.IsHovered = false;
                row.IsPressed = false;
                UpdateRowVisual(row);
            }
        }
    }

    private void BeginMotion(MotionKind kind, long start, double duration, double advance, int from, string reason, int turn = 0)
    {
        var job = new MotionJob(++_motionGeneration, kind, start, duration, advance, from, reason, turn);
        lock (_motionLock)
        {
            _activeJob = job;
            Monitor.Pulse(_motionLock);
        }
    }

    private void CancelMotion()
    {
        lock (_motionLock) _activeJob = null;
    }

    private void MotionLoop()
    {
        while (true)
        {
            lock (_motionLock)
            {
                while (!_motionStop && _activeJob is null) Monitor.Wait(_motionLock);
                if (_motionStop) return;
            }
            if (DwmFlush() != 0) Thread.Sleep(16);
            lock (_motionLock)
            {
                if (_motionStop) return;
                if (_tickQueued || _activeJob is null) continue;
                _tickQueued = _queue.TryEnqueue(DispatcherQueuePriority.High, TickMotion);
            }
        }
    }

    private void TickMotion()
    {
        MotionJob? job;
        lock (_motionLock)
        {
            _tickQueued = false;
            job = _activeJob;
        }
        if (_disposed || job is null) return;
        double elapsed = Stopwatch.GetElapsedTime(job.StartTicks).TotalMilliseconds;
        double u = Math.Clamp((elapsed + job.PhaseAdvanceMs) / job.DurationMs, 0, 1);
        int y = _targetRect.Top, width = _targetRect.Width;
        switch (job.Kind)
        {
            case MotionKind.SlideUp:
                y += (int)Math.Round((job.StartY - y) * Math.Pow(1 - u, OpenAnimPower));
                break;
            case MotionKind.SlideDown:
                if (elapsed + job.PhaseAdvanceMs + CloseAnimPhaseAdvanceMs / 2 >= job.DurationMs)
                {
                    y = _workArea.Bottom;
                    break;
                }
                double braking = 1 - Math.Pow(1 - Math.Min(1, elapsed / 32), 2);
                double turningY = job.StartY - job.TurnDistance * braking;
                y = (int)Math.Round(turningY + (_workArea.Bottom - turningY) * Math.Pow(u, CloseAnimPower));
                break;
            case MotionKind.ColdReveal:
                width = Math.Max(1, (int)Math.Round(width * (1 - 0.8 * Math.Pow(1 - u, 3))));
                break;
        }
        if (job.Kind == MotionKind.SlideDown && y == _workArea.Bottom) u = 1;
        if (!Place(y, width))
        {
            if (_activeJob == job && !IsWindowVisible(_hwnd)) CancelMotion();
            return;
        }
        if (u < 1 || _activeJob != job) return;
        CancelMotion();
    }

    public void CleanupAndClose()
    {
        if (_disposed) return;
        _disposed = true;
        _noticeTimer.Stop();
        CancelMotion();
        lock (_motionLock)
        {
            _motionStop = true;
            Monitor.Pulse(_motionLock);
        }
        _motionThread.Join(500);
        RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_HIDEWINDOW);
        Close();
    }
}

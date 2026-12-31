using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.Core.Personal;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace SkeinLink.App.UI.Personal;

public sealed partial class CallPopupWindow : Window
{
    private const int PopupWidthDip = 320;
    private const int ScreenMarginDip = 28;
    private const int SwShowNoActivate = 4;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointInt32 point);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, int[] margins);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    private uint? _dragPointer;
    private PointInt32 _dragOffset;

    private sealed class TransparentBackdrop : SystemBackdrop
    {
        private Windows.UI.Composition.Compositor? _compositor;
        private Windows.UI.Composition.CompositionColorBrush? _brush;

        protected override void OnTargetConnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target, XamlRoot root)
        {
            _brush?.Dispose();
            _compositor?.Dispose();
            _compositor = new Windows.UI.Composition.Compositor();
            _brush = _compositor.CreateColorBrush(Color.FromArgb(0, 0, 0, 0));
            target.SystemBackdrop = _brush;
        }

        protected override void OnTargetDisconnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target)
        {
            target.SystemBackdrop = null;
            _brush?.Dispose();
            _brush = null;
            _compositor?.Dispose();
            _compositor = null;
        }

        protected override void OnDefaultSystemBackdropConfigurationChanged(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
        {
        }
    }

    private void StartDrag(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(RootGrid).Properties.IsLeftButtonPressed) return;
        for (var node = e.OriginalSource as DependencyObject; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return;

        if (_dragPointer != null || !GetCursorPos(out var cursor) || !RootGrid.CapturePointer(e.Pointer)) return;
        _dragPointer = e.Pointer.PointerId;
        var origin = AppWindow.Position;
        _dragOffset = new PointInt32(cursor.X - origin.X, cursor.Y - origin.Y);
        e.Handled = true;
    }

    private void DragPopup(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_dragPointer != e.Pointer.PointerId || !GetCursorPos(out var cursor)) return;
        AppWindow.Move(new PointInt32(cursor.X - _dragOffset.X, cursor.Y - _dragOffset.Y));
        e.Handled = true;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    private readonly DispatcherTimer _durationTimer;
    private RemoteCall _currentCall = new();
    private string _deviceName = "Android";
    private Strings _lastStrings = new(SkeinLink.Core.Settings.AppLanguage.En);
    private bool _isMuted;
    private bool _positionedOnce;
    private bool _allowClose;

    public event Action<string>? CallActionRequested;
    public event Action<string>? Dismissed;

    public CallPopupWindow()
    {
        InitializeComponent();

        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        const int style = -16, extendedStyle = -20;
        const int caption = 0x00C00000, thickFrame = 0x00040000, windowEdge = 0x100;
        SetWindowLong(hwnd, style, GetWindowLong(hwnd, style) & ~(caption | thickFrame));
        SetWindowLong(hwnd, extendedStyle, (GetWindowLong(hwnd, extendedStyle) & ~windowEdge) | 0x00200000); // WS_EX_NOREDIRECTIONBITMAP
        SystemBackdrop = new TransparentBackdrop();
        RootGrid.PointerPressed += StartDrag;
        RootGrid.PointerMoved += DragPopup;
        RootGrid.PointerReleased += (_, e) =>
        {
            if (_dragPointer == e.Pointer.PointerId) RootGrid.ReleasePointerCapture(e.Pointer);
        };
        RootGrid.PointerCaptureLost += (_, e) =>
        {
            if (_dragPointer == e.Pointer.PointerId) _dragPointer = null;
        };
        const uint frameChanged = 0x20, noMoveSizeZOrderOrActivate = 0x17;
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, frameChanged | noMoveSizeZOrderOrActivate);

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            int noRounding = 1, noBorder = -2;
            DwmSetWindowAttribute(hwnd, 33, ref noRounding, sizeof(int));
            DwmSetWindowAttribute(hwnd, 34, ref noBorder, sizeof(int));
        }
        DwmExtendFrameIntoClientArea(hwnd, [-1, -1, -1, -1]);

        AvatarBorder.Background = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = Color.FromArgb(255, 99, 230, 226), Offset = 0 },
                new GradientStop { Color = Color.FromArgb(255, 48, 176, 199), Offset = 1 }
            }
        };

        _durationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _durationTimer.Tick += (_, _) => UpdateTimerText();

        Closed += (_, _) => _durationTimer.Stop();
        AppWindow.Closing += (_, e) =>
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                Dismissed?.Invoke(_currentCall.PhoneNumber);
                HidePopup();
            }
        };
    }

    public event Action<CallRoute>? RouteRequested;
    private SkeinLinkColorSet? _routePalette;
    private CallRoute _route;
    private Storyboard? _slide;

    private void Route_Click(object sender, RoutedEventArgs args)
    {
        var route = ReferenceEquals(sender, ComputerBtn) ? CallRoute.Computer : CallRoute.Phone;
        if (_route is CallRoute.Computer or CallRoute.Phone && route != _route)
            RouteRequested?.Invoke(route);
    }

    public void SetRoute(CallRoute route, bool animate = true)
    {
        if (_routePalette is not { } palette || (animate && route == _route)) return;
        var s = _lastStrings;
        bool pc = route == CallRoute.Computer;
        bool phone = !pc && route != CallRoute.Busy;
        bool switchSides = _route != CallRoute.Busy && route != CallRoute.Busy &&
                           pc != (_route == CallRoute.Computer);
        _route = route;
        AudioRouteDetail.Text = route switch
        {
            CallRoute.Connecting => s.CallAudioConnect,
            CallRoute.Unavailable => s.CallAudioMissing,
            CallRoute.Denied => s.CallAudioDenied,
            CallRoute.Busy => s.CallAudioBusy,
            _ => s.CallAudioTitle
        };
        ComputerBtn.IsEnabled = route is CallRoute.Computer or CallRoute.Phone;
        ComputerBtn.Opacity = ComputerBtn.IsEnabled ? 1 : 0.5;
        PhoneBtn.IsEnabled = pc || phone;
        PhoneBtn.Opacity = PhoneBtn.IsEnabled ? 1 : 0.5;
        ComputerIcon.StrokeBrush = ComputerLabel.Foreground = pc ? palette.PrimaryActionLabelBrush : palette.OnSurfaceBrush;
        var androidInk = phone ? palette.PrimaryActionLabelBrush : palette.OnSurfaceBrush;
        PhoneLabel.Foreground = androidInk;
        PhoneIcon.SetInk(androidInk, RootGrid.RequestedTheme);
        RoutePill.Visibility = pc || phone ? Visibility.Visible : Visibility.Collapsed;
        var from = PillOffset.X;
        _slide?.Stop();
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(RoutePill, phone ? 1 : 0);
        if (animate && switchSides && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            var move = new DoubleAnimation
            {
                From = from + (pc ? 1 : -1) * ComputerBtn.ActualWidth, To = 0,
                Duration = MotionHelper.PillDuration, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(move, PillOffset);
            Storyboard.SetTargetProperty(move, "X");
            _slide = new Storyboard();
            _slide.Children.Add(move);
            _slide.Begin();
        }
        if (animate && AppWindow.IsVisible) ResizeAndPosition(anchorTopOnly: true);
    }

    public void AllowClose() => _allowClose = true;

    public void ShowCall(RemoteCall call, string deviceName, Strings s, ElementTheme theme, CallRoute route)
    {
        bool wasDifferentCall = _currentCall.PhoneNumber != call.PhoneNumber || _currentCall.State != call.State;
        if (_currentCall.State == "idle" || _currentCall.PhoneNumber != call.PhoneNumber)
        {
            _isMuted = false;
        }
        _currentCall = call;
        _deviceName = deviceName;
        _lastStrings = s;

        var effectiveTheme = theme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        RootGrid.RequestedTheme = effectiveTheme;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            int useDark = effectiveTheme == ElementTheme.Dark ? 1 : 0;
            DwmSetWindowAttribute(WindowNative.GetWindowHandle(this), 20, ref useDark, sizeof(int));
        }
        var palette = SkeinLinkPalette.ForTheme(effectiveTheme);
        SolidColorBrush Ink(byte alpha) => new(Color.FromArgb(alpha, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var muted = Ink(140);
        bool light = effectiveTheme == ElementTheme.Light;
        DeclineBtn.Background = HangUpBtn.Background = new SolidColorBrush(light
            ? Color.FromArgb(255, 255, 59, 48) : Color.FromArgb(255, 255, 69, 58));
        AnswerBtn.Background = new SolidColorBrush(light
            ? Color.FromArgb(255, 52, 199, 89) : Color.FromArgb(255, 48, 209, 88));
        CloseBtn.Background = Ink(26);
        MuteBtn.Background = Ink(31);
        var divider = new SolidColorBrush(Color.FromArgb(28, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));

        var bg = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = palette.BackdropTop, Offset = 0 },
                new GradientStop { Color = palette.BackdropMiddle, Offset = 0.55 },
                new GradientStop { Color = palette.BackdropBottom, Offset = 1 }
            }
        };
        CardBorder.Background = bg;
        CardBorder.BorderBrush = Ink(28);
        HeaderLabel.Foreground = Ink(128);
        CloseIcon.StrokeBrush = muted;
        CallerNameText.Foreground = palette.OnSurfaceBrush;
        CallerNumberText.Foreground = muted;
        TimerText.Foreground = muted;
        AudioRouteBanner.Background = Ink(18);
        AudioRouteBanner.BorderBrush = Ink(31);
        RoutePill.Background = palette.PrimaryActionFillBrush;
        AudioRouteDetail.Foreground = muted;
        NoteDivider.Fill = divider;
        RingingNoteText.Foreground = Ink(107);

        bool isRinging = call.State == "ringing";
        HeaderLabel.Text = isRinging ? s.IncomingCallHeader(deviceName) : s.ActiveCallHeader(deviceName);
        DeclineLabel.Text = s.DeclineLabel;
        AnswerLabel.Text = s.AnswerLabel;
        HangUpLabel.Text = s.HangUpLabel;
        ComputerLabel.Text = s.CallComputer;
        PhoneLabel.Text = s.CallPhone;
        RingingNoteText.Text = s.CallAudioRinging;
        _routePalette = palette;
        SetRoute(route, false);

        string formattedNum = PhoneNumberFormatting.FormatForDisplay(call.PhoneNumber);
        string title = string.IsNullOrWhiteSpace(call.DisplayName) ? formattedNum : call.DisplayName;
        CallerNameText.Text = string.IsNullOrWhiteSpace(title) ? deviceName : title;
        CallerNumberText.Text = string.IsNullOrWhiteSpace(call.DisplayName) ? string.Empty : formattedNum;
        CallerNumberText.Visibility = string.IsNullOrEmpty(CallerNumberText.Text) ? Visibility.Collapsed : Visibility.Visible;

        AvatarInitial.Text = System.Globalization.StringInfo.GetNextTextElement(string.IsNullOrWhiteSpace(call.DisplayName) ? CallerNameText.Text.Trim() : call.DisplayName.Trim()).ToUpperInvariant();

        RingingActions.Visibility = isRinging ? Visibility.Visible : Visibility.Collapsed;
        RingingNotePanel.Visibility = isRinging ? Visibility.Visible : Visibility.Collapsed;
        ActiveActions.Visibility = isRinging ? Visibility.Collapsed : Visibility.Visible;
        AudioRoutePanel.Visibility = isRinging ? Visibility.Collapsed : Visibility.Visible;
        TimerText.Visibility = isRinging ? Visibility.Collapsed : Visibility.Visible;

        UpdateMuteVisual(s, palette);
        UpdateTimerText();

        if (isRinging) _durationTimer.Stop();
        else if (!_durationTimer.IsEnabled) _durationTimer.Start();

        bool wasVisible = AppWindow.IsVisible;
        ResizeAndPosition(anchorTopOnly: wasVisible);

        if ((!wasVisible || wasDifferentCall) && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
            MotionHelper.AttachPageEntrance(wasVisible ? (isRinging ? RingingActions : ActiveActions) : CardBorder);

        if (!wasVisible)
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            ShowWindow(hwnd, SwShowNoActivate);
            AppWindow.Show(activateWindow: false);
        }
    }

    public void HidePopup()
    {
        _durationTimer.Stop();
        _currentCall = new RemoteCall();
        AppWindow.Hide();
    }

    private void UpdateMuteVisual(Strings s, SkeinLinkColorSet palette)
    {
        MuteIcon.IconName = _isMuted ? "mic-off" : "mic";
        MuteIcon.StrokeBrush = palette.OnSurfaceBrush;
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(MuteBtn, _isMuted ? s.UnmuteAndroidMicTooltip : s.MuteAndroidMicTooltip);
    }

    private void UpdateTimerText()
    {
        if (_currentCall.State != "active" || _currentCall.StartedAt <= 0)
        {
            TimerText.Text = "00:00";
            TimerText.Opacity = _currentCall.State == "active" && _currentCall.StartedAt <= 0 ? 0.0 : 1.0;
            return;
        }
        TimerText.Opacity = 1.0;
        long elapsedSec = Math.Max(0, (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - _currentCall.StartedAt) / 1000);
        TimerText.Text = $"{elapsedSec / 60:00}:{elapsedSec % 60:00}";
    }

    private void ResizeAndPosition(bool anchorTopOnly)
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        uint dpi = GetDpiForWindow(hwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;

        RootGrid.Measure(new Size(PopupWidthDip, double.PositiveInfinity));
        double desiredHeightDip = Math.Max(220, Math.Ceiling(RootGrid.DesiredSize.Height));
        if (desiredHeightDip <= 220)
        {
            desiredHeightDip = _currentCall.State == "ringing" ? 310 : 320;
        }

        int widthPx = (int)Math.Round(PopupWidthDip * scale);
        int heightPx = (int)Math.Round(desiredHeightDip * scale);

        if (_positionedOnce && anchorTopOnly)
        {
            AppWindow.Resize(new SizeInt32(widthPx, heightPx));
            ApplyRoundedRegion(hwnd, widthPx, heightPx, scale);
            return;
        }

        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;
        int marginPx = (int)Math.Round(ScreenMarginDip * scale);
        int x = work.X + work.Width - widthPx - marginPx;
        int y = work.Y + marginPx;

        AppWindow.MoveAndResize(new RectInt32(x, y, widthPx, heightPx));
        ApplyRoundedRegion(hwnd, widthPx, heightPx, scale);
        _positionedOnce = true;
    }

    private static void ApplyRoundedRegion(IntPtr hwnd, int widthPx, int heightPx, double scale)
    {
        int diameterPx = (int)Math.Round(22 * 2 * scale);
        IntPtr rgn = CreateRoundRectRgn(0, 0, widthPx + 1, heightPx + 1, diameterPx, diameterPx);
        if (rgn != IntPtr.Zero && SetWindowRgn(hwnd, rgn, true) == 0)
        {
            DeleteObject(rgn);
        }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e)
    {
        Dismissed?.Invoke(_currentCall.PhoneNumber);
        HidePopup();
    }

    private void DeclineBtn_Click(object sender, RoutedEventArgs e) => CallActionRequested?.Invoke("decline");
    private void AnswerBtn_Click(object sender, RoutedEventArgs e) => CallActionRequested?.Invoke("answer");
    private void HangUpBtn_Click(object sender, RoutedEventArgs e) => CallActionRequested?.Invoke("hang_up");

    private void MuteBtn_Click(object sender, RoutedEventArgs e)
    {
        _isMuted = !_isMuted;
        var palette = SkeinLinkPalette.ForTheme(RootGrid.RequestedTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark);
        UpdateMuteVisual(_lastStrings, palette);
        CallActionRequested?.Invoke(_isMuted ? "mute" : "unmute");
    }
}

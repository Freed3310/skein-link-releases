using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using SkeinLink.App.Theme;
using Windows.System;
using Windows.UI;

namespace SkeinLink.App.UI.Controls;

public sealed partial class MacToggleControl : UserControl
{
    private static readonly TimeSpan ToggleAnimDuration = TimeSpan.FromMilliseconds(180);
    private static readonly TimeSpan HoverAnimDuration = TimeSpan.FromMilliseconds(180);
    private static readonly TimeSpan PressAnimDuration = TimeSpan.FromMilliseconds(70);

    private readonly SolidColorBrush _trackBrush = new();
    private readonly SolidColorBrush _thumbBrush = new();
    private readonly SolidColorBrush _hoverBrush = new();
    private readonly SolidColorBrush _focusBrush = new();

    private Storyboard? _activeToggleStoryboard;
    private Storyboard? _activeHoverStoryboard;
    private ElementTheme _theme = ElementTheme.Dark;
    private bool _isOn;
    private bool _isEnabled = true;
    private bool _isHovered;
    private bool _isPressed;
    private bool _initialized;

    public bool IsOn => _isOn;
    public event Action<bool>? ToggledByUser;

    protected override AutomationPeer OnCreateAutomationPeer() => new TogglePeer(this);

    private sealed class TogglePeer(MacToggleControl control) : FrameworkElementAutomationPeer(control), IToggleProvider
    {
        public Microsoft.UI.Xaml.Automation.ToggleState ToggleState => control.IsOn
            ? Microsoft.UI.Xaml.Automation.ToggleState.On : Microsoft.UI.Xaml.Automation.ToggleState.Off;
        public void Toggle() { if (IsEnabled()) control.InvokeUserToggle(); }
        protected override bool IsEnabledCore() => control._isEnabled && base.IsEnabledCore();
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        protected override object GetPatternCore(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Toggle ? this : base.GetPatternCore(patternInterface);
    }

    public MacToggleControl()
    {
        InitializeComponent();
        TrackBorder.Background = _trackBrush;
        ThumbEllipse.Fill = _thumbBrush;
        HoverOverlay.Background = _hoverBrush;
        FocusRing.BorderBrush = _focusBrush;
    }

    public void SetState(bool isOn, ElementTheme theme, bool isEnabled = true, bool animate = true)
    {
        bool enabledChanged = _isEnabled != isEnabled;
        _isEnabled = isEnabled;
        IsTabStop = isEnabled;
        HitSurface.Opacity = isEnabled ? 1.0 : 0.42;

        if (!isEnabled && (_isHovered || _isPressed))
        {
            _isHovered = false;
            _isPressed = false;
            AnimateHoverOverlay(0.0, HoverAnimDuration);
        }

        var palette = SkeinLinkPalette.ForTheme(theme);
        _hoverBrush.Color = palette.OnSurface;
        _focusBrush.Color = palette.SelectionInk;

        Color targetTrack = isOn
            ? palette.SelectionInk
            : (theme == ElementTheme.Light
                ? Color.FromArgb(48, 15, 23, 42)
                : Color.FromArgb(37, 255, 255, 255));
        Color targetThumb = isOn ? palette.PrimaryActionLabel : palette.OnSurface;
        double targetX = isOn ? 16.0 : 3.0;

        if (!_initialized)
        {
            _initialized = true;
            _theme = theme;
            _isOn = isOn;
            ThumbTranslate.X = targetX;
            _trackBrush.Color = targetTrack;
            _thumbBrush.Color = targetThumb;
            return;
        }

        bool stateChanged = _isOn != isOn;
        bool themeChanged = _theme != theme;
        _isOn = isOn;
        _theme = theme;

        if (!stateChanged)
        {
            if (themeChanged || enabledChanged)
            {
                StopActiveToggleStoryboard();
                ThumbTranslate.X = targetX;
                _trackBrush.Color = targetTrack;
                _thumbBrush.Color = targetThumb;
            }
            return;
        }

        if (!animate)
        {
            StopActiveToggleStoryboard();
            ThumbTranslate.X = targetX;
            _trackBrush.Color = targetTrack;
            _thumbBrush.Color = targetThumb;
            return;
        }

        double curX = ThumbTranslate.X;
        Color curTrack = _trackBrush.Color;
        Color curThumb = _thumbBrush.Color;
        StopActiveToggleStoryboard();
        ThumbTranslate.X = curX;
        _trackBrush.Color = curTrack;
        _thumbBrush.Color = curThumb;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var moveThumb = new DoubleAnimation
        {
            From = curX,
            To = targetX,
            Duration = ToggleAnimDuration,
            EasingFunction = ease
        };
        Storyboard.SetTarget(moveThumb, ThumbTranslate);
        Storyboard.SetTargetProperty(moveThumb, "X");

        var trackAnim = new ColorAnimation
        {
            From = curTrack,
            To = targetTrack,
            Duration = ToggleAnimDuration,
            EasingFunction = ease
        };
        Storyboard.SetTarget(trackAnim, _trackBrush);
        Storyboard.SetTargetProperty(trackAnim, "Color");

        var thumbAnim = new ColorAnimation
        {
            From = curThumb,
            To = targetThumb,
            Duration = ToggleAnimDuration,
            EasingFunction = ease
        };
        Storyboard.SetTarget(thumbAnim, _thumbBrush);
        Storyboard.SetTargetProperty(thumbAnim, "Color");

        var sb = new Storyboard();
        sb.Children.Add(moveThumb);
        sb.Children.Add(trackAnim);
        sb.Children.Add(thumbAnim);
        _activeToggleStoryboard = sb;
        sb.Completed += (_, _) =>
        {
            if (ReferenceEquals(_activeToggleStoryboard, sb))
            {
                _activeToggleStoryboard = null;
            }
        };
        sb.Begin();
    }

    private void StopActiveToggleStoryboard()
    {
        if (_activeToggleStoryboard is null) return;
        _activeToggleStoryboard.Stop();
        _activeToggleStoryboard = null;
    }

    private void AnimateHoverOverlay(double targetOpacity, TimeSpan duration)
    {
        double cur = HoverOverlay.Opacity;
        if (_activeHoverStoryboard is not null)
        {
            _activeHoverStoryboard.Stop();
            _activeHoverStoryboard = null;
            HoverOverlay.Opacity = cur;
        }

        var anim = new DoubleAnimation
        {
            From = cur,
            To = targetOpacity,
            Duration = duration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(anim, HoverOverlay);
        Storyboard.SetTargetProperty(anim, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(anim);
        _activeHoverStoryboard = sb;
        sb.Begin();
    }

    private void InvokeUserToggle()
    {
        if (!_isEnabled) return;
        SetState(!_isOn, _theme, isEnabled: true, animate: true);
        ToggledByUser?.Invoke(_isOn);
    }

    private void HitSurface_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!_isEnabled) return;
        _isHovered = true;
        AnimateHoverOverlay(_isPressed ? 0.18 : 0.11, HoverAnimDuration);
    }

    private void HitSurface_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = false;
        if (!_isPressed)
        {
            AnimateHoverOverlay(0.0, HoverAnimDuration);
        }
    }

    private void HitSurface_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_isEnabled) return;
        e.Handled = true;
        _isPressed = true;
        HitSurface.CapturePointer(e.Pointer);
        AnimateHoverOverlay(0.18, PressAnimDuration);
    }

    private void HitSurface_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPressed) return;
        e.Handled = true;
        _isPressed = false;
        var pos = e.GetCurrentPoint(HitSurface).Position;
        bool inside = pos.X >= 0 && pos.X <= HitSurface.ActualWidth &&
                      pos.Y >= 0 && pos.Y <= HitSurface.ActualHeight;
        HitSurface.ReleasePointerCapture(e.Pointer);
        AnimateHoverOverlay(_isHovered && inside ? 0.11 : 0.0, HoverAnimDuration);
        if (inside)
        {
            InvokeUserToggle();
        }
    }

    private void HitSurface_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPressed) return;
        _isPressed = false;
        AnimateHoverOverlay(_isHovered ? 0.11 : 0.0, HoverAnimDuration);
    }

    private void HitSurface_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void Control_GotFocus(object sender, RoutedEventArgs e)
    {
        if (_isEnabled && FocusState == FocusState.Keyboard)
        {
            FocusRing.Opacity = 0.85;
        }
    }

    private void Control_LostFocus(object sender, RoutedEventArgs e)
    {
        FocusRing.Opacity = 0.0;
    }

    private void Control_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_isEnabled) return;
        if (e.Key is VirtualKey.Space or VirtualKey.Enter)
        {
            e.Handled = true;
            InvokeUserToggle();
        }
    }
}

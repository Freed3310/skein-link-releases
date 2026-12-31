using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using SkeinLink.App.Theme;
using Windows.UI;

namespace SkeinLink.App.UI.Controls;

public sealed partial class MacSliderControl : UserControl
{
    private double _minimum;
    private double _maximum = 100;
    private double _value;
    private double _stepFrequency;
    private bool _isInteractive = true;
    private bool _isDragging;
    private bool _isHovered;
    private ElementTheme _theme = ElementTheme.Dark;

    public event Action<double>? ValuePreviewChanged;
    public event Action<double>? DragCompleted;

    public double Minimum
    {
        get => _minimum;
        set { _minimum = value; UpdateVisual(); }
    }

    public double Maximum
    {
        get => _maximum;
        set { _maximum = value; UpdateVisual(); }
    }

    public double Value
    {
        get => _value;
        set { _value = value; UpdateVisual(); }
    }

    public double StepFrequency
    {
        get => _stepFrequency;
        set { _stepFrequency = Math.Max(0, value); UpdateVisual(); }
    }

    public bool IsInteractive
    {
        get => _isInteractive;
        set
        {
            _isInteractive = value;
            Thumb.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            UpdateVisual();
        }
    }

    public bool IsDragging => _isDragging;

    public MacSliderControl()
    {
        InitializeComponent();
        ApplyTheme(ElementTheme.Dark);
    }

    public void ApplyTheme(ElementTheme theme)
    {
        _theme = theme;
        var palette = SkeinLinkPalette.ForTheme(theme);
        TrackBg.Background = new SolidColorBrush(Color.FromArgb(46, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        TrackFill.Background = palette.BrandInkBrush;
        Thumb.Fill = theme == ElementTheme.Light ? palette.OnSurfaceBrush : new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
        Thumb.Stroke = new SolidColorBrush(theme == ElementTheme.Light
            ? Color.FromArgb(45, 255, 255, 255)
            : Color.FromArgb(60, 0, 0, 0));
    }

    public void SetRangeAndValue(double min, double max, double value, bool isInteractive, ElementTheme theme, double stepFrequency = 0)
    {
        _minimum = min;
        _maximum = max;
        _value = value;
        _stepFrequency = Math.Max(0, stepFrequency);
        _isInteractive = isInteractive;
        Thumb.Visibility = isInteractive ? Visibility.Visible : Visibility.Collapsed;
        if (_theme != theme) ApplyTheme(theme);
        UpdateVisual();
    }

    private void TrackHost_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateVisual();

    private void TrackHost_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!_isInteractive) return;
        _isHovered = true;
        AnimateThumbScale(_isDragging ? 1.16 : 1.10);
    }

    private void TrackHost_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = false;
        if (!_isDragging) AnimateThumbScale(1.0);
    }

    private void TrackHost_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_isInteractive || TrackHost.ActualWidth <= 0 || _maximum <= _minimum) return;
        _isDragging = true;
        TrackHost.CapturePointer(e.Pointer);
        AnimateThumbScale(1.16);
        double next = ValueFromX(e.GetCurrentPoint(TrackHost).Position.X);
        _value = next;
        UpdateVisual();
        ValuePreviewChanged?.Invoke(next);
        e.Handled = true;
    }

    private void TrackHost_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        double next = ValueFromX(e.GetCurrentPoint(TrackHost).Position.X);
        if (Math.Abs(next - _value) > 0.0001)
        {
            _value = next;
            UpdateVisual();
            ValuePreviewChanged?.Invoke(next);
        }
        e.Handled = true;
    }

    private void TrackHost_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        double finalVal = ValueFromX(e.GetCurrentPoint(TrackHost).Position.X);
        _value = finalVal;
        UpdateVisual();
        TrackHost.ReleasePointerCapture(e.Pointer);
        AnimateThumbScale(_isHovered ? 1.10 : 1.0);
        DragCompleted?.Invoke(finalVal);
        e.Handled = true;
    }

    private void TrackHost_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        AnimateThumbScale(_isHovered ? 1.10 : 1.0);
        DragCompleted?.Invoke(_value);
    }

    private double ValueFromX(double x)
    {
        double w = TrackHost.ActualWidth;
        if (w <= 0) return _minimum;
        double ratio = Math.Clamp(x / w, 0, 1);
        double raw = _minimum + ratio * (_maximum - _minimum);
        if (_stepFrequency > 0)
        {
            raw = _minimum + Math.Round((raw - _minimum) / _stepFrequency) * _stepFrequency;
        }
        return Math.Clamp(raw, _minimum, _maximum);
    }

    private void UpdateVisual()
    {
        double w = TrackHost.ActualWidth;
        if (w <= 0 || _maximum <= _minimum)
        {
            TrackFill.Width = 0;
            ThumbTransform.TranslateX = 0;
            return;
        }

        double ratio = Math.Clamp((_value - _minimum) / (_maximum - _minimum), 0, 1);
        double thumbSize = Thumb.Width;
        double travel = Math.Max(0, w - thumbSize);
        double thumbX = travel * ratio;

        ThumbTransform.TranslateX = thumbX;
        TrackFill.Width = _isInteractive ? Math.Max(0, thumbX + thumbSize * 0.5) : w * ratio;
    }

    private void AnimateThumbScale(double target)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(120);
        var sx = new DoubleAnimation { To = target, Duration = dur, EasingFunction = ease };
        var sy = new DoubleAnimation { To = target, Duration = dur, EasingFunction = ease };
        Storyboard.SetTarget(sx, ThumbTransform);
        Storyboard.SetTargetProperty(sx, "ScaleX");
        Storyboard.SetTarget(sy, ThumbTransform);
        Storyboard.SetTargetProperty(sy, "ScaleY");
        var sb = new Storyboard();
        sb.Children.Add(sx);
        sb.Children.Add(sy);
        sb.Begin();
    }
}

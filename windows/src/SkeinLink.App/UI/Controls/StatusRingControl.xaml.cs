using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using SkeinLink.App.Theme;
using Windows.Foundation;
using Windows.UI;

namespace SkeinLink.App.UI.Controls;

public enum RingState
{
    Connected,
    Connecting,
    Disconnected
}

public sealed partial class StatusRingControl : UserControl
{
    private const double Radius = 44.0;
    private const double Center = 48.0;
    private const int LowBatteryThreshold = 20;
    private static readonly Color LowBatteryColor = Color.FromArgb(255, 0xF5, 0x9E, 0x0B);

    private RingState _lastState = RingState.Disconnected;
    private double _lastFraction = 0.89;
    private Storyboard? _spinStoryboard;

    public StatusRingControl()
    {
        InitializeComponent();
    }

    public void Update(RingState state, int? batteryLevel, ElementTheme theme)
    {
        var palette = SkeinLinkPalette.ForTheme(theme);
        TrackEllipse.Stroke = palette.OnSurfaceBrush;
        CenterText.Foreground = palette.OnSurfaceBrush;

        double targetFraction;
        switch (state)
        {
            case RingState.Connected:
                StopSpin();
                targetFraction = batteryLevel.HasValue
                    ? Math.Clamp(batteryLevel.Value / 100.0, 0.02, 1.0)
                    : 1.0;
                bool isLow = (batteryLevel ?? 100) < LowBatteryThreshold;
                ArcPath.Stroke = isLow ? new SolidColorBrush(LowBatteryColor) : palette.BrandAccentBrush;
                ArcRotate.Angle = 0;
                CenterText.Text = batteryLevel.HasValue ? $"{batteryLevel.Value}%" : string.Empty;
                SetArc(-90, targetFraction);
                TrackEllipse.Visibility = Visibility.Visible;
                break;

            case RingState.Connecting:
                targetFraction = 0.25;
                ArcPath.Stroke = palette.OnSurfaceMutedBrush;
                CenterText.Text = string.Empty;
                SetArc(-90, targetFraction);
                TrackEllipse.Visibility = Visibility.Visible;
                StartSpin();
                break;

            default:
                StopSpin();
                targetFraction = 0.89;
                ArcPath.Stroke = palette.OnSurfaceMutedBrush;
                ArcRotate.Angle = 0;
                CenterText.Text = string.Empty;
                SetArc(-90 + (360 * 0.11 / 2.0), targetFraction);
                TrackEllipse.Visibility = Visibility.Collapsed;
                break;
        }

        if (_lastState != state)
        {
            MotionHelper.AnimateOpacity(ArcPath, 1.0, TimeSpan.FromMilliseconds(280));
            _lastState = state;
        }
        _lastFraction = targetFraction;
    }

    private void StartSpin()
    {
        if (_spinStoryboard is not null) return;
        var anim = new DoubleAnimation
        {
            From = 0,
            To = 360,
            Duration = TimeSpan.FromSeconds(1.1),
            RepeatBehavior = RepeatBehavior.Forever
        };
        Storyboard.SetTarget(anim, ArcRotate);
        Storyboard.SetTargetProperty(anim, "Angle");
        _spinStoryboard = new Storyboard();
        _spinStoryboard.Children.Add(anim);
        _spinStoryboard.Begin();
    }

    private void StopSpin()
    {
        _spinStoryboard?.Stop();
        _spinStoryboard = null;
    }

    private void SetArc(double startAngleDeg, double fraction)
    {
        if (fraction >= 0.999)
        {
            ArcPath.Data = new EllipseGeometry
            {
                Center = new Point(Center, Center),
                RadiusX = Radius,
                RadiusY = Radius
            };
            return;
        }

        double sweepDeg = Math.Clamp(fraction, 0.01, 0.999) * 360.0;
        double startRad = startAngleDeg * Math.PI / 180.0;
        double endRad = (startAngleDeg + sweepDeg) * Math.PI / 180.0;

        var startPt = new Point(Center + Radius * Math.Cos(startRad), Center + Radius * Math.Sin(startRad));
        var endPt = new Point(Center + Radius * Math.Cos(endRad), Center + Radius * Math.Sin(endRad));

        var figure = new PathFigure { StartPoint = startPt, IsClosed = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = endPt,
            Size = new Size(Radius, Radius),
            IsLargeArc = sweepDeg > 180.0,
            SweepDirection = SweepDirection.Clockwise
        });

        var geom = new PathGeometry();
        geom.Figures.Add(figure);
        ArcPath.Data = geom;
    }
}

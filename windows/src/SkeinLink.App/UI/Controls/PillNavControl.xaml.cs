using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using SkeinLink.App.Theme;
using Windows.UI;

namespace SkeinLink.App.UI.Controls;

public enum AppTab
{
    Home = 0,
    Clipboard = 1,
    Files = 2,
    Photos = 3,
    More = 4
}

public sealed partial class PillNavControl : UserControl
{
    private static readonly (AppTab Tab, string Icon)[] Tabs =
    [
        (AppTab.Home, "home"),
        (AppTab.Clipboard, "clipboard"),
        (AppTab.Files, "folder"),
        (AppTab.Photos, "photo"),
        (AppTab.More, "more"),
    ];

    private readonly SkeinIcon[] _icons = new SkeinIcon[Tabs.Length];
    private readonly TextBlock[] _labels = new TextBlock[5];
    private readonly CompositeTransform[] _iconTransforms = new CompositeTransform[5];
    private readonly CompositeTransform _folderLip = new() { CenterX = 12 };
    private readonly TranslateTransform[] _dots = [new(), new(), new()];
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();
    private readonly DispatcherTimer _motionTimer;
    private DateTimeOffset _motionStart;
    private AppTab _animatedTab = AppTab.Home;
    private AppTab _lastSelected = AppTab.Home;
    private ElementTheme? _styledTheme;
    private bool _hasSelection;

    public event Action<AppTab>? TabSelected;

    public PillNavControl()
    {
        InitializeComponent();

        var pillStyle = Application.Current.Resources["MacPillButtonStyle"] as Style;

        for (int i = 0; i < Tabs.Length; i++)
        {
            var (tab, iconName) = Tabs[i];

            var iconTransform = new CompositeTransform();
            _iconTransforms[i] = iconTransform;

            var icon = new SkeinIcon
            {
                IconName = iconName,
                Width = 21,
                Height = 21,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = iconTransform
            };
            _icons[i] = icon;
            if (tab == AppTab.Files)
                icon.RenderedElements[1].RenderTransform = _folderLip;
            if (tab == AppTab.More)
            {
                var dots = icon.RenderedElements;
                for (int j = 0; j < _dots.Length; j++)
                    dots[j].RenderTransform = _dots[j];
            }

            var label = new TextBlock
            {
                FontSize = 9.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                LineHeight = 11,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _labels[i] = label;

            var stack = new StackPanel
            {
                Spacing = 1,
                Margin = new Thickness(0, 0, 0, 3),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(icon);
            stack.Children.Add(label);

            var button = new Button
            {
                Content = stack,
                Style = pillStyle,
                CornerRadius = new CornerRadius(19),
                MinHeight = 40,
                Margin = new Thickness(1, 0, 1, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center
            };
            button.Click += (_, _) => TabSelected?.Invoke(tab);
            Grid.SetColumn(button, i);
            SlotsGrid.Children.Add(button);
        }

        SlotsGrid.SizeChanged += (_, _) => SnapCapsuleTo(_lastSelected);

        _motionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _motionTimer.Tick += OnMotionTick;
    }

    public void AttachShadowReceiver(UIElement receiver)
    {
        try
        {
            var shadow = new ThemeShadow();
            shadow.Receivers.Add(receiver);
            PillContainer.Shadow = shadow;
            PillContainer.Translation = new System.Numerics.Vector3(0, 0, 28);
        }
        catch
        {
        }
    }

    private double CurrentSlotWidth =>
        SlotsGrid.ActualWidth > 10 ? SlotsGrid.ActualWidth / 5.0 : 350.0 / 5.0;

    private void SnapCapsuleTo(AppTab tab)
    {
        CapsuleTranslate.X = (int)tab * CurrentSlotWidth;
    }

    public void Update(AppTab activeTab, string[] titles, ElementTheme theme)
    {
        var palette = SkeinLinkPalette.ForTheme(theme);

        if (_styledTheme != theme)
        {
            _styledTheme = theme;
            bool isLight = theme == ElementTheme.Light;

            PillContainer.Background = isLight
                ? new AcrylicBrush
                {
                    TintColor = Color.FromArgb(255, 0xE6, 0xEC, 0xF4),
                    TintOpacity = 0.62,
                    TintLuminosityOpacity = 0.80,
                    FallbackColor = Color.FromArgb(242, 0xE8, 0xEE, 0xF5)
                }
                : new AcrylicBrush
                {
                    TintColor = Color.FromArgb(255, 54, 68, 105),
                    TintOpacity = 0.52,
                    TintLuminosityOpacity = 0.72,
                    FallbackColor = Color.FromArgb(240, 51, 65, 98)
                };

            PillContainer.BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops = isLight
                    ? new GradientStopCollection
                    {
                        new GradientStop { Color = Color.FromArgb(190, 255, 255, 255), Offset = 0.0 },
                        new GradientStop { Color = Color.FromArgb(44, 15, 23, 42), Offset = 0.45 },
                        new GradientStop { Color = Color.FromArgb(58, 15, 23, 42), Offset = 1.0 },
                    }
                    : new GradientStopCollection
                    {
                        new GradientStop { Color = Color.FromArgb(110, 255, 255, 255), Offset = 0.0 },
                        new GradientStop { Color = Color.FromArgb(44, 255, 255, 255), Offset = 0.5 },
                        new GradientStop { Color = Color.FromArgb(24, 255, 255, 255), Offset = 1.0 },
                    }
            };

            SelectionCapsule.Background = new SolidColorBrush(
                isLight
                    ? Color.FromArgb(19, 15, 23, 42)
                    : Color.FromArgb(19, 255, 255, 255));
        }

        int activeIndex = (int)activeTab;

        for (int i = 0; i < Tabs.Length; i++)
        {
            bool selected = i == activeIndex;
            double opacity = selected ? 1.0 : 0.60;
            _icons[i].StrokeBrush = palette.OnSurfaceBrush;
            _icons[i].Opacity = opacity;
            _labels[i].Foreground = palette.OnSurfaceBrush;
            _labels[i].Opacity = opacity;
            _labels[i].Text = i < titles.Length ? titles[i] : Tabs[i].Tab.ToString();
        }

        double targetX = activeIndex * CurrentSlotWidth;

        if (!_hasSelection || !_uiSettings.AnimationsEnabled)
        {
            _motionTimer.Stop();
            ResetIconTransforms();
            CapsuleTranslate.X = targetX;
            _hasSelection = true;
            _lastSelected = activeTab;
        }
        else if (_lastSelected != activeTab)
        {
            var slide = new DoubleAnimation
            {
                To = targetX,
                Duration = MotionHelper.PillDuration,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(slide, CapsuleTranslate);
            Storyboard.SetTargetProperty(slide, "X");
            var sb = new Storyboard();
            sb.Children.Add(slide);
            sb.Begin();

            StartIconMotion(activeTab);
            _lastSelected = activeTab;
        }
    }

    private void StartIconMotion(AppTab tab)
    {
        ResetIconTransforms();
        _animatedTab = tab;
        _motionStart = DateTimeOffset.UtcNow;
        _motionTimer.Start();
    }

    private void OnMotionTick(object? sender, object e)
    {
        double elapsed = (DateTimeOffset.UtcNow - _motionStart).TotalSeconds;
        if (elapsed >= 0.78)
        {
            _motionTimer.Stop();
            ResetIconTransforms();
            return;
        }

        int idx = (int)_animatedTab;
        var tf = _iconTransforms[idx];

        switch (_animatedTab)
        {
            case AppTab.Home:
                tf.TranslateY = Curve(elapsed, (0, 0), (0.08, 1), (0.23, -10.0 / 3), (0.42, 2.0 / 3), (0.59, -1.0 / 3), (0.74, 0));
                tf.ScaleX = Curve(elapsed, (0, 1), (0.08, 1.12), (0.23, 0.96), (0.42, 1.04), (0.74, 1));
                tf.ScaleY = Curve(elapsed, (0, 1), (0.08, 0.83), (0.23, 1.08), (0.42, 0.96), (0.74, 1));
                break;

            case AppTab.Clipboard:
                tf.TranslateY = Curve(elapsed, (0, 0), (0.17, -11.0 / 3), (0.35, 0.5), (0.50, -2.0 / 3), (0.72, 0));
                tf.Rotation = Curve(elapsed, (0, 0), (0.15, 8), (0.34, -4), (0.51, 1.5), (0.72, 0));
                break;

            case AppTab.Files:
                _folderLip.TranslateY = Curve(elapsed, (0, 0), (0.18, 2), (0.35, -2.0 / 3), (0.53, 1.0 / 3), (0.72, 0)) * 24 / _icons[idx].Height;
                _folderLip.ScaleX = Curve(elapsed, (0, 1), (0.18, 1.06), (0.35, 0.98), (0.72, 1));
                break;

            case AppTab.Photos:
                tf.Rotation = Curve(elapsed, (0, 0), (0.16, -10), (0.34, 6), (0.51, -2), (0.72, 0));
                double s = Curve(elapsed, (0, 1), (0.12, 0.90), (0.30, 1.09), (0.49, 0.98), (0.72, 1));
                tf.ScaleX = s;
                tf.ScaleY = s;
                break;

            case AppTab.More:
                for (int i = 0; i < _dots.Length; i++)
                    _dots[i].Y = Curve(elapsed - i * 0.085, (0, 0), (0.13, -3), (0.28, 0.5), (0.40, 0)) * 24 / _icons[idx].Height;
                break;
        }
    }

    private void ResetIconTransforms()
    {
        _folderLip.TranslateY = 0;
        _folderLip.ScaleX = 1;
        foreach (var dot in _dots) dot.Y = 0;
        foreach (var tf in _iconTransforms)
        {
            tf.TranslateX = 0;
            tf.TranslateY = 0;
            tf.ScaleX = 1;
            tf.ScaleY = 1;
            tf.Rotation = 0;
        }
    }

    private static double Curve(double time, params (double T, double V)[] frames)
    {
        if (time <= frames[0].T) return frames[0].V;
        for (int i = 0; i < frames.Length - 1; i++)
        {
            var left = frames[i];
            var right = frames[i + 1];
            if (time <= right.T)
            {
                double fraction = (time - left.T) / (right.T - left.T);
                return left.V + (right.V - left.V) * (1.0 - Math.Cos(Math.PI * fraction)) / 2.0;
            }
        }
        return frames[^1].V;
    }
}

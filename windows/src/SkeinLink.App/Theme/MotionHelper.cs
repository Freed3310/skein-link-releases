using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace SkeinLink.App.Theme;

public static class MotionHelper
{
    public static readonly TimeSpan PageDuration = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan PanelDuration = TimeSpan.FromMilliseconds(220);
    public static readonly TimeSpan PanelExitDuration = TimeSpan.FromMilliseconds(160);
    public static readonly TimeSpan ScrimDuration = TimeSpan.FromMilliseconds(180);
    public static readonly TimeSpan PillDuration = TimeSpan.FromMilliseconds(240);

    public static void AttachPageEntrance(FrameworkElement element)
    {
        var transform = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        element.RenderTransform = transform;
        element.Opacity = 0;
        transform.Y = 5;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var op = new DoubleAnimation { From = 0, To = 1, Duration = PageDuration, EasingFunction = ease };
        var mv = new DoubleAnimation { From = 5, To = 0, Duration = PageDuration, EasingFunction = ease };
        Storyboard.SetTarget(op, element);
        Storyboard.SetTargetProperty(op, "Opacity");
        Storyboard.SetTarget(mv, transform);
        Storyboard.SetTargetProperty(mv, "Y");
        var sb = new Storyboard();
        sb.Children.Add(op);
        sb.Children.Add(mv);
        sb.Begin();
    }

    public static void AttachSheetEntrance(FrameworkElement sheet, FrameworkElement scrim)
    {
        var transform = sheet.RenderTransform as TranslateTransform ?? new TranslateTransform();
        sheet.RenderTransform = transform;
        sheet.Opacity = 0;
        transform.Y = 18;
        scrim.Opacity = 0;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sheetOp = new DoubleAnimation { From = 0, To = 1, Duration = PanelDuration, EasingFunction = ease };
        var sheetY = new DoubleAnimation { From = 18, To = 0, Duration = PanelDuration, EasingFunction = ease };
        var scrimOp = new DoubleAnimation { From = 0, To = 1, Duration = ScrimDuration, EasingFunction = ease };
        Storyboard.SetTarget(sheetOp, sheet);
        Storyboard.SetTargetProperty(sheetOp, "Opacity");
        Storyboard.SetTarget(sheetY, transform);
        Storyboard.SetTargetProperty(sheetY, "Y");
        Storyboard.SetTarget(scrimOp, scrim);
        Storyboard.SetTargetProperty(scrimOp, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(sheetOp);
        sb.Children.Add(sheetY);
        sb.Children.Add(scrimOp);
        sb.Begin();
    }

    public static void ResizeSheet(FrameworkElement sheet, FrameworkElement content, double previousHeight)
    {
        sheet.UpdateLayout();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var height = new DoubleAnimation
        {
            From = previousHeight, To = sheet.ActualHeight, Duration = PanelDuration,
            EnableDependentAnimation = true, EasingFunction = ease, FillBehavior = FillBehavior.Stop
        };
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = PageDuration, EasingFunction = ease };
        Storyboard.SetTarget(height, sheet);
        Storyboard.SetTargetProperty(height, "Height");
        Storyboard.SetTarget(fade, content);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var transition = new Storyboard();
        transition.Children.Add(height);
        transition.Children.Add(fade);
        transition.Begin();
    }

    public static void AttachSheetExit(FrameworkElement sheet, FrameworkElement scrim, Action onCompleted)
    {
        var transform = sheet.RenderTransform as TranslateTransform ?? new TranslateTransform();
        sheet.RenderTransform = transform;

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var sheetOp = new DoubleAnimation { To = 0, Duration = PanelExitDuration, EasingFunction = ease };
        var sheetY = new DoubleAnimation { To = 14, Duration = PanelExitDuration, EasingFunction = ease };
        var scrimOp = new DoubleAnimation { To = 0, Duration = PanelExitDuration, EasingFunction = ease };
        Storyboard.SetTarget(sheetOp, sheet);
        Storyboard.SetTargetProperty(sheetOp, "Opacity");
        Storyboard.SetTarget(sheetY, transform);
        Storyboard.SetTargetProperty(sheetY, "Y");
        Storyboard.SetTarget(scrimOp, scrim);
        Storyboard.SetTargetProperty(scrimOp, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(sheetOp);
        sb.Children.Add(sheetY);
        sb.Children.Add(scrimOp);
        sb.Completed += (_, _) => onCompleted();
        sb.Begin();
    }

    public static void AttachScaleIn(FrameworkElement element, double fromScale = 0.9)
    {
        var transform = element.RenderTransform as ScaleTransform ?? new ScaleTransform();
        element.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        element.RenderTransform = transform;
        transform.ScaleX = fromScale;
        transform.ScaleY = fromScale;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sx = new DoubleAnimation { From = fromScale, To = 1, Duration = PanelDuration, EasingFunction = ease };
        var sy = new DoubleAnimation { From = fromScale, To = 1, Duration = PanelDuration, EasingFunction = ease };
        var op = new DoubleAnimation { From = 0.4, To = 1, Duration = PanelDuration, EasingFunction = ease };
        Storyboard.SetTarget(sx, transform);
        Storyboard.SetTargetProperty(sx, "ScaleX");
        Storyboard.SetTarget(sy, transform);
        Storyboard.SetTargetProperty(sy, "ScaleY");
        Storyboard.SetTarget(op, element);
        Storyboard.SetTargetProperty(op, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(sx);
        sb.Children.Add(sy);
        sb.Children.Add(op);
        sb.Begin();
    }

    public static void AnimateOpacity(UIElement target, double toOpacity, TimeSpan duration)
    {
        var anim = new DoubleAnimation
        {
            To = toOpacity,
            Duration = duration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(anim);
        sb.Begin();
    }
}

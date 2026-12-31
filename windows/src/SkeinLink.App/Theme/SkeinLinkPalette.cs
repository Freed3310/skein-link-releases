using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace SkeinLink.App.Theme;

public sealed record SkeinLinkColorSet(
    Color BackdropTop,
    Color BackdropMiddle,
    Color BackdropBottom,
    Color BackdropGlowStart,
    Color BackdropGlowEnd,
    Color GlassBorder,
    Color SurfaceFill,
    Color SurfaceStroke,
    Color OnSurface,
    Color OnSurfaceMuted,
    Color PrimaryActionFill,
    Color PrimaryActionLabel,
    Color SelectionInk,
    Color DangerInk,
    Color BrandInk,
    Color BrandTeal,
    Color BrandIndigo)
{
    public SolidColorBrush GlassBorderBrush => new(GlassBorder);
    public SolidColorBrush DividerBrush => new(Color.FromArgb(5, OnSurface.R, OnSurface.G, OnSurface.B));
    public SolidColorBrush SurfaceFillBrush => new(SurfaceFill);
    public SolidColorBrush SurfaceStrokeBrush => new(SurfaceStroke);
    public SolidColorBrush OnSurfaceBrush => new(OnSurface);
    public SolidColorBrush OnSurfaceMutedBrush => new(OnSurfaceMuted);
    public SolidColorBrush PrimaryActionFillBrush => new(PrimaryActionFill);
    public SolidColorBrush PrimaryActionLabelBrush => new(PrimaryActionLabel);
    public SolidColorBrush SelectionInkBrush => new(SelectionInk);
    public SolidColorBrush DangerInkBrush => new(DangerInk);
    public SolidColorBrush BrandInkBrush => new(BrandInk);

    public LinearGradientBrush BackdropGradientBrush => new()
    {
        StartPoint = new Windows.Foundation.Point(0, 0),
        EndPoint = new Windows.Foundation.Point(1, 1),
        GradientStops =
        {
            new GradientStop { Color = BackdropTop, Offset = 0.0 },
            new GradientStop { Color = BackdropMiddle, Offset = 0.5 },
            new GradientStop { Color = BackdropBottom, Offset = 1.0 },
        }
    };

    public void ApplyBackdrop(Grid root, Border startLayer, Border endLayer)
    {
        root.Background = BackdropGradientBrush;
        startLayer.Background = new RadialGradientBrush
        {
            Center = new Windows.Foundation.Point(1, 0),
            GradientOrigin = new Windows.Foundation.Point(1, 0),
            RadiusX = 0.85,
            RadiusY = 0.85,
            GradientStops =
            {
                new GradientStop { Color = BackdropGlowStart, Offset = 0 },
                new GradientStop { Color = Color.FromArgb(0, BackdropGlowStart.R, BackdropGlowStart.G, BackdropGlowStart.B), Offset = 1 }
            }
        };
        endLayer.Background = new RadialGradientBrush
        {
            Center = new Windows.Foundation.Point(0.5, 1),
            GradientOrigin = new Windows.Foundation.Point(0.5, 1),
            RadiusX = 0.9,
            RadiusY = 0.9,
            GradientStops =
            {
                new GradientStop { Color = BackdropGlowEnd, Offset = 0 },
                new GradientStop { Color = Color.FromArgb(0, BackdropGlowEnd.R, BackdropGlowEnd.G, BackdropGlowEnd.B), Offset = 1 }
            }
        };
    }

    public LinearGradientBrush BrandAccentBrush => new()
    {
        StartPoint = new Windows.Foundation.Point(0, 0),
        EndPoint = new Windows.Foundation.Point(1, 1),
        GradientStops =
        {
            new GradientStop { Color = BrandTeal, Offset = 0.0 },
            new GradientStop { Color = BrandIndigo, Offset = 1.0 },
        }
    };
}

public static class SkeinLinkPalette
{
    public static readonly SkeinLinkColorSet Light = new(
        BackdropTop: Color.FromArgb(255, 0xF7, 0xF8, 0xFB),
        BackdropMiddle: Color.FromArgb(255, 0xEE, 0xF2, 0xF7),
        BackdropBottom: Color.FromArgb(255, 0xE8, 0xED, 0xF5),
        BackdropGlowStart: Color.FromArgb(41, 45, 212, 191),
        BackdropGlowEnd: Color.FromArgb(36, 129, 140, 248),
        GlassBorder: Color.FromArgb(35, 15, 23, 42),
        SurfaceFill: Color.FromArgb(9, 15, 23, 42),
        SurfaceStroke: Color.FromArgb(13, 15, 23, 42),
        OnSurface: Color.FromArgb(255, 15, 23, 42),
        OnSurfaceMuted: Color.FromArgb(170, 15, 23, 42),
        PrimaryActionFill: Color.FromArgb(255, 15, 23, 42),
        PrimaryActionLabel: Color.FromArgb(255, 255, 255, 255),
        SelectionInk: Color.FromArgb(255, 0x4A, 0x78, 0xC8),
        DangerInk: Color.FromArgb(255, 0xC6, 0x28, 0x28),
        BrandInk: Color.FromArgb(255, 0x25, 0x63, 0xEB),
        BrandTeal: Color.FromArgb(255, 0x5E, 0xEA, 0xD4),
        BrandIndigo: Color.FromArgb(255, 0x81, 0x8C, 0xF8));

    public static readonly SkeinLinkColorSet Dark = new(
        BackdropTop: Color.FromArgb(255, 33, 20, 41),
        BackdropMiddle: Color.FromArgb(255, 13, 43, 59),
        BackdropBottom: Color.FromArgb(255, 15, 20, 51),
        BackdropGlowStart: Color.FromArgb(46, 0x5E, 0xEA, 0xD4),
        BackdropGlowEnd: Color.FromArgb(61, 0x81, 0x8C, 0xF8),
        GlassBorder: Color.FromArgb(64, 255, 255, 255),
        SurfaceFill: Color.FromArgb(18, 255, 255, 255),
        SurfaceStroke: Color.FromArgb(31, 255, 255, 255),
        OnSurface: Color.FromArgb(255, 255, 255, 255),
        OnSurfaceMuted: Color.FromArgb(180, 255, 255, 255),
        PrimaryActionFill: Color.FromArgb(255, 255, 255, 255),
        PrimaryActionLabel: Color.FromArgb(255, 20, 23, 38),
        SelectionInk: Color.FromArgb(255, 0x5E, 0xEA, 0xD4),
        DangerInk: Color.FromArgb(255, 255, 158, 166),
        BrandInk: Color.FromArgb(255, 0x5E, 0xEA, 0xD4),
        BrandTeal: Color.FromArgb(255, 0x5E, 0xEA, 0xD4),
        BrandIndigo: Color.FromArgb(255, 0x81, 0x8C, 0xF8));

    public static void ApplyDialog(ContentDialog dialog, ElementTheme theme)
    {
        var palette = ForTheme(theme);
        dialog.RequestedTheme = theme;
        dialog.Background = new SolidColorBrush(palette.BackdropMiddle);
        dialog.Foreground = palette.OnSurfaceBrush;
        dialog.CornerRadius = new CornerRadius(19);
        dialog.Resources["ContentDialogBackground"] = dialog.Background;
        dialog.Resources["ContentDialogTopOverlay"] = dialog.Background;
        dialog.Resources["ContentDialogBorderBrush"] = palette.SurfaceStrokeBrush;
        dialog.Resources["OverlayCornerRadius"] = dialog.CornerRadius;
    }

    public static void ApplyDialogButtons(ContentDialog dialog, bool destructive)
    {
        var palette = ForTheme(dialog.RequestedTheme);
        Style ButtonStyle(Brush fill, Brush ink) => new(typeof(Button))
        {
            BasedOn = (Style)Application.Current.Resources["MacPrimaryButtonStyle"],
            Setters =
            {
                new Setter(Control.BackgroundProperty, fill),
                new Setter(Control.ForegroundProperty, ink),
                new Setter(FrameworkElement.MinHeightProperty, 36d),
                new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch)
            }
        };
        dialog.PrimaryButtonStyle = ButtonStyle(palette.SurfaceFillBrush, palette.OnSurfaceBrush);
        if (destructive)
        {
            var danger = palette.DangerInk;
            dialog.SecondaryButtonStyle = ButtonStyle(
                new SolidColorBrush(Color.FromArgb(36, danger.R, danger.G, danger.B)), palette.DangerInkBrush);
        }
        else
        {
            dialog.SecondaryButtonStyle = ButtonStyle(palette.PrimaryActionFillBrush, palette.PrimaryActionLabelBrush);
        }
    }

    public static SkeinLinkColorSet ForTheme(ElementTheme theme) =>
        theme == ElementTheme.Light ? Light : Dark;
}

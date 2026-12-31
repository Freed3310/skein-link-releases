using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SkeinLink.App.Theme;
using Windows.UI;

namespace SkeinLink.App.UI.Views;

public sealed partial class PlaceholderTabView : UserControl
{
    public PlaceholderTabView() => InitializeComponent();

    public void Update(string iconName, string title, string subtitle, string emptyTitle, string emptyDetail, ElementTheme theme)
    {
        var palette = SkeinLinkPalette.ForTheme(theme);
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        HeaderTitle.Text = title;
        HeaderTitle.Foreground = palette.OnSurfaceBrush;
        HeaderSubtitle.Text = subtitle;
        HeaderSubtitle.Foreground = muted;
        EmptyCard.Background = palette.SurfaceFillBrush;
        EmptyCard.BorderBrush = palette.SurfaceStrokeBrush;
        TabIcon.IconName = iconName;
        TabIcon.StrokeBrush = muted;
        EmptyTitle.Text = emptyTitle;
        EmptyTitle.Foreground = palette.OnSurfaceBrush;
        EmptyDetail.Text = emptyDetail;
        EmptyDetail.Foreground = muted;
    }

    public void PlayEntrance() => MotionHelper.AttachPageEntrance(ContentHost);
}

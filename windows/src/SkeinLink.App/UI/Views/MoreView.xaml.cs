using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.Transports;
using Windows.UI;

namespace SkeinLink.App.UI.Views;

public enum MoreAction
{
    Device,
    Tools,
    Contacts,
    Messages,
    Notifications,
    Sync,
    Settings
}

public sealed partial class MoreView : UserControl
{
    private string _lastRenderKey = string.Empty;

    public event Action<MoreAction>? ActionSelected;

    public MoreView()
    {
        InitializeComponent();
    }

    public void PlayEntrance() => MotionHelper.AttachPageEntrance(ContentStack);

    public void Update(SkeinLinkHost host, Strings s, ElementTheme theme)
    {
        string key = $"{(int)s.Language}|{(int)theme}|{host.AndroidDeviceName}|{host.FocusMode.IsActive}";
        if (key == _lastRenderKey) return;
        _lastRenderKey = key;

        var palette = SkeinLinkPalette.ForTheme(theme);
        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var faint = new SolidColorBrush(Color.FromArgb(115, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var divider = palette.DividerBrush;

        HeaderTitle.Text = s.MoreTitle;
        HeaderTitle.Foreground = palette.OnSurfaceBrush;
        HeaderSubtitle.Text = s.MoreSubtitle;
        HeaderSubtitle.Foreground = muted;

        GroupCard.Background = palette.SurfaceFillBrush;
        GroupCard.BorderBrush = palette.SurfaceStrokeBrush;

        (MoreAction Action, string Icon, string Title, string Detail)[] rows =
        [
            (MoreAction.Device, "more-android", s.YourAndroid, host.AndroidDeviceName),
            (MoreAction.Tools, "grid", s.ToolsTitle, s.ToolsRowDetail),
            (MoreAction.Contacts, "people", s.ContactsTitle, s.ContactsDetail),
            (MoreAction.Messages, "message", s.MessagesTitle, s.MessagesDetail),
            (MoreAction.Notifications, "bell", s.NotificationsTitle, s.NotificationsDetail),
            (MoreAction.Sync, "sync", s.SyncTitle, host.FocusMode.IsActive ? s.FocusPausedSyncSummary : s.SecSyncDetail),
            (MoreAction.Settings, "gear", s.Settings, s.SettingsRowDetail),
        ];

        RowsPanel.Children.Clear();
        for (int i = 0; i < rows.Length; i++)
        {
            var (action, iconName, title, detail) = rows[i];
            if (i > 0)
            {
                RowsPanel.Children.Add(new Rectangle { Height = 1, Fill = divider });
            }

            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new SkeinIcon { IconName = iconName, Width = 23, Height = 23, StrokeBrush = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(icon, 0);

            var textStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush });
            textStack.Children.Add(new TextBlock { Text = detail, FontSize = 10, Foreground = muted });
            Grid.SetColumn(textStack, 1);

            var chevron = new SkeinIcon { IconName = "next", Width = 11, Height = 11, StrokeBrush = faint, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(chevron, 2);

            grid.Children.Add(icon);
            grid.Children.Add(textStack);
            grid.Children.Add(chevron);

            var radius = i == 0 ? new CornerRadius(14, 14, 0, 0)
                : i == rows.Length - 1 ? new CornerRadius(0, 0, 14, 14)
                : new CornerRadius(0);

            var btn = new Button
            {
                Content = grid,
                Style = surfaceStyle,
                CornerRadius = radius,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(13, 12, 13, 12),
                MinHeight = 58
            };
            btn.Click += (_, _) => ActionSelected?.Invoke(action);
            RowsPanel.Children.Add(btn);
        }
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.Core.Files;
using SkeinLink.Transports;
using Windows.UI;

namespace SkeinLink.App.UI.Views;

public sealed partial class FilesView : UserControl
{
    public event Action? SendFileRequested;
    public event Action? BrowsePhoneRequested;
    public event Action<FileTransferItem>? TransferSelected;
    public event Action<string>? PauseRequested;
    public event Action<string>? ResumeRequested;
    public event Action<string>? CancelRequested;
    public event Action? ClearRequested;

    private string _lastSignature = string.Empty;

    public FilesView()
    {
        InitializeComponent();
    }

    public void PlayEntrance() => MotionHelper.AttachPageEntrance(ContentStack);

    public void Update(SkeinLinkHost host, Strings s, ElementTheme theme)
    {
        var palette = SkeinLinkPalette.ForTheme(theme);
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var faint = new SolidColorBrush(Color.FromArgb(120, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var divider = palette.DividerBrush;
        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;

        PageTitle.Text = s.FilesTitle;
        PageTitle.Foreground = palette.OnSurfaceBrush;
        PageSubtitle.Text = s.FilesSubtitle;
        PageSubtitle.Foreground = muted;

        ComposeButton.Background = palette.SurfaceFillBrush;
        ComposeButton.BorderBrush = palette.SurfaceStrokeBrush;
        ComposeButton.BorderThickness = new Thickness(1);
        ComposeButton.IsEnabled = host.IsPaired;
        ComposeIcon.StrokeBrush = palette.OnSurfaceBrush;
        ToolTipService.SetToolTip(ComposeButton, s.SendFileTitle);

        var items = host.FileTransfers.Items;
        bool hasFinished = items.Any(i => !i.State.IsUnfinished());
        ClearButtonText.Text = s.ClipboardClear;
        ClearButtonText.Foreground = hasFinished ? palette.OnSurfaceBrush : faint;
        ClearButton.IsEnabled = hasFinished;

        ListCard.Background = palette.SurfaceFillBrush;
        ListCard.BorderBrush = palette.SurfaceStrokeBrush;

        EmptyIconBadge.Background = palette.SurfaceFillBrush;
        EmptyIcon.StrokeBrush = muted;
        EmptyTitle.Text = s.NoTransfersYet;
        EmptyTitle.Foreground = palette.OnSurfaceBrush;
        EmptyDetail.Text = s.NoTransfersDetail;
        EmptyDetail.Foreground = muted;
        EmptyStatePanel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        long queued = host.FileTransfers.QueuedBytes;
        if (queued > 0)
        {
            QueuedBytesText.Visibility = Visibility.Visible;
            QueuedBytesText.Text = s.LocalCopiesInQueue(FileSizeFormatter.Format(queued));
            QueuedBytesText.Foreground = muted;
        }
        else
        {
            QueuedBytesText.Visibility = Visibility.Collapsed;
        }

        string sig = $"{theme}|{s.Language}|{host.AndroidDeviceName}|{host.IsPaired}|" +
                     string.Join(";", items.Select(i => $"{i.Id}:{i.LocalPath}:{i.MimeType}:{i.State}:{(int)(i.Progress * 100)}:{i.RetainedBytes}"));
        if (sig == _lastSignature) return;
        _lastSignature = sig;

        ListPanel.Children.Clear();

        var phoneRow = new Grid { ColumnSpacing = 11, MinHeight = 40 };
        phoneRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        phoneRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        phoneRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var folderBadge = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(12),
            Child = new SkeinIcon
            {
                IconName = "folder",
                Width = 19,
                Height = 19,
                StrokeBrush = palette.OnSurfaceBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        var phoneText = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        phoneText.Children.Add(new TextBlock
        {
            Text = s.FilesOnAndroidTitle,
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = palette.OnSurfaceBrush
        });
        bool bleOnly = !host.HasBulkConnection && host.ActiveTransportId == SkeinLink.Core.Settings.TransportPriorityDefaults.Ble;
        phoneText.Children.Add(new TextBlock
        {
            Text = bleOnly ? s.BulkTransportRequiredTitle : s.BrowseFoldersOn(host.AndroidDeviceName),
            FontSize = 10,
            Foreground = bleOnly ? palette.BrandInkBrush : muted,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var phoneChevron = new SkeinIcon { IconName = "next", Width = 11, Height = 11, StrokeBrush = faint, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(folderBadge, 0);
        Grid.SetColumn(phoneText, 1);
        Grid.SetColumn(phoneChevron, 2);
        phoneRow.Children.Add(folderBadge);
        phoneRow.Children.Add(phoneText);
        phoneRow.Children.Add(phoneChevron);

        var phoneBtn = new Button
        {
            Style = surfaceStyle,
            Content = phoneRow,
            CornerRadius = items.Count == 0 ? new CornerRadius(15) : new CornerRadius(15, 15, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(13, 7, 13, 7),
            IsEnabled = host.IsPaired
        };
        phoneBtn.Click += (_, _) => BrowsePhoneRequested?.Invoke();
        ListPanel.Children.Add(phoneBtn);

        for (int idx = 0; idx < items.Count; idx++)
        {
            var item = items[idx];
            bool isLast = idx == items.Count - 1;
            ListPanel.Children.Add(new Rectangle { Height = 1, Fill = divider });
            ListPanel.Children.Add(BuildTransferRow(item, isLast, s, palette, muted, faint, surfaceStyle));
        }
    }

    private UIElement BuildTransferRow(
        FileTransferItem item,
        bool isLast,
        Strings s,
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        SolidColorBrush faint,
        Style? surfaceStyle)
    {
        var outer = new Grid();
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var rowGrid = new Grid { ColumnSpacing = 11, MinHeight = 40 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badge = LocalPreview.ForFile(item.State == FileTransferState.Completed ? item.LocalPath : null,
            item.MimeType, palette, 44);

        var textStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = item.FileName,
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = palette.OnSurfaceBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        });
        textStack.Children.Add(new TextBlock
        {
            Text = s.TransferStatusText(item),
            FontSize = 10,
            Foreground = item.State == FileTransferState.Failed ? palette.DangerInkBrush : muted,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        });

        if (item.State is FileTransferState.InProgress or FileTransferState.Queued or FileTransferState.Paused)
        {
            double clamped = double.IsFinite(item.Progress) ? Math.Clamp(item.Progress, 0, 1) : 0;
            var track = new Border
            {
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(0, 3, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(28, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B))
            };
            var fill = new Border
            {
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = Math.Max(4, clamped * 220),
                Background = palette.BrandInkBrush
            };
            track.Child = fill;
            textStack.Children.Add(track);
        }

        var chevron = new SkeinIcon { IconName = "next", Width = 11, Height = 11, StrokeBrush = faint, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(badge, 0);
        Grid.SetColumn(textStack, 1);
        Grid.SetColumn(chevron, 2);
        rowGrid.Children.Add(badge);
        rowGrid.Children.Add(textStack);
        rowGrid.Children.Add(chevron);

        var openBtn = new Button
        {
            Style = surfaceStyle,
            Content = rowGrid,
            CornerRadius = isLast ? new CornerRadius(0, 0, 15, 15) : new CornerRadius(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(13)
        };
        openBtn.Click += (_, _) => TransferSelected?.Invoke(item);
        Grid.SetColumn(openBtn, 0);
        outer.Children.Add(openBtn);

        bool canPauseOrResume = item.State is FileTransferState.Waiting or FileTransferState.InProgress or FileTransferState.Queued or FileTransferState.Paused
                                || (item.State == FileTransferState.Failed && item.RetainedBytes.HasValue);
        bool canCancel = item.State.IsUnfinished() || (item.State == FileTransferState.Failed && item.RetainedBytes.HasValue);

        if (canPauseOrResume || canCancel)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            if (canPauseOrResume)
            {
                bool resumes = item.State is FileTransferState.Paused or FileTransferState.Failed;
                var btn = new Button
                {
                    Style = surfaceStyle,
                    Width = 30,
                    Height = 30,
                    CornerRadius = new CornerRadius(8),
                    Content = new SkeinIcon { IconName = resumes ? "play-fill" : "pause-fill", Width = 12, Height = 12, StrokeBrush = palette.OnSurfaceBrush }
                };
                ToolTipService.SetToolTip(btn, resumes ? s.ResumeLabel : s.PauseLabel);
                btn.Click += (_, _) => { if (resumes) ResumeRequested?.Invoke(item.Id); else PauseRequested?.Invoke(item.Id); };
                actions.Children.Add(btn);
            }
            if (canCancel)
            {
                var btn = new Button
                {
                    Style = surfaceStyle,
                    Width = 30,
                    Height = 30,
                    CornerRadius = new CornerRadius(8),
                    Content = new SkeinIcon { IconName = "close", Width = 12, Height = 12, StrokeBrush = palette.OnSurfaceBrush }
                };
                ToolTipService.SetToolTip(btn, s.Cancel);
                btn.Click += (_, _) => CancelRequested?.Invoke(item.Id);
                actions.Children.Add(btn);
            }
            Grid.SetColumn(actions, 1);
            outer.Children.Add(actions);
        }

        return outer;
    }

    private void ComposeButton_Click(object sender, RoutedEventArgs e) => SendFileRequested?.Invoke();
    private void ClearButton_Click(object sender, RoutedEventArgs e) => ClearRequested?.Invoke();
}

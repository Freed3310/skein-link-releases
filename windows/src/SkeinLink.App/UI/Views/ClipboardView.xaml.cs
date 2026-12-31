using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.Core.Clipboard;
using SkeinLink.Transports;
using Windows.Foundation;
using Windows.UI;

namespace SkeinLink.App.UI.Views;

public sealed partial class ClipboardView : UserControl
{
    private static readonly TimeSpan HoverDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan PressDuration = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan PanelDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan FocusDuration = TimeSpan.FromMilliseconds(160);

    private SkeinLinkHost? _host;
    private Strings _strings = new(SkeinLink.Core.Settings.AppLanguage.Ru);
    private ElementTheme _theme = ElementTheme.Dark;
    private string _query = string.Empty;
    private string _lastRenderSignature = string.Empty;
    private string? _lastPinnedEventId;
    private bool _searchFocused;
    private bool _searchHovered;
    private bool _hadPinnedGroup;
    private bool _hadRecentGroup;

    private readonly HashSet<string> _expandedIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _collapsedHeights = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FrameworkElement> _rowElements = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SkeinIcon> _pinIcons = new(StringComparer.Ordinal);

    public event Action<string>? ToastRequested;

    public ClipboardView()
    {
        InitializeComponent();
    }

    public void PlayEntrance() => MotionHelper.AttachPageEntrance(ContentStack);

    public void Update(SkeinLinkHost host, Strings s, ElementTheme theme)
    {
        _host = host;
        _strings = s;
        _theme = theme;

        var sig = ComputeSignature(host, s, theme);
        if (sig == _lastRenderSignature)
        {
            return;
        }
        Render(animateChanges: !string.IsNullOrEmpty(_lastRenderSignature));
    }

    private string ComputeSignature(SkeinLinkHost host, Strings s, ElementTheme theme)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append((int)theme).Append('|').Append((int)s.Language).Append('|')
          .Append(_query).Append('|')
          .Append(host.AndroidDeviceName).Append('|')
          .Append(host.MachineName).Append('|')
          .Append(host.ClipboardHistory.CanClear).Append('|');
        foreach (var e in host.ClipboardHistory.Entries)
        {
            sb.Append(e.EventId).Append(':')
              .Append(e.IsPinned ? 1 : 0).Append(':')
              .Append(e.Timestamp).Append(':')
              .Append((int)e.Source).Append(':')
              .Append(e.Text.Length).Append(':')
              .Append(e.ImageDigest ?? string.Empty).Append(';');
        }
        return sb.ToString();
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (_host is null) return;
        bool keptPins = _host.ClearClipboardHistory();
        if (keptPins)
        {
            ToastRequested?.Invoke(_strings.ClipboardClearedKeptPinsToast);
        }
        Render(animateChanges: true);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _query = SearchBox.Text;
        SearchClearButton.Visibility = string.IsNullOrEmpty(_query) ? Visibility.Collapsed : Visibility.Visible;
        Render(animateChanges: false);
    }

    private void SearchClearButton_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        _searchFocused = true;
        MotionHelper.AnimateOpacity(SearchFocusRing, 1.0, FocusDuration);
        MotionHelper.AnimateOpacity(SearchHoverBg, 0.0, FocusDuration);
    }

    private void SearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _searchFocused = false;
        MotionHelper.AnimateOpacity(SearchFocusRing, 0.0, FocusDuration);
        if (_searchHovered) MotionHelper.AnimateOpacity(SearchHoverBg, 0.04, HoverDuration);
    }

    private void SearchContainer_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _searchHovered = true;
        if (!_searchFocused) MotionHelper.AnimateOpacity(SearchHoverBg, 0.04, HoverDuration);
    }

    private void SearchContainer_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _searchHovered = false;
        MotionHelper.AnimateOpacity(SearchHoverBg, 0.0, HoverDuration);
    }

    private void Render(bool animateChanges)
    {
        if (_host is null) return;
        _lastRenderSignature = ComputeSignature(_host, _strings, _theme);

        var oldPositions = new Dictionary<string, double>(StringComparer.Ordinal);
        if (animateChanges && GroupsPanel.Visibility == Visibility.Visible)
        {
            foreach (var (id, elem) in _rowElements)
            {
                try
                {
                    var pt = elem.TransformToVisual(GroupsPanel).TransformPoint(new Point(0, 0));
                    oldPositions[id] = pt.Y;
                }
                catch
                {
                }
            }
        }

        var palette = SkeinLinkPalette.ForTheme(_theme);
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var divider = palette.DividerBrush;
        var pinBg = new SolidColorBrush(Color.FromArgb(27, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));

        var allEntries = _host.ClipboardHistory.Entries;
        bool hasAny = allEntries.Count > 0;
        bool canClear = _host.ClipboardHistory.CanClear;

        HeaderTitle.Text = _strings.ClipboardTitle;
        HeaderTitle.Foreground = palette.OnSurfaceBrush;

        ClearButton.Visibility = hasAny ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.IsEnabled = canClear;
        ClearButtonText.Text = _strings.ClipboardClear;
        ClearButtonText.Foreground = muted;

        HeaderSubtitle.Visibility = hasAny ? Visibility.Visible : Visibility.Collapsed;
        HeaderSubtitle.Text = _strings.ClipboardSubtitle;
        HeaderSubtitle.Foreground = muted;

        SearchContainer.Visibility = hasAny || !string.IsNullOrEmpty(_query) ? Visibility.Visible : Visibility.Collapsed;
        SearchSurface.Background = palette.SurfaceFillBrush;
        SearchSurface.BorderBrush = palette.SurfaceStrokeBrush;
        SearchHoverBg.Background = palette.OnSurfaceBrush;
        SearchFocusRing.BorderBrush = palette.SelectionInkBrush;
        SearchIcon.StrokeBrush = muted;
        SearchClearIcon.StrokeBrush = muted;
        SearchBox.PlaceholderText = _strings.ClipboardSearch;
        SearchBox.Foreground = palette.OnSurfaceBrush;
        SearchClearButton.Visibility = string.IsNullOrEmpty(_query) ? Visibility.Collapsed : Visibility.Visible;

        var filtered = string.IsNullOrWhiteSpace(_query)
            ? allEntries
            : allEntries.Where(entry =>
            {
                var kindLabel = _strings.KindLabel(entry.ContentKind);
                if (entry.IsOneTimeCode)
                {
                    return kindLabel.Contains(_query, StringComparison.OrdinalIgnoreCase);
                }
                return entry.Text.Contains(_query, StringComparison.OrdinalIgnoreCase) ||
                       kindLabel.Contains(_query, StringComparison.OrdinalIgnoreCase);
            }).ToList();

        if (!hasAny)
        {
            _rowElements.Clear();
            _pinIcons.Clear();
            _hadPinnedGroup = false;
            _hadRecentGroup = false;
            EmptyStatePanel.Visibility = Visibility.Visible;
            GroupsPanel.Visibility = Visibility.Collapsed;
            FooterHintText.Visibility = Visibility.Collapsed;
            EmptyIcon.IconName = "clipboard";
            EmptyIcon.StrokeBrush = muted;
            EmptyTitleText.Text = _strings.ClipboardEmptyTitle;
            EmptyTitleText.Foreground = palette.OnSurfaceBrush;
            EmptyDetailText.Text = _strings.ClipboardEmptyDetail;
            EmptyDetailText.Foreground = muted;
            return;
        }

        if (filtered.Count == 0)
        {
            _rowElements.Clear();
            _pinIcons.Clear();
            _hadPinnedGroup = false;
            _hadRecentGroup = false;
            EmptyStatePanel.Visibility = Visibility.Visible;
            GroupsPanel.Visibility = Visibility.Collapsed;
            FooterHintText.Visibility = Visibility.Collapsed;
            EmptyIcon.IconName = "search";
            EmptyIcon.StrokeBrush = muted;
            EmptyTitleText.Text = _strings.ClipboardNoMatchesTitle;
            EmptyTitleText.Foreground = palette.OnSurfaceBrush;
            EmptyDetailText.Text = _strings.ClipboardNoMatchesDetail;
            EmptyDetailText.Foreground = muted;
            return;
        }

        EmptyStatePanel.Visibility = Visibility.Collapsed;
        GroupsPanel.Visibility = Visibility.Visible;
        FooterHintText.Visibility = Visibility.Visible;
        FooterHintText.Text = _strings.ClipboardHint;
        FooterHintText.Foreground = muted;

        GroupsPanel.Children.Clear();
        _rowElements.Clear();
        _pinIcons.Clear();

        var pinned = filtered.Where(e => e.IsPinned).ToList();
        var recent = filtered.Where(e => !e.IsPinned).ToList();

        if (pinned.Count > 0)
        {
            var group = BuildGroup(_strings.ClipboardPinned, pinned, palette, muted, divider, pinBg);
            if (animateChanges && !_hadPinnedGroup)
            {
                group.Opacity = 0;
                MotionHelper.AnimateOpacity(group, 1.0, PanelDuration);
            }
            GroupsPanel.Children.Add(group);
        }
        if (recent.Count > 0)
        {
            var group = BuildGroup(_strings.ClipboardRecent, recent, palette, muted, divider, pinBg);
            if (animateChanges && !_hadRecentGroup)
            {
                group.Opacity = 0;
                MotionHelper.AnimateOpacity(group, 1.0, PanelDuration);
            }
            GroupsPanel.Children.Add(group);
        }

        _hadPinnedGroup = pinned.Count > 0;
        _hadRecentGroup = recent.Count > 0;

        if (animateChanges)
        {
            GroupsPanel.UpdateLayout();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            foreach (var (id, elem) in _rowElements)
            {
                if (oldPositions.TryGetValue(id, out double oldY))
                {
                    try
                    {
                        double newY = elem.TransformToVisual(GroupsPanel).TransformPoint(new Point(0, 0)).Y;
                        double deltaY = oldY - newY;
                        if (Math.Abs(deltaY) > 1.0)
                        {
                            var tf = new TranslateTransform { Y = deltaY };
                            elem.RenderTransform = tf;
                            var slide = new DoubleAnimation { From = deltaY, To = 0, Duration = PanelDuration, EasingFunction = ease };
                            Storyboard.SetTarget(slide, tf);
                            Storyboard.SetTargetProperty(slide, "Y");
                            var sb = new Storyboard();
                            sb.Children.Add(slide);
                            sb.Begin();
                        }
                    }
                    catch
                    {
                    }
                }
            }

            if (_lastPinnedEventId is not null && _pinIcons.TryGetValue(_lastPinnedEventId, out var pinIcon))
            {
                var scaleTf = new ScaleTransform { ScaleX = 0.78, ScaleY = 0.78 };
                pinIcon.RenderTransformOrigin = new Point(0.5, 0.5);
                pinIcon.RenderTransform = scaleTf;
                var popEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 };
                var sx = new DoubleAnimation { From = 0.78, To = 1.0, Duration = TimeSpan.FromMilliseconds(260), EasingFunction = popEase };
                var sy = new DoubleAnimation { From = 0.78, To = 1.0, Duration = TimeSpan.FromMilliseconds(260), EasingFunction = popEase };
                Storyboard.SetTarget(sx, scaleTf);
                Storyboard.SetTargetProperty(sx, "ScaleX");
                Storyboard.SetTarget(sy, scaleTf);
                Storyboard.SetTargetProperty(sy, "ScaleY");
                var sb = new Storyboard();
                sb.Children.Add(sx);
                sb.Children.Add(sy);
                sb.Begin();
            }
        }
        _lastPinnedEventId = null;
    }

    private StackPanel BuildGroup(
        string title,
        List<ClipboardHistoryEntry> entries,
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        SolidColorBrush divider,
        SolidColorBrush pinBg)
    {
        var section = new StackPanel { Spacing = 9 };
        section.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = muted,
            Margin = new Thickness(2, 0, 0, 0)
        });

        var listStack = new StackPanel();
        for (int i = 0; i < entries.Count; i++)
        {
            if (i > 0)
            {
                listStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
            }
            CornerRadius rowRadius = entries.Count == 1 ? new CornerRadius(13)
                : i == 0 ? new CornerRadius(13, 13, 0, 0)
                : i == entries.Count - 1 ? new CornerRadius(0, 0, 13, 13)
                : new CornerRadius(0);
            listStack.Children.Add(BuildRow(entries[i], rowRadius, palette, muted, pinBg));
        }

        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Background = palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush,
            Child = listStack
        };
        section.Children.Add(card);
        return section;
    }

    private Grid BuildRow(
        ClipboardHistoryEntry entry,
        CornerRadius rowRadius,
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        SolidColorBrush pinBg)
    {
        var host = _host!;
        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;
        var transparentStyle = Application.Current.Resources["MacTransparentButtonStyle"] as Style;
        bool isExpanded = _expandedIds.Contains(entry.EventId);
        bool canExpand = !entry.IsImage && !entry.IsOneTimeCode && (entry.Text.Length > 80 || entry.Text.Contains('\n'));

        var rowGrid = new Grid { MinHeight = 60, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var rowHoverBg = new Border
        {
            Background = palette.OnSurfaceBrush,
            Opacity = 0,
            CornerRadius = rowRadius,
            IsHitTestVisible = false
        };
        Grid.SetColumnSpan(rowHoverBg, 2);
        rowGrid.Children.Add(rowHoverBg);

        bool rowHovered = false;
        rowGrid.PointerEntered += (_, _) =>
        {
            rowHovered = true;
            MotionHelper.AnimateOpacity(rowHoverBg, 0.06, HoverDuration);
        };
        rowGrid.PointerExited += (_, _) =>
        {
            rowHovered = false;
            MotionHelper.AnimateOpacity(rowHoverBg, 0.0, HoverDuration);
        };

        var contentGrid = new Grid { ColumnSpacing = 11 };
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = entry.IsImage ? GridLength.Auto : new GridLength(0) });
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (entry.IsImage)
        {
            var thumbBorder = LocalPreview.ForClipboard(host.ClipboardHistory, entry, palette, 36);
            Grid.SetColumn(thumbBorder, 0);
            contentGrid.Children.Add(thumbBorder);
        }

        var textStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };

        var textClipHost = new Grid { VerticalAlignment = VerticalAlignment.Top };
        var mainText = new TextBlock
        {
            Text = entry.IsImage ? _strings.ClipboardImageLabel : entry.DisplayText(revealed: false),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = palette.OnSurfaceBrush,
            TextWrapping = isExpanded ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = isExpanded ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            MaxLines = isExpanded ? 0 : 1
        };
        textClipHost.Children.Add(mainText);

        string sourceDevice = entry.Source == ClipboardHistorySource.Remote ? host.AndroidDeviceName : host.MachineName;
        string meta = $"{_strings.KindLabel(entry.ContentKind)} · {_strings.ClipboardFromDevice(sourceDevice)} · {_strings.RelativeTime(entry.Timestamp)}";
        var metaText = new TextBlock
        {
            Text = meta,
            FontSize = 10,
            Foreground = muted,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        };
        textStack.Children.Add(textClipHost);
        textStack.Children.Add(metaText);
        Grid.SetColumn(textStack, 1);
        contentGrid.Children.Add(textStack);

        var copyBtn = new Button
        {
            Style = transparentStyle,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(13, 12, 8, 12),
            Content = contentGrid
        };
        if (entry.IsOneTimeCode)
        {
            copyBtn.PointerEntered += (_, _) => mainText.Text = entry.DisplayText(revealed: true);
            copyBtn.PointerExited += (_, _) => mainText.Text = entry.DisplayText(revealed: false);
        }
        copyBtn.PointerPressed += (_, _) => MotionHelper.AnimateOpacity(rowHoverBg, 0.12, PressDuration);
        copyBtn.PointerReleased += (_, _) => MotionHelper.AnimateOpacity(rowHoverBg, rowHovered ? 0.06 : 0.0, HoverDuration);
        copyBtn.Click += async (_, _) =>
        {
            if (await host.CopyHistoryEntryAsync(entry))
            {
                ToastRequested?.Invoke(_strings.ClipboardCopiedToast);
            }
            Render(animateChanges: true);
        };
        Grid.SetColumn(copyBtn, 0);
        rowGrid.Children.Add(copyBtn);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(0, isExpanded ? 12 : 0, 12, 0),
            VerticalAlignment = isExpanded ? VerticalAlignment.Top : VerticalAlignment.Center
        };

        if (canExpand)
        {
            var chevronRotate = new RotateTransform { Angle = isExpanded ? 180.0 : 0.0 };
            var chevronIcon = new SkeinIcon
            {
                IconName = "down",
                Width = 12,
                Height = 12,
                StrokeBrush = muted,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = chevronRotate
            };
            var expandBtn = new Button
            {
                Style = surfaceStyle,
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(8),
                Content = chevronIcon
            };
            ToolTipService.SetToolTip(expandBtn, isExpanded ? _strings.ClipboardCollapse : _strings.ClipboardExpand);
            expandBtn.Click += (_, _) => AnimateExpandToggle(entry.EventId, mainText, textClipHost, chevronRotate, actions, expandBtn);
            actions.Children.Add(expandBtn);
        }

        var pinIcon = new SkeinIcon
        {
            IconName = entry.IsPinned ? "pin-fill" : "pin",
            Width = 18,
            Height = 18,
            StrokeBrush = palette.OnSurfaceBrush
        };
        _pinIcons[entry.EventId] = pinIcon;

        var pinBtn = new Button
        {
            Style = surfaceStyle,
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(9),
            Background = pinBg,
            Content = pinIcon
        };
        ToolTipService.SetToolTip(pinBtn, entry.IsPinned ? _strings.ClipboardUnpin : _strings.ClipboardPin);
        pinBtn.Click += (_, _) =>
        {
            _lastPinnedEventId = entry.EventId;
            host.TogglePinClipboardEntry(entry.EventId);
            Render(animateChanges: true);
        };
        actions.Children.Add(pinBtn);

        Grid.SetColumn(actions, 1);
        rowGrid.Children.Add(actions);
        _rowElements[entry.EventId] = rowGrid;
        return rowGrid;
    }

    private void AnimateExpandToggle(
        string eventId,
        TextBlock mainText,
        Grid textClipHost,
        RotateTransform chevronRotate,
        StackPanel actions,
        Button expandBtn)
    {
        bool expanding = _expandedIds.Add(eventId);
        if (!expanding) _expandedIds.Remove(eventId);

        ToolTipService.SetToolTip(expandBtn, expanding ? _strings.ClipboardCollapse : _strings.ClipboardExpand);
        actions.VerticalAlignment = expanding ? VerticalAlignment.Top : VerticalAlignment.Center;
        actions.Margin = new Thickness(0, expanding ? 12 : 0, 12, 0);

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var rotAnim = new DoubleAnimation { To = expanding ? 180.0 : 0.0, Duration = PanelDuration, EasingFunction = ease };
        Storyboard.SetTarget(rotAnim, chevronRotate);
        Storyboard.SetTargetProperty(rotAnim, "Angle");
        var rotSb = new Storyboard();
        rotSb.Children.Add(rotAnim);
        rotSb.Begin();

        double currentWidth = Math.Max(120, textClipHost.ActualWidth);
        if (expanding)
        {
            double fromH = Math.Max(16, textClipHost.ActualHeight);
            _collapsedHeights[eventId] = fromH;
            mainText.TextWrapping = TextWrapping.Wrap;
            mainText.MaxLines = 0;
            mainText.TextTrimming = TextTrimming.None;
            mainText.Measure(new Size(currentWidth, double.PositiveInfinity));
            double toH = Math.Max(fromH, mainText.DesiredSize.Height);

            textClipHost.Height = fromH;
            var hAnim = new DoubleAnimation
            {
                From = fromH,
                To = toH,
                Duration = PanelDuration,
                EasingFunction = ease,
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(hAnim, textClipHost);
            Storyboard.SetTargetProperty(hAnim, "Height");
            var sb = new Storyboard();
            sb.Children.Add(hAnim);
            sb.Completed += (_, _) =>
            {
                if (_expandedIds.Contains(eventId)) textClipHost.Height = double.NaN;
            };
            sb.Begin();
        }
        else
        {
            double fromH = Math.Max(16, textClipHost.ActualHeight);
            double toH = _collapsedHeights.TryGetValue(eventId, out double cached) ? cached : 17.0;
            textClipHost.Height = fromH;
            var hAnim = new DoubleAnimation
            {
                From = fromH,
                To = toH,
                Duration = PanelDuration,
                EasingFunction = ease,
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(hAnim, textClipHost);
            Storyboard.SetTargetProperty(hAnim, "Height");
            var sb = new Storyboard();
            sb.Children.Add(hAnim);
            sb.Completed += (_, _) =>
            {
                if (!_expandedIds.Contains(eventId))
                {
                    mainText.TextWrapping = TextWrapping.NoWrap;
                    mainText.MaxLines = 1;
                    mainText.TextTrimming = TextTrimming.CharacterEllipsis;
                    textClipHost.Height = double.NaN;
                }
            };
            sb.Begin();
        }
    }

}

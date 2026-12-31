using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.App.UI.Browser;
using SkeinLink.Core.Files;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace SkeinLink.App;

public sealed partial class MainWindow
{
    private int _phoneFilesRequest;
    private bool _phoneFilesOpening;

    private async void OpenPhoneFilesSheet()
    {
        int request = ++_phoneFilesRequest;
        _phoneFilesPermissionDenied = false;
        _phoneFilesOpening = true;
        OpenSheet(ActiveSheet.PhoneFiles);
        var permissions = await _host.RequestAndroidDataPermissionsAsync();
        if (request != _phoneFilesRequest || _activeSheet != ActiveSheet.PhoneFiles || _closingSheet) return;
        _phoneFilesPermissionDenied = permissions is { Files: false };
        _phoneFilesOpening = false;
        if (!_phoneFilesPermissionDenied) _host.ResetFileBrowserToRoot();
        Refresh();
    }

    private void OpenFileBrowserWindow(bool openPhotos)
    {
        if (_fileBrowserWindow is null)
        {
            _fileBrowserWindow = new FileBrowserWindow(_host, openPhotos);
            _fileBrowserWindow.Closed += (_, _) => _fileBrowserWindow = null;
        }
        else
        {
            if (openPhotos) _fileBrowserWindow.FocusPhotosMode();
            else _fileBrowserWindow.FocusFilesMode();
        }
        _fileBrowserWindow.Activate();
    }

    private void BuildSendFileSheet(
        Strings s,
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        Style? surfaceStyle,
        Style? primaryStyle)
    {
        SheetTitleText.Text = s.SendFilesSheetTitle;

        SimpleSheetBody.Children.Add(new TextBlock
        {
            Text = s.SendFilesSubtitle(_host.AndroidDeviceName),
            FontSize = 12,
            Foreground = muted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 0, 2)
        });

        var dropInner = new StackPanel
        {
            Spacing = 0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        dropInner.Children.Add(new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(14),
            Background = palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 14),
            Child = new SkeinIcon
            {
                IconName = "send",
                Width = 22,
                Height = 22,
                StrokeBrush = palette.OnSurfaceBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        dropInner.Children.Add(new TextBlock
        {
            Text = s.DropFilesHere,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = palette.OnSurfaceBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        dropInner.Children.Add(new TextBlock
        {
            Text = s.OrChooseOnPc,
            FontSize = 11,
            Foreground = muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 5, 0, 14)
        });
        var chooseBtn = new Button
        {
            Style = surfaceStyle,
            Content = new TextBlock { Text = s.ChooseFilesButton, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = palette.OnSurfaceBrush },
            Background = palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(17, 8, 17, 8),
            MinHeight = 37,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsEnabled = _host.IsPaired
        };
        chooseBtn.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.FileTypeFilter.Add("*");
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
                var picked = await picker.PickMultipleFilesAsync();
                if (picked is { Count: > 0 })
                {
                    foreach (var f in picked)
                    {
                        if (!_sendFileSelection.Contains(f.Path, StringComparer.OrdinalIgnoreCase))
                            _sendFileSelection.Add(f.Path);
                    }
                    _renderedSheetKey = string.Empty;
                    Refresh();
                }
            }
            catch (Exception ex) { ShowToast(ex.Message); }
        };
        dropInner.Children.Add(chooseBtn);

        var dropGrid = new Grid { MinHeight = 205, AllowDrop = true };
        var dropFill = new Border
        {
            CornerRadius = new CornerRadius(17),
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(10, 0x5E, 0xEA, 0xD4), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(12, 0x81, 0x8C, 0xF8), Offset = 1 }
                }
            }
        };
        var dropHoverLayer = new Border
        {
            CornerRadius = new CornerRadius(17),
            Background = palette.OnSurfaceBrush,
            Opacity = 0,
            IsHitTestVisible = false
        };
        var dashedRect = new Rectangle
        {
            RadiusX = 17,
            RadiusY = 17,
            Stroke = new SolidColorBrush(Color.FromArgb(72, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B)),
            StrokeThickness = 1.1,
            StrokeDashArray = new DoubleCollection { 5, 4 },
            IsHitTestVisible = false
        };
        dropGrid.PointerEntered += (_, _) =>
        {
            if (_host.IsPaired) MotionHelper.AnimateOpacity(dropHoverLayer, 0.045, TimeSpan.FromMilliseconds(220));
        };
        dropGrid.PointerExited += (_, _) =>
        {
            MotionHelper.AnimateOpacity(dropHoverLayer, 0.0, TimeSpan.FromMilliseconds(200));
        };
        dropGrid.DragOver += (_, e) =>
        {
            if (_host.IsPaired && e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                dashedRect.Stroke = palette.BrandInkBrush;
                MotionHelper.AnimateOpacity(dropHoverLayer, 0.08, TimeSpan.FromMilliseconds(160));
            }
        };
        dropGrid.DragLeave += (_, _) =>
        {
            dashedRect.Stroke = new SolidColorBrush(Color.FromArgb(72, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
            MotionHelper.AnimateOpacity(dropHoverLayer, 0.0, TimeSpan.FromMilliseconds(180));
        };
        dropGrid.Drop += async (_, e) =>
        {
            dashedRect.Stroke = new SolidColorBrush(Color.FromArgb(72, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
            MotionHelper.AnimateOpacity(dropHoverLayer, 0.0, TimeSpan.FromMilliseconds(160));
            if (!_host.IsPaired || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var items = await e.DataView.GetStorageItemsAsync();
            foreach (var f in items.OfType<StorageFile>())
            {
                if (!_sendFileSelection.Contains(f.Path, StringComparer.OrdinalIgnoreCase))
                    _sendFileSelection.Add(f.Path);
            }
            _renderedSheetKey = string.Empty;
            Refresh();
        };
        dropGrid.Children.Add(dropFill);
        dropGrid.Children.Add(dropHoverLayer);
        dropGrid.Children.Add(dashedRect);
        dropGrid.Children.Add(dropInner);
        SimpleSheetBody.Children.Add(dropGrid);

        SimpleSheetBody.Children.Add(new TextBlock
        {
            Text = s.SendFilesKindsHint,
            FontSize = 10.5,
            Foreground = muted,
            Margin = new Thickness(2, 0, 0, 0)
        });

        if (!_host.HasBulkConnection)
        {
            bool bleOnly = _host.ActiveTransportId == SkeinLink.Core.Settings.TransportPriorityDefaults.Ble;
            SimpleSheetBody.Children.Add(new TextBlock
            {
                Text = bleOnly ? s.BulkTransportRequiredBleBody : s.SendFilesOfflineHint,
                FontSize = 11.5,
                Foreground = muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 0, 0, 0)
            });
        }

        long totalBytes = 0;
        if (_sendFileSelection.Count > 0)
        {
            var selCard = new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush
            };
            var selStack = new StackPanel();
            for (int i = 0; i < _sendFileSelection.Count; i++)
            {
                string path = _sendFileSelection[i];
                long size = 0;
                try { if (File.Exists(path)) size = new FileInfo(path).Length; } catch { }
                totalBytes += size;

                var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(12, 10, 8, 10) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var icon = new SkeinIcon { IconName = "file", Width = 17, Height = 17, StrokeBrush = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center };
                var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock { Text = System.IO.Path.GetFileName(path), FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = palette.OnSurfaceBrush, TextTrimming = TextTrimming.CharacterEllipsis });
                info.Children.Add(new TextBlock { Text = FileSizeFormatter.Format(size, s.Language), FontSize = 10, Foreground = muted });
                var rmBtn = new Button
                {
                    Style = surfaceStyle,
                    Width = 30,
                    Height = 30,
                    CornerRadius = new CornerRadius(8),
                    Content = new SkeinIcon { IconName = "close", Width = 12, Height = 12, StrokeBrush = palette.OnSurfaceBrush }
                };
                rmBtn.Click += (_, _) =>
                {
                    _sendFileSelection.Remove(path);
                    _renderedSheetKey = string.Empty;
                    Refresh();
                };
                Grid.SetColumn(icon, 0); Grid.SetColumn(info, 1); Grid.SetColumn(rmBtn, 2);
                row.Children.Add(icon); row.Children.Add(info); row.Children.Add(rmBtn);
                selStack.Children.Add(row);
                if (i < _sendFileSelection.Count - 1)
                    selStack.Children.Add(new Rectangle { Height = 1, Fill = new SolidColorBrush(Color.FromArgb(26, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B)) });
            }
            selCard.Child = selStack;
            SimpleSheetBody.Children.Add(selCard);
        }

        var footer = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(new TextBlock
        {
            Text = _sendFileSelection.Count == 0
                ? s.NoFilesSelected
                : s.SelectedFilesSummary(_sendFileSelection.Count, FileSizeFormatter.Format(totalBytes, s.Language)),
            FontSize = 11.5,
            Foreground = muted,
            VerticalAlignment = VerticalAlignment.Center
        });
        var sendBtn = new Button
        {
            Style = primaryStyle,
            Content = new TextBlock { Text = s.SendButton, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.PrimaryActionLabelBrush },
            Background = palette.PrimaryActionFillBrush,
            CornerRadius = new CornerRadius(11),
            MinWidth = 113,
            MinHeight = 41,
            IsEnabled = _sendFileSelection.Count > 0 && _host.IsPaired
        };
        sendBtn.Click += (_, _) =>
        {
            var batch = _sendFileSelection.ToList();
            _sendFileSelection.Clear();
            _host.SendFiles(batch);
            CloseSheet();
            _activeTab = AppTab.Files;
            Refresh();
        };
        Grid.SetColumn(sendBtn, 1);
        footer.Children.Add(sendBtn);
        SimpleSheetBody.Children.Add(footer);
    }

    private void BuildPhoneFilesSheet(
        Strings s,
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        SolidColorBrush faint,
        SolidColorBrush divider,
        Style? surfaceStyle)
    {
        SheetTitleText.Text = s.FilesOnAndroidTitle;
        var browser = _host.FileBrowser;

        if (_phoneFilesPermissionDenied)
        {
            SimpleSheetBody.Children.Add(new TextBlock { Text = s.PermissionRequiredFiles, FontSize = 12, Foreground = palette.DangerInkBrush, TextWrapping = TextWrapping.Wrap });
            var openSettingsBtn = new Button
            {
                Style = surfaceStyle,
                Content = new TextBlock { Text = s.OpenAndroidSettingsButton, FontSize = 12, Foreground = palette.OnSurfaceBrush },
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                MinHeight = 41,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            openSettingsBtn.Click += (_, _) => _ = _host.OpenAndroidAppSettingsAsync();
            SimpleSheetBody.Children.Add(openSettingsBtn);
            return;
        }

        if (_phoneFilesOpening || browser.IsLoadingRoot)
        {
            SimpleSheetBody.Children.Add(new ProgressRing
            {
                IsActive = true, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 20, 0, 20)
            });
            return;
        }

        if (browser.Locations.Count > 1)
        {
            var nav = new Grid { ColumnSpacing = 8 };
            nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var backBtn = new Button
            {
                Style = surfaceStyle,
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(9),
                IsEnabled = browser.CanGoBack && !browser.IsLoading,
                Content = new SkeinIcon { IconName = "back", Width = 13, Height = 13, StrokeBrush = palette.OnSurfaceBrush }
            };
            backBtn.Click += (_, _) => _host.FileBrowserBack();
            var title = new TextBlock
            {
                Text = s.FormatLocationName(browser.CurrentLocation.Id, browser.CurrentLocation.Name),
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = palette.OnSurfaceBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var reloadBtn = new Button
            {
                Style = surfaceStyle,
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(9),
                IsEnabled = !browser.IsLoading,
                Content = new SkeinIcon { IconName = "sync", Width = 13, Height = 13, StrokeBrush = palette.OnSurfaceBrush }
            };
            reloadBtn.Click += (_, _) => _host.ReloadFileBrowser();
            Grid.SetColumn(backBtn, 0); Grid.SetColumn(title, 1); Grid.SetColumn(reloadBtn, 2);
            nav.Children.Add(backBtn); nav.Children.Add(title); nav.Children.Add(reloadBtn);
            SimpleSheetBody.Children.Add(nav);
        }

        if (browser.IsPreviewLoading)
        {
            var previewRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Margin = new Thickness(2, 0, 2, 0)
            };
            previewRow.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center });
            previewRow.Children.Add(new TextBlock
            {
                Text = s.PreparingPreview,
                FontSize = 12,
                Foreground = palette.OnSurfaceBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            SimpleSheetBody.Children.Add(previewRow);
        }

        var entries = browser.SortedEntries;
        if (!string.IsNullOrEmpty(browser.Error))
        {
            SimpleSheetBody.Children.Add(new TextBlock
            {
                Text = s.FormatBrowserError(browser.Error),
                FontSize = 12,
                Foreground = palette.DangerInkBrush,
                TextWrapping = TextWrapping.Wrap
            });
            var retryBtn = new Button
            {
                Style = surfaceStyle,
                Content = new TextBlock { Text = s.TryAgain, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = palette.OnSurfaceBrush },
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                MinHeight = 41,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsEnabled = !browser.IsLoading
            };
            retryBtn.Click += (_, _) => _host.ReloadFileBrowser();
            SimpleSheetBody.Children.Add(retryBtn);
        }
        else if (entries.Count > 0)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(15),
                BorderThickness = new Thickness(1),
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush
            };
            var list = new StackPanel();
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var row = new Grid { ColumnSpacing = 12, MinHeight = 56 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                string entryIcon = entry.EntryId.StartsWith("media:", StringComparison.OrdinalIgnoreCase)
                    ? "photo"
                    : (entry.EntryId.StartsWith("root:", StringComparison.OrdinalIgnoreCase) ? "drive" : (entry.IsDirectory ? "folder" : "file"));
                var ic = new SkeinIcon { IconName = entryIcon, Width = 18, Height = 18, StrokeBrush = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center };
                var lbl = new TextBlock { Text = s.FormatEntryTitle(entry), FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                var chev = new SkeinIcon { IconName = "next", Width = 11, Height = 11, StrokeBrush = faint, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(ic, 0); Grid.SetColumn(lbl, 1); Grid.SetColumn(chev, 2);
                row.Children.Add(ic); row.Children.Add(lbl); row.Children.Add(chev);
                var rad = entries.Count == 1
                    ? new CornerRadius(14)
                    : i == 0 ? new CornerRadius(14, 14, 0, 0)
                    : i == entries.Count - 1 ? new CornerRadius(0, 0, 14, 14)
                    : new CornerRadius(0);
                var btn = new Button
                {
                    Style = surfaceStyle,
                    Content = row,
                    CornerRadius = rad,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(14, 10, 14, 10),
                    IsEnabled = !browser.IsLoading && (entry.IsDirectory || !browser.IsPreviewLoading)
                };
                btn.Click += (_, _) =>
                {
                    if (entry.IsDirectory) _host.OpenFileBrowserDirectory(entry);
                    else _host.PreviewFileBrowserEntry(entry);
                };
                list.Children.Add(btn);
                if (i < entries.Count - 1) list.Children.Add(new Rectangle { Height = 1, Fill = divider });
            }
            card.Child = list;
            SimpleSheetBody.Children.Add(card);
        }
        else if (browser.IsLoading)
        {
            SimpleSheetBody.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 20, 0, 20) });
        }
        else
        {
            SimpleSheetBody.Children.Add(new TextBlock { Text = s.FolderEmptyTitle, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 2) });
            SimpleSheetBody.Children.Add(new TextBlock { Text = s.FolderEmptyDetail, FontSize = 11, Foreground = muted, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) });
        }

        if (browser.HasMore && string.IsNullOrEmpty(browser.Error))
        {
            var moreBtn = new Button
            {
                Style = surfaceStyle,
                Content = new TextBlock { Text = s.LoadMore, FontSize = 12, Foreground = palette.OnSurfaceBrush },
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                MinHeight = 40,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsEnabled = !browser.IsLoading
            };
            moreBtn.Click += (_, _) => _host.LoadMoreFileBrowser();
            SimpleSheetBody.Children.Add(moreBtn);
        }

        if (browser.Locations.Count == 1)
        {
            var refreshBtn = new Button
            {
                Style = surfaceStyle,
                Content = new TextBlock { Text = s.RefreshFilesButton, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = palette.OnSurfaceBrush },
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                MinHeight = 41,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsEnabled = _host.HasBulkConnection && !browser.IsLoading
            };
            refreshBtn.Click += (_, _) => _host.ReloadFileBrowser();
            SimpleSheetBody.Children.Add(refreshBtn);
        }

        var fullBtn = new Button
        {
            Style = surfaceStyle,
            Content = new TextBlock { Text = s.OpenFullFileBrowser, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = palette.OnSurfaceBrush },
            Background = palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            MinHeight = 41,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        fullBtn.Click += (_, _) => { CloseSheet(); OpenFileBrowserWindow(openPhotos: false); };
        SimpleSheetBody.Children.Add(fullBtn);
    }

    private void BuildTransferDetailSheet(
        Strings s,
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        Style? surfaceStyle,
        Style? primaryStyle)
    {
        var item = _host.FileTransfers.Items.FirstOrDefault(i => i.Id == _selectedTransferDetailId);
        if (item is null)
        {
            SheetTitleText.Text = s.FilesTitle;
            return;
        }
        SheetTitleText.Text = item.FileName;

        SimpleSheetBody.Children.Add(new TextBlock
        {
            Text = s.TransferStatusText(item),
            FontSize = 12,
            Foreground = item.State == FileTransferState.Failed ? palette.DangerInkBrush : muted,
            TextWrapping = TextWrapping.Wrap
        });

        if (item.State is FileTransferState.InProgress or FileTransferState.Queued or FileTransferState.Paused)
        {
            double clamped = double.IsFinite(item.Progress) ? Math.Clamp(item.Progress, 0, 1) : 0;
            var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(28, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B)) };
            track.Child = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Max(8, clamped * 440), Background = palette.BrandInkBrush };
            SimpleSheetBody.Children.Add(track);
        }

        if (!string.IsNullOrEmpty(item.Error) && item.State == FileTransferState.Failed)
        {
            SimpleSheetBody.Children.Add(new TextBlock { Text = item.Error, FontSize = 11.5, Foreground = palette.DangerInkBrush, TextWrapping = TextWrapping.Wrap });
        }

        bool exists = !string.IsNullOrEmpty(item.LocalPath) && File.Exists(item.LocalPath);
        if (item.State == FileTransferState.Completed)
        {
            var statusCard = new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                Padding = new Thickness(16, 18, 16, 18)
            };
            var st = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            st.Children.Add(new SkeinIcon { IconName = item.Direction == FileTransferDirection.Sent ? "check" : "file", Width = 28, Height = 28, StrokeBrush = palette.BrandInkBrush, HorizontalAlignment = HorizontalAlignment.Center });
            st.Children.Add(new TextBlock
            {
                Text = item.Direction == FileTransferDirection.Sent ? s.FileSentToAndroid : (exists ? s.FileReadyToUse : s.FileUnavailableOnPc),
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.OnSurfaceBrush,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            st.Children.Add(new TextBlock
            {
                Text = item.Direction == FileTransferDirection.Sent ? s.FileSentToAndroidDetail : (exists ? s.FileReadyToUseDetail : s.FileUnavailableDetail),
                FontSize = 11.5,
                Foreground = muted,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            statusCard.Child = st;
            SimpleSheetBody.Children.Add(statusCard);

            if (exists)
            {
                var openBtn = new Button
                {
                    Style = surfaceStyle,
                    Content = new TextBlock { Text = s.OpenFileButton, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = palette.OnSurfaceBrush },
                    Background = palette.SurfaceFillBrush,
                    BorderBrush = palette.SurfaceStrokeBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(11),
                    MinHeight = 41,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                openBtn.Click += (_, _) => _host.OpenLocalFile(item.LocalPath!);
                SimpleSheetBody.Children.Add(openBtn);
            }
        }

        var revealBtn = new Button
        {
            Style = primaryStyle,
            Content = new TextBlock { Text = s.ShowInExplorerButton, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.PrimaryActionLabelBrush },
            Background = palette.PrimaryActionFillBrush,
            CornerRadius = new CornerRadius(11),
            MinHeight = 41,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = !string.IsNullOrEmpty(item.LocalPath)
        };
        revealBtn.Click += (_, _) => _host.RevealLocalFile(item.LocalPath!);
        SimpleSheetBody.Children.Add(revealBtn);
    }
}

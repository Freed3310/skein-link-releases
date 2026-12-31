using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.App.UI.Personal;
using SkeinLink.Core.Personal;
using Windows.UI;

namespace SkeinLink.App;

public sealed partial class MainWindow
{
    private PersonalDataWindow? _personalDataWindow;
    private string _callNumberDraft = string.Empty;
    private string _contactsSheetQuery = string.Empty;
    private string? _expandedContactSheetId;
    private TextBox? _callNumberBox;
    private Button? _callSubmitBtn;
    private bool _checkingContacts;

    public event Action? CallSettingsChanged;

    public void OpenPersonalDataWindow(PersonalSection section)
    {
        if (_personalDataWindow is not null)
        {
            _personalDataWindow.FocusSection(section);
            UI.StartPanel.StartPanelNative.BringWindowToForeground(WinRT.Interop.WindowNative.GetWindowHandle(_personalDataWindow));
            _personalDataWindow.Activate();
            return;
        }

        _personalDataWindow = new PersonalDataWindow(_host, section);
        _personalDataWindow.CallRequested += num =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _callNumberDraft = PhoneNumberFormatting.NormalizeInput(num);
                ShowAndActivate();
                OpenSheet(ActiveSheet.Call);
            });
        };
        _personalDataWindow.Closed += (_, _) => _personalDataWindow = null;
        _personalDataWindow.Activate();
        UI.StartPanel.StartPanelNative.BringWindowToForeground(WinRT.Interop.WindowNative.GetWindowHandle(_personalDataWindow));
    }

    public void CloseAuxiliaryWindows()
    {
        try { _fileBrowserWindow?.Close(); } catch { }
        try { _personalDataWindow?.Close(); } catch { }
        _personalDataWindow = null;
        _mirror.Dispose();
    }

    private async Task OpenProtectedContactsAsync(bool embedded)
    {
        var s = new Strings(_host.Settings.Language);
        if (!_host.IsConnected)
        {
            if (embedded) OpenSheet(ActiveSheet.Contacts);
            else OpenPersonalDataWindow(PersonalSection.Contacts);
            return;
        }

        if (_checkingContacts) return;
        _checkingContacts = true;
        try
        {
            await CheckContactsAccessAsync(embedded, s);
        }
        finally { _checkingContacts = false; }
    }

    private async Task CheckContactsAccessAsync(bool embedded, Strings s)
    {
        var peer = _host.PairedAndroidFingerprintHex;
        var status = await _host.CheckDataPermissionsAsync(TimeSpan.FromSeconds(5));
        if (_allowClose || !_host.IsConnected || peer != _host.PairedAndroidFingerprintHex) return;
        if (status is not null && !status.Contacts)
        {
            if (!embedded) ShowAndActivate();
            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                Title = s.AccessRequiredTitle,
                Content = s.AccessRequiredBody(s.ContactsSectionTitle),
                PrimaryButtonText = s.OpenSettingsLabel,
                CloseButtonText = s.GotItLabel,
                DefaultButton = ContentDialogButton.Primary
            };
            SkeinLinkPalette.ApplyDialog(dialog, RootGrid.ActualTheme);
            if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
                .Any(p => p.Child is ContentDialog)) return;
            var res = await dialog.ShowAsync();
            if (res == ContentDialogResult.Primary)
            {
                await _host.OpenAndroidAppSettingsAsync();
            }
            return;
        }

        if (embedded)
        {
            _contactsSheetQuery = string.Empty;
            _expandedContactSheetId = null;
            OpenSheet(ActiveSheet.Contacts);
            _ = _host.RequestContactsAsync();
        }
        else
        {
            OpenPersonalDataWindow(PersonalSection.Contacts);
        }
    }

    private void BuildCallSheet(
        Strings s,
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        Style? primaryStyle)
    {
        SheetTitleText.Text = s.CallFromAndroidTitle;

        SimpleSheetBody.Children.Add(new TextBlock
        {
            Text = s.CallWillBeMadeOn(_host.AndroidDeviceName),
            FontSize = 12.5,
            Foreground = muted,
            TextWrapping = TextWrapping.Wrap
        });

        var field = new StackPanel { Spacing = 8 };
        field.Children.Add(new TextBlock { Text = s.NumberPlaceholder, FontSize = 11, Foreground = muted });
        var surface = new Grid
        {
            CornerRadius = new CornerRadius(10), Background = palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush, BorderThickness = new Thickness(1), MinHeight = 40
        };
        var hover = new Border { Background = palette.OnSurfaceBrush, Opacity = 0, IsHitTestVisible = false };
        var ring = new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2),
            BorderBrush = palette.SelectionInkBrush, IsHitTestVisible = false, Opacity = 0
        };
        var box = new TextBox
        {
            Style = Application.Current.Resources["MacPlainTextBoxStyle"] as Style,
            Text = _callNumberDraft, PlaceholderText = "+7 …", Foreground = palette.OnSurfaceBrush,
            FontSize = 12, Margin = new Thickness(11, 0, 11, 0), VerticalAlignment = VerticalAlignment.Stretch
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, s.NumberPlaceholder);
        bool over = false;
        void Highlight()
        {
            bool focused = box.FocusState != FocusState.Unfocused;
            MotionHelper.AnimateOpacity(ring, focused ? 1 : 0, TimeSpan.FromMilliseconds(160));
            MotionHelper.AnimateOpacity(hover, over && !focused ? 0.04 : 0, MotionHelper.PanelDuration);
        }
        surface.PointerEntered += (_, _) => { over = true; Highlight(); };
        surface.PointerExited += (_, _) => { over = false; Highlight(); };
        surface.Tapped += (_, _) => box.Focus(FocusState.Pointer);
        box.GotFocus += (_, _) => Highlight();
        box.LostFocus += (_, _) => Highlight();
        PhoneNumberField.Attach(box);
        box.TextChanged += (_, _) =>
        {
            _callNumberDraft = box.Text;
            if (_callSubmitBtn is not null)
            {
                _callSubmitBtn.IsEnabled = _host.IsConnected && PhoneNumberFormatting.HasNumber(_callNumberDraft);
            }
        };
        _callNumberBox = box;
        surface.Children.Add(hover);
        surface.Children.Add(box);
        surface.Children.Add(ring);
        field.Children.Add(surface);
        SimpleSheetBody.Children.Add(field);

        var submit = new Button
        {
            Style = primaryStyle,
            Background = palette.PrimaryActionFillBrush,
            Foreground = palette.PrimaryActionLabelBrush,
            Content = s.CallActionLabel,
            CornerRadius = new CornerRadius(11),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0, 10, 0, 10),
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            IsEnabled = _host.IsConnected && PhoneNumberFormatting.HasNumber(_callNumberDraft)
        };
        submit.Click += (_, _) =>
        {
            if (!_host.IsConnected || !PhoneNumberFormatting.HasNumber(_callNumberDraft)) return;
            var target = _callNumberDraft;
            _ = _host.PlaceCallAsync(target);
            CloseSheet();
        };
        _callSubmitBtn = submit;
        SimpleSheetBody.Children.Add(submit);

        var contactsBtnContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        contactsBtnContent.Children.Add(new SkeinIcon
        {
            IconName = "people",
            Width = 15,
            Height = 15,
            StrokeBrush = palette.OnSurfaceBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        contactsBtnContent.Children.Add(new TextBlock
        {
            Text = s.ContactsTitle,
            FontSize = 12.5,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = palette.OnSurfaceBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        var contactsBtn = new Button
        {
            Style = Application.Current.Resources["MacSurfaceButtonStyle"] as Style,
            Content = contactsBtnContent,
            Background = palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            MinHeight = 40,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = _host.IsConnected
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(contactsBtn, "CallSheet_ContactsButton");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(contactsBtn, s.ContactsTitle);
        contactsBtn.Click += (_, _) => _ = OpenProtectedContactsAsync(embedded: true);
        SimpleSheetBody.Children.Add(contactsBtn);
    }

    private void BuildContactsSheet(
        Strings s,
        SkeinLinkColorSet palette,
        SolidColorBrush muted,
        SolidColorBrush faint,
        SolidColorBrush divider,
        Style? surfaceStyle)
    {
        SheetTitleText.Text = s.ContactsSectionTitle;

        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(new TextBlock
        {
            Text = s.ContactsFromAndroid,
            FontSize = 12,
            Foreground = muted,
            VerticalAlignment = VerticalAlignment.Center
        });

        var editorBtn = new Button
        {
            Style = surfaceStyle,
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(0),
            Content = new SkeinIcon { IconName = "compose", Width = 14, Height = 14, StrokeBrush = palette.OnSurfaceBrush }
        };
        ToolTipService.SetToolTip(editorBtn, s.OpenContactEditor);
        editorBtn.Click += async (_, _) =>
        {
            CloseSheetImmediate();
            await OpenProtectedContactsAsync(embedded: false);
        };
        Grid.SetColumn(editorBtn, 1);
        header.Children.Add(editorBtn);
        SimpleSheetBody.Children.Add(header);

        var store = _host.PersonalData;
        var allContacts = store.Contacts;
        var results = new StackPanel();
        if (allContacts.Count > 8)
        {
            var searchBorder = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                Height = 41,
                Padding = new Thickness(12, 0, 12, 0)
            };
            var searchRow = new Grid { ColumnSpacing = 9 };
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            searchRow.Children.Add(new SkeinIcon { IconName = "search", Width = 13, Height = 13, StrokeBrush = faint, VerticalAlignment = VerticalAlignment.Center });

            var sb = new TextBox
            {
                Text = _contactsSheetQuery,
                PlaceholderText = s.FindContactPlaceholder,
                Foreground = palette.OnSurfaceBrush,
                Style = (Style)Application.Current.Resources["PersonalSearchStyle"]
            };
            searchBorder.Tapped += (_, _) => sb.Focus(FocusState.Pointer);
            sb.GotFocus += (_, _) => searchBorder.BorderBrush = palette.SelectionInkBrush;
            sb.LostFocus += (_, _) => searchBorder.BorderBrush = palette.SurfaceStrokeBrush;
            sb.Loaded += (_, _) => sb.Focus(FocusState.Programmatic);
            sb.TextChanged += (_, _) =>
            {
                if (_contactsSheetQuery == sb.Text) return;
                if (sb.Text.Length == 0) results.MinHeight = 0;
                else if (_contactsSheetQuery.Length == 0)
                    results.MinHeight = Math.Min(results.ActualHeight, Math.Max(0, RootGrid.ActualHeight - 245));
                _contactsSheetQuery = sb.Text;
                _expandedContactSheetId = null;
                RenderResults();
            };
            Grid.SetColumn(sb, 1);
            searchRow.Children.Add(sb);
            searchBorder.Child = searchRow;
            SimpleSheetBody.Children.Add(searchBorder);
        }

        SimpleSheetBody.Children.Add(results);
        RenderResults();

        void RenderResults()
        {
            results.Children.Clear();
            if (store.IsLoading && allContacts.Count == 0)
            {
                var loading = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 24) };
                loading.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24 });
                loading.Children.Add(new TextBlock { Text = s.LoadingContacts, FontSize = 12.5, Foreground = muted });
                results.Children.Add(loading);
                return;
            }

            if (store.Error is not null && allContacts.Count == 0)
            {
                var err = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 20, 0, 20) };
                err.Children.Add(new TextBlock { Text = s.UnavailableTitle, FontSize = 13.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush, TextAlignment = TextAlignment.Center });
                err.Children.Add(new TextBlock { Text = s.FormatPersonalDataError(store.Error), FontSize = 12, Foreground = muted, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
                results.Children.Add(err);
                return;
            }

            var q = _contactsSheetQuery.Trim();
            var filtered = q.Length == 0
                ? allContacts
                : allContacts.Where(c =>
                    c.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.Phones.Any(p => p.Number.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();

            if (filtered.Count == 0)
            {
                var empty = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 22) };
                empty.Children.Add(new TextBlock { Text = q.Length > 0 ? s.NoMatchesTitle : s.NoContactsYet, FontSize = 13.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush, TextAlignment = TextAlignment.Center });
                empty.Children.Add(new TextBlock { Text = q.Length > 0 ? s.NoMatchesHint : s.NoContactsHint, FontSize = 12, Foreground = muted, TextAlignment = TextAlignment.Center });
                results.Children.Add(empty);
                return;
            }

            var card = new Border
            {
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14)
            };
            var list = new StackPanel();
            for (int i = 0; i < filtered.Count; i++)
            {
                var c = filtered[i];
                if (i > 0) list.Children.Add(new Rectangle { Height = 1, Fill = divider });

                bool hasPhones = c.Phones.Count > 0;
                bool expanded = _expandedContactSheetId == c.ContactId;

                var rowGrid = new Grid { ColumnSpacing = 10 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var text = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = c.DisplayName, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = palette.OnSurfaceBrush });
                text.Children.Add(new TextBlock
                {
                    Text = hasPhones ? (c.Phones[0].Label == "mobile" ? s.MobileLabel : c.Phones[0].Label) : s.NoNumberLabel,
                    FontSize = 11,
                    Foreground = muted
                });
                rowGrid.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = new GridLength(22) });
                rowGrid.Children.Add(new SkeinIcon { IconName = "people", Width = 18, Height = 18,
                    StrokeBrush = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center });
                Grid.SetColumn(text, 1);
                rowGrid.Children.Add(text);

                var trailing = new SkeinIcon
                {
                    IconName = c.Phones.Count > 1 ? (expanded ? "chevron-up" : "chevron-down") : "call",
                    Width = 13,
                    Height = 13,
                    StrokeBrush = hasPhones ? faint : new SolidColorBrush(Color.FromArgb(60, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B)),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(trailing, 2);
                rowGrid.Children.Add(trailing);

                var btn = new Button
                {
                    Style = surfaceStyle,
                    Content = rowGrid,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    MinHeight = 58,
                    Padding = new Thickness(13),
                    CornerRadius = new CornerRadius(0),
                    IsEnabled = hasPhones && _host.IsConnected,
                    Opacity = hasPhones && _host.IsConnected ? 1.0 : 0.52
                };
                btn.Click += (_, _) =>
                {
                    if (c.Phones.Count == 1)
                    {
                        _callNumberDraft = PhoneNumberFormatting.NormalizeInput(c.Phones[0].Number);
                        OpenSheet(ActiveSheet.Call);
                    }
                    else if (c.Phones.Count > 1)
                    {
                        _expandedContactSheetId = expanded ? null : c.ContactId;
                        RenderResults();
                    }
                };
                list.Children.Add(btn);

                if (expanded && c.Phones.Count > 1)
                {
                    foreach (var p in c.Phones)
                    {
                        list.Children.Add(new Rectangle { Height = 1, Fill = divider });
                        var pRow = new Grid { ColumnSpacing = 11 };
                        pRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                        pRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        pRow.Children.Add(new SkeinIcon { IconName = "call", Width = 16, Height = 16,
                            StrokeBrush = palette.OnSurfaceBrush, VerticalAlignment = VerticalAlignment.Center });
                        var pText = new StackPanel { Spacing = 4 };
                        pText.Children.Add(new TextBlock { Text = PhoneNumberFormatting.FormatForDisplay(p.Number),
                            FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = palette.OnSurfaceBrush });
                        pText.Children.Add(new TextBlock { Text = p.Label == "mobile" ? s.MobileLabel : p.Label,
                            FontSize = 11, Foreground = muted });
                        Grid.SetColumn(pText, 1);
                        pRow.Children.Add(pText);

                        var pBtn = new Button
                        {
                            Style = surfaceStyle,
                            Content = pRow,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = HorizontalAlignment.Stretch,
                            MinHeight = 58,
                            Padding = new Thickness(13),
                            CornerRadius = new CornerRadius(0),
                            IsEnabled = _host.IsConnected
                        };
                        string num = p.Number;
                        pBtn.Click += (_, _) =>
                        {
                            _callNumberDraft = PhoneNumberFormatting.NormalizeInput(num);
                            OpenSheet(ActiveSheet.Call);
                        };
                        list.Children.Add(pBtn);
                        if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
                            MotionHelper.AttachPageEntrance(pBtn);
                    }
                }
            }
            card.Child = list;
            results.Children.Add(card);
        }
    }
}

internal static class PhoneNumberField
{
    internal static void Attach(TextBox box)
    {
        box.GotFocus += (_, _) =>
        {
            if (box.Text.Length != 0) return;
            box.Text = "+";
            box.SelectionStart = 1;
        };
        box.LostFocus += (_, _) =>
        {
            if (box.Text == "+") box.Text = "";
        };
        box.TextChanging += (_, _) =>
        {
            string formatted = PhoneNumberFormatting.FormatInput(box.Text);
            if (formatted == box.Text) return;
            int caret = Math.Clamp(box.SelectionStart + formatted.Length - box.Text.Length, 0, formatted.Length);
            box.Text = formatted;
            box.SelectionStart = caret;
        };
    }
}

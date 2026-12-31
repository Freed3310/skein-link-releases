using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.Core.Personal;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Security;
using SkeinLink.Transports;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using WinRT.Interop;

namespace SkeinLink.App.UI.Personal;

public sealed partial class PersonalDataWindow : Window
{
    private const string GoogleMessagesUrl = "https://messages.google.com/web/";
    private const string DesktopUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0";

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private readonly SkeinLinkHost _host;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcher;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], BitmapImage> _avatarCache = new();
    private bool _dialogOpen;
    private string? _shownError;

    private void OperationError_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton && _host.PersonalData.Error == _shownError)
            _host.PersonalData.ClearError();
    }

    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog, bool confirmDeletion = false)
    {
        if (_dialogOpen || _closed) return ContentDialogResult.None;
        _dialogOpen = true;
        SkeinLinkPalette.ApplyDialog(dialog, EffectiveTheme());
        SkeinLinkPalette.ApplyDialogButtons(dialog, confirmDeletion);
        try { return await dialog.ShowAsync(); }
        finally { _dialogOpen = false; }
    }

    private bool _closed;
    private bool _webViewInitialized;
    private bool _webViewInitializing;
    private bool _suppressSearchEvent;
    private bool _suppressComposerEvent;
    private ElementTheme? _lastBackdropTheme;
    private string _lastListSignature = string.Empty;
    private string _lastDetailSignature = string.Empty;
    private string? _lastScrolledThreadId;
    private int _lastScrolledMessageCount;

    public event Action<string>? CallRequested;

    private void UpdateSearchBorder()
    {
        var palette = SkeinLinkPalette.ForTheme(EffectiveTheme());
        bool focused = SearchTextBox.FocusState != FocusState.Unfocused;
        SearchBoxBorder.BorderThickness = new Thickness(focused ? 2 : 1);
        SearchBoxBorder.Padding = new Thickness(focused ? 0 : 1);
        SearchBoxBorder.BorderBrush = focused ? palette.SelectionInkBrush : palette.SurfaceStrokeBrush;
    }

    public PersonalDataWindow(SkeinLinkHost host, PersonalSection initialSection)
    {
        _host = host;
        InitializeComponent();
        RootGrid.SizeChanged += (_, _) => UpdateGlowRadii();
        SearchTextBox.GotFocus += (_, _) => UpdateSearchBorder();
        SearchTextBox.LostFocus += (_, _) => UpdateSearchBorder();
        SearchBoxBorder.Tapped += (_, _) => SearchTextBox.Focus(FocusState.Pointer);
        _dispatcher = DispatcherQueue;

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);

        ThemeManager.ApplyBackdrop(this, preferAcrylic: false);
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleDragRegion);
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        }

        double scale = GetDpiScale();
        AppWindow.ResizeClient(new SizeInt32((int)Math.Round(1020 * scale), (int)Math.Round(680 * scale)));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        AppWindow.Move(new PointInt32(
            work.X + Math.Max(0, (work.Width - AppWindow.Size.Width) / 2),
            work.Y + Math.Max(0, (work.Height - AppWindow.Size.Height) / 2)));

        _host.PersonalData.IsWindowOpen = true;
        _host.PersonalData.Section = initialSection;
        _host.StateChanged += OnHostChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            _host.PersonalData.IsWindowOpen = false;
            _host.StateChanged -= OnHostChanged;
            if (_webViewInitialized || _webViewInitializing) MessagesWebView.Close();
        };

        Refresh();
        TriggerSectionLoad(initialSection);
    }

    public void FocusSection(PersonalSection section)
    {
        if (_closed) return;
        _host.PersonalData.Section = section;
        _lastListSignature = string.Empty;
        _lastDetailSignature = string.Empty;
        Refresh();
        TriggerSectionLoad(section);
    }

    private void TriggerSectionLoad(PersonalSection section)
    {
        if (section == PersonalSection.Messages)
        {
            if (_host.IsConnected)
            {
                _ = _host.RequestSmsThreadsAsync();
                if (_host.PersonalData.SelectedThread is { } selected)
                    _ = _host.RequestSmsThreadAsync(selected);
            }
        }
        else if (section == PersonalSection.Contacts)
        {
            if (_host.IsConnected) _ = _host.RequestContactsAsync();
        }
        else if (section == PersonalSection.GoogleMessages)
        {
            _ = EnsureGoogleMessagesWebViewAsync();
        }
    }

    private void OnHostChanged()
    {
        if (_closed) return;
        _dispatcher.TryEnqueue(Refresh);
    }

    private double GetDpiScale()
    {
        uint dpi = GetDpiForWindow(WindowNative.GetWindowHandle(this));
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    private ElementTheme EffectiveTheme()
    {
        return _host.Settings.Theme switch
        {
            SkeinLink.Core.Settings.AppThemeMode.Light => ElementTheme.Light,
            SkeinLink.Core.Settings.AppThemeMode.Dark => ElementTheme.Dark,
            _ => RootGrid.ActualTheme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark
        };
    }

    private void Refresh()
    {
        if (_closed) return;
        var s = new Strings(_host.Settings.Language);
        var theme = EffectiveTheme();
        RootGrid.RequestedTheme = theme;
        var palette = SkeinLinkPalette.ForTheme(theme);
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var faint = new SolidColorBrush(Color.FromArgb(115, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));
        var divider = palette.DividerBrush;
        HeaderDivider.Background = SidebarDivider.Background = DetailDivider.Background = divider;

        Title = s.MessagesAndContactsWindowTitle(_host.AndroidDeviceName);
        HeaderTitleText.Text = s.MessagesAndContactsTitle;
        HeaderTitleText.Foreground = palette.OnSurfaceBrush;
        BackIcon.StrokeBrush = palette.OnSurfaceBrush;

        if (_lastBackdropTheme != theme)
        {
            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                AppWindow.TitleBar.ButtonForegroundColor = palette.OnSurface;
                AppWindow.TitleBar.ButtonInactiveForegroundColor = palette.OnSurface;
                AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
                AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            }
            _lastBackdropTheme = theme;
            palette.ApplyBackdrop(RootGrid, GlowStartLayer, GlowEndLayer);
            UpdateGlowRadii();
        }

        var store = _host.PersonalData;
        var section = store.Section;

        var error = store.Error;
        if (_shownError != error)
        {
            _shownError = error;
            OperationError.Message = s.FormatPersonalDataError(error);
            OperationError.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
            OperationError.IsOpen = error is not null;
        }

        bool loadingThread = section == PersonalSection.Messages && store.IsLoadingThread && store.Messages.Count == 0;
        ThreadLoading.IsActive = loadingThread;
        ThreadLoading.Visibility = loadingThread ? Visibility.Visible : Visibility.Collapsed;

        MarkAllReadBtn.Visibility = section == PersonalSection.Messages ? Visibility.Visible : Visibility.Collapsed;
        MarkAllReadBtn.IsEnabled = store.UnreadThreadCount > 0;
        MarkAllReadBtn.Background = palette.SurfaceFillBrush;
        MarkAllReadText.Text = s.MarkAllAsRead;
        MarkAllReadText.Foreground = palette.OnSurfaceBrush;
        MarkAllReadIcon.StrokeBrush = palette.OnSurfaceBrush;
        ToolTipService.SetToolTip(MarkAllReadBtn, s.MarkAllAsReadTooltip);

        SidebarCard.Background = palette.SurfaceFillBrush;
        SidebarCard.BorderBrush = palette.SurfaceStrokeBrush;
        SidebarDeviceHeader.Text = _host.AndroidDeviceName.ToUpperInvariant();
        SidebarDeviceHeader.Foreground = muted;

        NavMessagesText.Text = s.MessagesSectionTitle;
        NavContactsText.Text = s.ContactsSectionTitle;
        NavGoogleMessagesText.Text = s.GoogleMessagesSectionTitle;

        StyleNavButton(NavMessagesBtn, NavMessagesIcon, NavMessagesText, section == PersonalSection.Messages, palette);
        StyleNavButton(NavContactsBtn, NavContactsIcon, NavContactsText, section == PersonalSection.Contacts, palette);
        StyleNavButton(NavGoogleMessagesBtn, NavGoogleMessagesIcon, NavGoogleMessagesText, section == PersonalSection.GoogleMessages, palette);

        int unread = store.UnreadThreadCount;
        UnreadBadge.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        UnreadBadge.Background = palette.PrimaryActionFillBrush;
        UnreadBadgeText.Foreground = palette.PrimaryActionLabelBrush;
        UnreadBadgeText.Text = unread > 99 ? "99+" : unread.ToString();

        FabButton.Background = palette.PrimaryActionFillBrush;
        FabButton.Foreground = palette.PrimaryActionLabelBrush;
        FabIcon.Stroke = palette.PrimaryActionLabelBrush;
        ToolTipService.SetToolTip(FabButton, section == PersonalSection.Contacts ? s.NewContactTitle : s.NewMessageTitle);

        SearchBoxBorder.Background = palette.SurfaceFillBrush;
        UpdateSearchBorder();
        SearchIcon.StrokeBrush = faint;
        SearchTextBox.Foreground = palette.OnSurfaceBrush;
        SearchTextBox.PlaceholderText = s.SearchLabel;

        bool isGm = section == PersonalSection.GoogleMessages;
        ListColumnDef.Width = isGm ? new GridLength(0) : new GridLength(300);
        DetailDivider.Visibility = ListCard.Visibility = isGm ? Visibility.Collapsed : Visibility.Visible;
        DetailCard.Visibility = isGm ? Visibility.Collapsed : Visibility.Visible;
        GoogleMessagesCard.Visibility = isGm ? Visibility.Visible : Visibility.Collapsed;

        if (isGm)
        {
            GoogleMessagesToolbar.BorderBrush = divider;
            GmHintIcon.StrokeBrush = muted;
            GoogleMessagesHintText.Text = s.GoogleMessagesNetworkHint;
            GoogleMessagesHintText.Foreground = muted;
            GmReloadBtn.Content = s.ReloadLabel;
            GmReloadBtn.Foreground = palette.OnSurfaceBrush;
            GmSignOutBtn.Content = s.SignOutLabel;
            GmSignOutBtn.Foreground = palette.OnSurfaceBrush;
            GmFallbackIcon.StrokeBrush = faint;
            GmFallbackText.Text = s.GoogleMessagesUnavailable;
            GmFallbackText.Foreground = muted;
            _ = EnsureGoogleMessagesWebViewAsync();
            return;
        }

        ListCard.Background = DetailCard.Background = null;
        ListCard.BorderBrush = DetailCard.BorderBrush = null;

        string desiredSearch = section == PersonalSection.Contacts ? store.ContactSearchText : store.MessageSearchText;
        if (SearchTextBox.Text != desiredSearch)
        {
            _suppressSearchEvent = true;
            SearchTextBox.Text = desiredSearch;
            _suppressSearchEvent = false;
        }

        string listSig = BuildListSignature(store, section, s, theme);
        if (listSig != _lastListSignature)
        {
            _lastListSignature = listSig;
            RebuildList(store, section, s, palette, muted, faint);
        }

        string detailSig = BuildDetailSignature(store, section, s, theme);
        if (detailSig != _lastDetailSignature || (section == PersonalSection.Messages && ComposerTextBox.Text != store.Draft))
        {
            _lastDetailSignature = detailSig;
            RebuildDetail(store, section, s, palette, muted, faint, divider);
        }
    }

    private void UpdateGlowRadii()
    {
        if (RootGrid.ActualWidth <= 0 || RootGrid.ActualHeight <= 0) return;
        if (GlowStartLayer.Background is RadialGradientBrush start)
        {
            start.RadiusX = 520 / RootGrid.ActualWidth;
            start.RadiusY = 520 / RootGrid.ActualHeight;
        }
        if (GlowEndLayer.Background is RadialGradientBrush end)
        {
            end.RadiusX = 580 / RootGrid.ActualWidth;
            end.RadiusY = 580 / RootGrid.ActualHeight;
        }
    }

    private static void StyleNavButton(Button btn, SkeinIcon icon, TextBlock label, bool selected, SkeinLinkColorSet palette)
    {
        btn.Background = selected
            ? new SolidColorBrush(Color.FromArgb(20, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B))
            : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        icon.StrokeBrush = palette.OnSurfaceBrush;
        label.Foreground = palette.OnSurfaceBrush;
    }

    private string BuildListSignature(PersonalDataStore store, PersonalSection section, Strings s, ElementTheme theme)
    {
        if (section == PersonalSection.Contacts)
        {
            var contacts = store.FilteredContacts();
            return $"C|{(int)s.Language}|{(int)theme}|{store.IsLoading}|{store.Error}|{store.SelectedContactId}|{store.ContactSearchText}|{string.Join(";", contacts.Select(c => $"{c.ContactId}:{c.DisplayName}:{c.Phones.FirstOrDefault()?.Number}:{c.PhotoThumbnail?.GetHashCode() ?? 0}"))}";
        }
        var threads = store.FilteredThreads();
        return $"M|{(int)s.Language}|{(int)theme}|{store.IsLoading}|{store.Error}|{store.SelectedThreadId}|{store.MessageSearchText}|{string.Join(";", threads.Select(t => $"{PersonalDataStore.ConversationId(t)}:{t.DisplayName}:{t.Preview}:{t.Timestamp}:{store.IsUnread(t)}:{t.PhotoThumbnail?.GetHashCode() ?? 0}"))}";
    }

    private void RebuildList(PersonalDataStore store, PersonalSection section, Strings s, SkeinLinkColorSet palette, SolidColorBrush muted, SolidColorBrush faint)
    {
        ListItemsPanel.Children.Clear();
        bool isContacts = section == PersonalSection.Contacts;

        if (isContacts)
        {
            var contacts = store.FilteredContacts();
            bool searching = !string.IsNullOrWhiteSpace(store.ContactSearchText);
            if (store.IsLoading && contacts.Count == 0)
            {
                ShowListEmpty(s.LoadingContacts, string.Empty, "people", true, palette, muted, faint);
                return;
            }
            if (store.Error is not null && contacts.Count == 0)
            {
                ShowListEmpty(s.UnavailableTitle, s.FormatPersonalDataError(store.Error), "people", false, palette, muted, faint);
                return;
            }
            if (contacts.Count == 0)
            {
                ShowListEmpty(searching ? s.NoMatchesTitle : s.NoContactsYet, searching ? s.NoMatchesHint : s.NoContactsHint, "people", false, palette, muted, faint);
                return;
            }

            ListEmptyPanel.Visibility = Visibility.Collapsed;
            var groups = contacts
                .GroupBy(c =>
                {
                    var ch = c.DisplayName.Trim().FirstOrDefault();
                    return ch != '\0' && char.IsLetter(ch) ? char.ToUpper(ch).ToString() : "#";
                })
                .OrderBy(g => g.Key == "#" ? "ZZZ" : g.Key);

            foreach (var group in groups)
            {
                ListItemsPanel.Children.Add(new TextBlock
                {
                    Text = group.Key,
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = faint,
                    Margin = new Thickness(10, 8, 10, 2)
                });
                foreach (var c in group)
                {
                    bool selected = store.SelectedContactId == c.ContactId;
                    ListItemsPanel.Children.Add(BuildContactRow(c, selected, palette, muted));
                }
            }
        }
        else
        {
            var threads = store.FilteredThreads();
            bool searching = !string.IsNullOrWhiteSpace(store.MessageSearchText);
            if (store.IsLoading && threads.Count == 0)
            {
                ShowListEmpty(s.LoadingConversations, string.Empty, "message", true, palette, muted, faint);
                return;
            }
            if (store.Error is not null && threads.Count == 0)
            {
                ShowListEmpty(s.UnavailableTitle, s.FormatPersonalDataError(store.Error), "message", false, palette, muted, faint);
                return;
            }
            if (threads.Count == 0)
            {
                ShowListEmpty(searching ? s.NoMatchesTitle : s.NoConversationsYet, searching ? s.NoMatchesHint : s.NoConversationsHint, "message", false, palette, muted, faint);
                return;
            }

            ListEmptyPanel.Visibility = Visibility.Collapsed;
            foreach (var t in threads)
            {
                string id = PersonalDataStore.ConversationId(t);
                bool selected = store.SelectedThreadId == id;
                bool unread = store.IsUnread(t);
                ListItemsPanel.Children.Add(BuildThreadRow(t, selected, unread, s, palette, muted));
            }
        }
    }

    private void ShowListEmpty(string title, string hint, string icon, bool loading, SkeinLinkColorSet palette, SolidColorBrush muted, SolidColorBrush faint)
    {
        ListEmptyPanel.Visibility = Visibility.Visible;
        ListLoadingRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        ListLoadingRing.IsActive = loading;
        ListEmptyIcon.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
        ListEmptyIcon.IconName = icon;
        ListEmptyIcon.StrokeBrush = faint;
        ListEmptyTitle.Text = title;
        ListEmptyTitle.Foreground = palette.OnSurfaceBrush;
        ListEmptyHint.Text = hint;
        ListEmptyHint.Foreground = muted;
        ListEmptyHint.Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;
    }

    private UIElement BuildContactRow(ContactInfo c, bool selected, SkeinLinkColorSet palette, SolidColorBrush muted)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var avatar = CreateAvatar(c.DisplayName, c.PhotoThumbnail, 42, palette);
        Grid.SetColumn(avatar, 0);

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(c.DisplayName) ? c.Phones.FirstOrDefault()?.Number ?? "?" : c.DisplayName,
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = palette.OnSurfaceBrush,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (c.Phones.Count > 0)
        {
            text.Children.Add(new TextBlock
            {
                Text = PhoneNumberFormatting.FormatForDisplay(c.Phones[0].Number),
                FontSize = 11,
                Foreground = muted,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(avatar);
        grid.Children.Add(text);

        var btn = new Button
        {
            Style = Application.Current.Resources["MacSurfaceButtonStyle"] as Style,
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10),
            Background = selected
                ? new SolidColorBrush(Color.FromArgb(20, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B))
                : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0))
        };
        btn.Click += (_, _) =>
        {
            _host.PersonalData.SelectedContactId = c.ContactId;
            _lastListSignature = string.Empty;
            _lastDetailSignature = string.Empty;
            Refresh();
        };
        return btn;
    }

    private UIElement BuildThreadRow(SmsConversation t, bool selected, bool unread, Strings s, SkeinLinkColorSet palette, SolidColorBrush muted)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var avatar = CreateAvatar(t.DisplayName, t.PhotoThumbnail, 42, palette);
        Grid.SetColumn(avatar, 0);

        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(t.DisplayName) ? PhoneNumberFormatting.FormatForDisplay(t.Address) : t.DisplayName,
            FontSize = 12,
            FontWeight = unread ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = palette.OnSurfaceBrush,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        text.Children.Add(new TextBlock
        {
            Text = t.Preview,
            FontSize = 11,
            Foreground = unread ? palette.OnSurfaceBrush : muted,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        });
        Grid.SetColumn(text, 1);

        if (unread)
        {
            var indicator = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = palette.BrandInkBrush,
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(indicator, 2);
            grid.Children.Add(indicator);
        }

        grid.Children.Add(avatar);
        grid.Children.Add(text);

        var btn = new Button
        {
            Style = Application.Current.Resources["MacSurfaceButtonStyle"] as Style,
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10),
            Background = selected
                ? new SolidColorBrush(Color.FromArgb(20, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B))
                : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0))
        };

        if (!string.IsNullOrEmpty(t.ThreadId))
        {
            var menu = new MenuFlyout();
            var del = new MenuFlyoutItem { Text = s.DeleteConversation, Icon = new SymbolIcon(Symbol.Delete) };
            del.Click += async (_, _) => await ConfirmDeleteConversationAsync(t.ThreadId, s);
            menu.Items.Add(del);
            btn.ContextFlyout = menu;
        }

        btn.Click += (_, _) =>
        {
            _host.PersonalData.SelectedThreadId = PersonalDataStore.ConversationId(t);
            _lastListSignature = string.Empty;
            _lastDetailSignature = string.Empty;
            Refresh();
            if (_host.IsConnected) _ = _host.RequestSmsThreadAsync(t);
        };
        return btn;
    }

    private string BuildDetailSignature(PersonalDataStore store, PersonalSection section, Strings s, ElementTheme theme)
    {
        if (section == PersonalSection.Contacts)
        {
            var c = store.SelectedContact;
            return $"C|{(int)s.Language}|{(int)theme}|{store.IsLoading}|{store.Error}|{c?.ContactId}|{c?.DisplayName}|{string.Join(",", c?.Phones.Select(p => $"{p.Label}:{p.Number}") ?? [])}|{c?.PhotoThumbnail?.GetHashCode() ?? 0}";
        }
        var t = store.SelectedThread;
        var msgs = store.Messages;
        return $"M|{(int)s.Language}|{(int)theme}|{store.IsLoading}|{store.Error}|{_host.HasBulkConnection}|{t is not null}|{t?.ThreadId}|{t?.Address}|{t?.DisplayName}|{string.Join(";", msgs.Select(m => $"{m.MessageId}:{m.Outgoing}:{m.Timestamp}:{m.Body.Length}:{m.AttachmentData?.Length ?? 0}"))}";
    }

    private static StackPanel ActionLabel(string icon, string label, SolidColorBrush brush)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(new SkeinIcon { IconName = icon, Width = 14, Height = 14, StrokeBrush = brush,
            VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = brush });
        return row;
    }

    private void RebuildDetail(PersonalDataStore store, PersonalSection section, Strings s, SkeinLinkColorSet palette, SolidColorBrush muted, SolidColorBrush faint, SolidColorBrush divider)
    {
        if (store.IsLoading && (section == PersonalSection.Contacts ? store.SelectedContact is null : store.SelectedThread is null))
        {
            MessagesDetailPanel.Visibility = ContactDetailPanel.Visibility = DetailEmptyPanel.Visibility = Visibility.Collapsed;
            return;
        }
        if (store.Error is not null && ((section == PersonalSection.Contacts && store.SelectedContact is null) || (section == PersonalSection.Messages && store.SelectedThread is null)))
        {
            MessagesDetailPanel.Visibility = Visibility.Collapsed;
            ContactDetailPanel.Visibility = Visibility.Collapsed;
            DetailEmptyPanel.Visibility = Visibility.Visible;
            DetailEmptyIcon.IconName = section == PersonalSection.Contacts ? "people" : "message";
            DetailEmptyIcon.StrokeBrush = faint;
            DetailEmptyTitle.Text = s.UnavailableTitle;
            DetailEmptyTitle.Foreground = palette.OnSurfaceBrush;
            DetailEmptyHint.Text = s.FormatPersonalDataError(store.Error);
            DetailEmptyHint.Foreground = muted;
            return;
        }

        if (section == PersonalSection.Contacts)
        {
            MessagesDetailPanel.Visibility = Visibility.Collapsed;
            var c = store.SelectedContact;
            if (c is null)
            {
                ContactDetailPanel.Visibility = Visibility.Collapsed;
                DetailEmptyPanel.Visibility = Visibility.Visible;
                DetailEmptyIcon.IconName = "people";
                DetailEmptyIcon.StrokeBrush = faint;
                DetailEmptyTitle.Text = s.NoContactsYet;
                DetailEmptyTitle.Foreground = palette.OnSurfaceBrush;
                DetailEmptyHint.Text = s.NoContactsHint;
                DetailEmptyHint.Foreground = muted;
                return;
            }
            DetailEmptyPanel.Visibility = Visibility.Collapsed;
            ContactDetailPanel.Visibility = Visibility.Visible;
            RebuildContactDetail(c, s, palette, muted);
        }
        else
        {
            ContactDetailPanel.Visibility = Visibility.Collapsed;
            var t = store.SelectedThread;
            if (t is null)
            {
                MessagesDetailPanel.Visibility = Visibility.Collapsed;
                DetailEmptyPanel.Visibility = Visibility.Visible;
                DetailEmptyIcon.IconName = "message";
                DetailEmptyIcon.StrokeBrush = faint;
                DetailEmptyTitle.Text = s.NoConversationsYet;
                DetailEmptyTitle.Foreground = palette.OnSurfaceBrush;
                DetailEmptyHint.Text = s.NoConversationsHint;
                DetailEmptyHint.Foreground = muted;
                return;
            }
            DetailEmptyPanel.Visibility = Visibility.Collapsed;
            MessagesDetailPanel.Visibility = Visibility.Visible;
            RebuildThreadDetail(t, store, s, palette, muted, divider);
        }
    }

    private void RebuildContactDetail(ContactInfo c, Strings s, SkeinLinkColorSet palette, SolidColorBrush muted)
    {
        ContactDetailStack.Children.Clear();

        var avatar = CreateAvatar(c.DisplayName, c.PhotoThumbnail, 92, palette);
        avatar.HorizontalAlignment = HorizontalAlignment.Center;
        ContactDetailStack.Children.Add(avatar);

        ContactDetailStack.Children.Add(new TextBlock
        {
            Text = c.DisplayName,
            FontSize = 19,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = palette.OnSurfaceBrush,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });

        var phonesStack = new StackPanel { Spacing = 10 };
        if (c.Phones.Count == 0)
        {
            phonesStack.Children.Add(new TextBlock
            {
                Text = s.NoNumberLabel,
                FontSize = 13,
                Foreground = muted,
                Margin = new Thickness(16, 14, 16, 14)
            });
        }
        else
        {
            foreach (var p in c.Phones)
            {
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var numStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                numStack.Children.Add(new TextBlock
                {
                    Text = (string.IsNullOrWhiteSpace(p.Label) ? "MOBILE" : p.Label).ToUpperInvariant(),
                    FontSize = 11,
                    Foreground = muted
                });
                numStack.Children.Add(new TextBlock
                {
                    Text = p.Number,
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = palette.OnSurfaceBrush,
                    IsTextSelectionEnabled = true
                });
                Grid.SetColumn(numStack, 0);
                row.Children.Add(numStack);

                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                var msgBtn = new Button
                {
                    Style = Application.Current.Resources["MacSurfaceButtonStyle"] as Style,
                    Content = new SkeinIcon { IconName = "message", Width = 16, Height = 16, StrokeBrush = palette.OnSurfaceBrush },
                    Width = 34, Height = 34,
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(0),
                    FontSize = 12,
                    Foreground = palette.OnSurfaceBrush
                };
                string num = p.Number;
                ToolTipService.SetToolTip(msgBtn, s.MessageActionLabel);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(msgBtn, s.MessageActionLabel);
                msgBtn.Click += (_, _) => OpenThreadForNumber(num);

                var callBtn = new Button
                {
                    Style = Application.Current.Resources["MacSurfaceButtonStyle"] as Style,
                    Content = new SkeinIcon { IconName = "call", Width = 16, Height = 16, StrokeBrush = palette.OnSurfaceBrush },
                    Width = 34, Height = 34,
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(0),
                    FontSize = 12,
                    Foreground = palette.OnSurfaceBrush,
                    IsEnabled = _host.IsConnected
                };
                ToolTipService.SetToolTip(callBtn, s.CallActionLabel);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(callBtn, s.CallActionLabel);
                callBtn.Click += (_, _) => CallRequested?.Invoke(num);

                actions.Children.Add(msgBtn);
                actions.Children.Add(callBtn);
                Grid.SetColumn(actions, 1);
                row.Children.Add(actions);
                phonesStack.Children.Add(new Border
                {
                    Background = palette.SurfaceFillBrush,
                    BorderBrush = palette.SurfaceStrokeBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(13),
                    Padding = new Thickness(13),
                    Child = row
                });
            }
        }
        ContactDetailStack.Children.Add(phonesStack);

        var bottomRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        var editBtn = new Button
        {
            Style = Application.Current.Resources["MacSurfaceButtonStyle"] as Style,
            Content = ActionLabel("pencil", s.EditLabel, palette.OnSurfaceBrush),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 8, 18, 8),
            FontSize = 12.5,
            Foreground = palette.OnSurfaceBrush
        };
        editBtn.Click += async (_, _) => await ShowContactEditorDialogAsync(c, s, palette);

        var delBtn = new Button
        {
            Style = Application.Current.Resources["MacSurfaceButtonStyle"] as Style,
            Content = ActionLabel("trash", s.DeleteLabel, palette.DangerInkBrush),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 8, 18, 8),
            FontSize = 12.5,
            Foreground = palette.DangerInkBrush
        };
        delBtn.Click += async (_, _) => await ConfirmDeleteContactAsync(c.ContactId, s);

        bottomRow.Children.Add(editBtn);
        bottomRow.Children.Add(delBtn);
        ContactDetailStack.Children.Add(bottomRow);

        ContactDetailStack.Children.Add(new TextBlock
        {
            Text = s.ChangesWrittenToAndroid,
            FontSize = 11,
            Foreground = muted,
            TextAlignment = TextAlignment.Center
        });
    }

    private void RebuildThreadDetail(SmsConversation t, PersonalDataStore store, Strings s, SkeinLinkColorSet palette, SolidColorBrush muted, SolidColorBrush divider)
    {
        ThreadHeaderBorder.BorderBrush = divider;
        ThreadHeaderAvatar.Background = palette.SurfaceFillBrush;
        ThreadHeaderInitial.Text = Initials(t.DisplayName);
        ThreadHeaderInitial.Foreground = palette.OnSurfaceBrush;
        ThreadHeaderName.Text = string.IsNullOrWhiteSpace(t.DisplayName) ? PhoneNumberFormatting.FormatForDisplay(t.Address) : t.DisplayName;
        ThreadHeaderName.Foreground = palette.OnSurfaceBrush;
        ThreadHeaderAddress.Text = PhoneNumberFormatting.FormatForDisplay(t.Address);
        ThreadHeaderAddress.Foreground = muted;

        ComposerBorder.BorderBrush = divider;
        AttachMmsIcon.StrokeBrush = palette.OnSurfaceBrush;
        AttachMmsBtn.IsEnabled = _host.HasBulkConnection;
        ToolTipService.SetToolTip(AttachMmsBtn, s.SendAsMms);
        ComposerBoxBorder.Background = palette.SurfaceFillBrush;
        ComposerBoxBorder.BorderBrush = palette.SurfaceStrokeBrush;
        ComposerTextBox.Foreground = palette.OnSurfaceBrush;
        ComposerTextBox.PlaceholderText = s.MessageComposerPlaceholder;
        SendSmsBtn.Background = palette.PrimaryActionFillBrush;
        SendSmsBtn.Foreground = palette.PrimaryActionLabelBrush;
        SendSmsIcon.StrokeBrush = palette.PrimaryActionLabelBrush;
        SendSmsBtn.IsEnabled = !string.IsNullOrWhiteSpace(store.Draft);
        ToolTipService.SetToolTip(SendSmsBtn, s.SendLabel);
        ComposerFooterText.Text = s.SendingFromAsSms(_host.AndroidDeviceName);
        ComposerFooterText.Foreground = muted;

        if (ComposerTextBox.Text != store.Draft)
        {
            _suppressComposerEvent = true;
            ComposerTextBox.Text = store.Draft;
            _suppressComposerEvent = false;
        }

        MessagesBubblesPanel.Children.Clear();
        var msgs = store.Messages;
        var outgoingBg = new SolidColorBrush(Color.FromArgb(34, palette.BrandInk.R, palette.BrandInk.G, palette.BrandInk.B));
        var incomingBg = palette.SurfaceFillBrush;

        foreach (var m in msgs)
        {
            var bubbleContent = new StackPanel { Spacing = 6 };
            if (m.AttachmentData is { Length: > 0 } bytes)
            {
                if (TryCreateBitmapImage(bytes) is { } img)
                {
                    bubbleContent.Children.Add(new Border
                    {
                        CornerRadius = new CornerRadius(11),
                        MaxWidth = 280,
                        MaxHeight = 220,
                        Child = new Image { Source = img, Stretch = Stretch.Uniform, MaxWidth = 280, MaxHeight = 220 }
                    });
                }
                else
                {
                    var chip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                    chip.Children.Add(new SkeinIcon { IconName = "paperclip", Width = 14, Height = 14, StrokeBrush = palette.OnSurfaceBrush });
                    chip.Children.Add(new TextBlock { Text = m.AttachmentName ?? s.AttachmentLabel, FontSize = 12, Foreground = palette.OnSurfaceBrush });
                    bubbleContent.Children.Add(chip);
                }
            }
            else if (!string.IsNullOrEmpty(m.AttachmentMimeType))
            {
                var chip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                chip.Children.Add(new SkeinIcon { IconName = "paperclip", Width = 14, Height = 14, StrokeBrush = palette.OnSurfaceBrush });
                chip.Children.Add(new TextBlock { Text = m.AttachmentName ?? s.AttachmentLabel, FontSize = 12, Foreground = palette.OnSurfaceBrush });
                bubbleContent.Children.Add(chip);
            }

            if (!string.IsNullOrEmpty(m.Body))
            {
                bubbleContent.Children.Add(new TextBlock
                {
                    Text = m.Body,
                    FontSize = 13,
                    Foreground = palette.OnSurfaceBrush,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true
                });
            }

            var dt = DateTimeOffset.FromUnixTimeMilliseconds(m.Timestamp).ToLocalTime();
            bubbleContent.Children.Add(new TextBlock
            {
                Text = dt.ToString("HH:mm"),
                FontSize = 10,
                Foreground = muted,
                HorizontalAlignment = m.Outgoing ? HorizontalAlignment.Right : HorizontalAlignment.Left
            });

            var bubble = new Border
            {
                MaxWidth = 460,
                CornerRadius = new CornerRadius(14),
                Background = m.Outgoing ? outgoingBg : incomingBg,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 7),
                HorizontalAlignment = m.Outgoing ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Child = bubbleContent
            };

            MessagesBubblesPanel.Children.Add(bubble);
        }

        string tid = PersonalDataStore.ConversationId(t);
        if (_lastScrolledThreadId != tid || _lastScrolledMessageCount != msgs.Count)
        {
            _lastScrolledThreadId = tid;
            _lastScrolledMessageCount = msgs.Count;
            _dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_closed || _host.PersonalData.SelectedThreadId != tid) return;
                MessagesScrollViewer.UpdateLayout();
                MessagesScrollViewer.ChangeView(null, MessagesScrollViewer.ScrollableHeight, null, disableAnimation: true);
            });
        }
    }

    private Border CreateAvatar(string name, byte[]? photoBytes, double size, SkeinLinkColorSet palette)
    {
        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = palette.SurfaceFillBrush
        };

        if (photoBytes is { Length: > 0 })
        {
            if (!_avatarCache.TryGetValue(photoBytes, out var bmp))
            {
                bmp = TryCreateBitmapImage(photoBytes);
                if (bmp is not null) _avatarCache.Add(photoBytes, bmp);
            }
            if (bmp is not null)
            {
                border.Background = new ImageBrush { ImageSource = bmp, Stretch = Stretch.UniformToFill };
                return border;
            }
        }

        border.Child = new TextBlock
        {
            Text = Initials(name),
            FontSize = size == 92 ? 28 : 12,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = palette.OnSurfaceBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        return border;
    }

    private static BitmapImage? TryCreateBitmapImage(byte[] bytes)
    {
        try
        {
            var bmp = new BitmapImage();
            using var stream = new InMemoryRandomAccessStream();
            stream.WriteAsync(bytes.AsBuffer()).AsTask().GetAwaiter().GetResult();
            stream.Seek(0);
            bmp.SetSource(stream);
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static string Initials(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var parts = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";
        }
        return char.ToUpperInvariant(parts[0][0]).ToString();
    }

    private void OpenThreadForNumber(string number)
    {
        var store = _host.PersonalData;
        store.Section = PersonalSection.Messages;
        var identity = PhoneNumberFormatting.PhoneIdentity(number);
        var existing = store.Threads.FirstOrDefault(t =>
            identity.Length > 0 && PhoneNumberFormatting.PhoneIdentity(t.Address) == identity);
        if (existing is not null)
        {
            store.SelectedThreadId = PersonalDataStore.ConversationId(existing);
            if (_host.IsConnected) _ = _host.RequestSmsThreadAsync(existing);
        }
        else
        {
            _ = _host.StartSmsThreadAsync(number);
        }
        _lastListSignature = string.Empty;
        _lastDetailSignature = string.Empty;
        Refresh();
    }

    private async Task EnsureGoogleMessagesWebViewAsync()
    {
        if (_webViewInitialized || _webViewInitializing || _closed) return;
        _webViewInitializing = true;
        try
        {
            var userDataDir = Path.Combine(WindowsAppPaths.DefaultDataDirectory, "WebView2", "GoogleMessages");
            Directory.CreateDirectory(userDataDir);
            var env = await CoreWebView2Environment.CreateWithOptionsAsync(
                browserExecutableFolder: null,
                userDataFolder: userDataDir,
                options: new CoreWebView2EnvironmentOptions());
            if (_closed) return;
            await MessagesWebView.EnsureCoreWebView2Async(env);
            if (_closed) return;
            MessagesWebView.CoreWebView2.Settings.UserAgent = DesktopUserAgent;
            MessagesWebView.Source = new Uri(GoogleMessagesUrl);
            GmFallbackPanel.Visibility = Visibility.Collapsed;
            MessagesWebView.Visibility = Visibility.Visible;
            _webViewInitialized = true;
        }
        catch
        {
            if (_closed) return;
            MessagesWebView.Visibility = Visibility.Collapsed;
            GmFallbackPanel.Visibility = Visibility.Visible;
        }
        finally
        {
            _webViewInitializing = false;
        }
    }

    private async Task ShowContactEditorDialogAsync(ContactInfo? existing, Strings s, SkeinLinkColorSet palette)
    {
        var dialog = new ContentDialog();
        var nameBox = new TextBox
        {
            MinHeight = 40, CornerRadius = new CornerRadius(10),
            PlaceholderText = s.ContactNameLabel,
            Text = existing?.DisplayName ?? string.Empty
        };

        var phoneRows = new List<(TextBox LabelBox, TextBox NumberBox, Grid Row)>();
        var phonesPanel = new StackPanel { Spacing = 8 };

        void Validate() => dialog.IsSecondaryButtonEnabled = !string.IsNullOrWhiteSpace(nameBox.Text) &&
            phoneRows.Any(r => PhoneNumberFormatting.HasNumber(r.NumberBox.Text));

        nameBox.TextChanged += (_, _) => Validate();

        void AddPhoneRow(string label, string number)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lbl = new TextBox { MinHeight = 40, CornerRadius = new CornerRadius(10), Text = label == "mobile" ? s.MobileLabel : label, PlaceholderText = s.NumberLabelTitle };
            var num = new TextBox { MinHeight = 40, CornerRadius = new CornerRadius(10), Text = number, PlaceholderText = "+7 …" };
            num.TextChanged += (_, _) => Validate();
            PhoneNumberField.Attach(num);

            var rm = new Button
            {
                Style = Application.Current.Resources["MacClearButtonStyle"] as Style,
                Content = new SkeinIcon { IconName = "minus-circle", Width = 14, Height = 14, StrokeBrush = palette.DangerInkBrush },
                Width = 34,
                Height = 34,
                Padding = new Thickness(0)
            };
            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(num, 1);
            Grid.SetColumn(rm, 2);
            row.Children.Add(lbl);
            row.Children.Add(num);
            row.Children.Add(rm);

            var entry = (lbl, num, row);
            phoneRows.Add(entry);
            phonesPanel.Children.Add(row);

            rm.Click += (_, _) =>
            {
                if (phoneRows.Count <= 1)
                {
                    lbl.Text = s.MobileLabel;
                    num.Text = string.Empty;
                    return;
                }
                phoneRows.Remove(entry);
                phonesPanel.Children.Remove(row);
                Validate();
            };
        }

        if (existing is not null && existing.Phones.Count > 0)
        {
            foreach (var p in existing.Phones) AddPhoneRow(p.Label, p.Number);
        }
        else
        {
            AddPhoneRow(s.MobileLabel, string.Empty);
        }

        var addBtn = new Button
        {
            Content = s.AddNumberLabel,
            FontSize = 12.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            MinHeight = 34,
            Style = Application.Current.Resources["MacSurfaceButtonStyle"] as Style,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 6, 12, 6)
        };
        addBtn.Click += (_, _) => AddPhoneRow(s.MobileLabel, string.Empty);

        var body = new StackPanel { Spacing = 12, MinWidth = 376 };
        body.Children.Add(nameBox);
        body.Children.Add(new TextBlock { Text = s.NumbersLabel, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        body.Children.Add(phonesPanel);
        body.Children.Add(addBtn);
        body.Children.Add(new TextBlock { Text = s.SavedOnAndroid, FontSize = 11, Opacity = 0.7 });

        dialog.XamlRoot = RootGrid.XamlRoot;
        dialog.Title = existing is null ? s.NewContactTitle : s.EditContactTitle;
        dialog.Content = new ScrollViewer { Content = body, MaxHeight = 420 };
        dialog.PrimaryButtonText = s.Cancel;
        dialog.SecondaryButtonText = s.SaveButton;
        Validate();
        var result = await ShowDialogAsync(dialog);
        if (result == ContentDialogResult.Secondary)
        {
            var phones = phoneRows
                .Select(r => new ContactPhone(
                    string.IsNullOrWhiteSpace(r.LabelBox.Text) ? s.MobileLabel : r.LabelBox.Text.Trim(),
                    PhoneNumberFormatting.NormalizeInput(r.NumberBox.Text)))
                .Where(p => PhoneNumberFormatting.HasNumber(p.Number))
                .ToList();
            if (!string.IsNullOrWhiteSpace(nameBox.Text) && phones.Count > 0)
            {
                _ = _host.SaveContactAsync(existing?.ContactId ?? string.Empty, nameBox.Text, phones);
            }
        }
    }

    private async Task ShowNewMessageDialogAsync(Strings s)
    {
        var numBox = new TextBox { MinHeight = 40, CornerRadius = new CornerRadius(10), PlaceholderText = "+7 …" };
        PhoneNumberField.Attach(numBox);

        var body = new StackPanel { Spacing = 12, MinWidth = 376 };
        body.Children.Add(numBox);

        var contacts = _host.PersonalData.Contacts.Where(c => c.Phones.Count > 0).ToList();
        if (contacts.Count > 0)
        {
            body.Children.Add(new TextBlock { Text = s.OrPickContact, FontSize = 12, Opacity = 0.75 });
            var listPanel = new StackPanel { Spacing = 2 };
            foreach (var c in contacts)
            {
                foreach (var p in c.Phones)
                {
                    var pickBtn = new Button
                    {
                        Style = Application.Current.Resources["MacClearButtonStyle"] as Style,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Content = $"{c.DisplayName} · {PhoneNumberFormatting.FormatForDisplay(p.Number)}",
                        MinHeight = 44,
                        Padding = new Thickness(10, 6, 10, 6)
                    };
                    string chosen = p.Number;
                    pickBtn.Click += (_, _) => numBox.Text = chosen;
                    listPanel.Children.Add(pickBtn);
                }
            }
            body.Children.Add(new ScrollViewer { MaxHeight = 190, Content = listPanel });
        }

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = s.NewMessageTitle,
            Content = body,
            PrimaryButtonText = s.Cancel,
            SecondaryButtonText = s.StartConversation
        };

        dialog.IsSecondaryButtonEnabled = PhoneNumberFormatting.HasNumber(numBox.Text);
        numBox.TextChanged += (_, _) => dialog.IsSecondaryButtonEnabled = PhoneNumberFormatting.HasNumber(numBox.Text);
        var result = await ShowDialogAsync(dialog);
        if (result == ContentDialogResult.Secondary && PhoneNumberFormatting.HasNumber(numBox.Text))
        {
            OpenThreadForNumber(PhoneNumberFormatting.NormalizeInput(numBox.Text));
        }
    }

    private async Task<bool> ConfirmDeletionAsync(string title, string body, Strings s)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = title,
            Content = body,
            PrimaryButtonText = s.Cancel,
            SecondaryButtonText = s.DeleteLabel,
            DefaultButton = ContentDialogButton.None
        };
        return await ShowDialogAsync(dialog, confirmDeletion: true) == ContentDialogResult.Secondary;
    }

    private async Task ConfirmDeleteContactAsync(string contactId, Strings s)
    {
        if (await ConfirmDeletionAsync(s.DeleteContactTitle, s.DeleteContactBody, s))
            _ = _host.DeleteContactAsync(contactId);
    }

    private async Task ConfirmDeleteConversationAsync(string threadId, Strings s)
    {
        if (await ConfirmDeletionAsync(s.DeleteConversationTitle, s.DeleteConversationBody, s))
            _ = _host.DeleteSmsAsync($"thread:{threadId}");
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => Close();

    private void MarkAllReadBtn_Click(object sender, RoutedEventArgs e) => _host.PersonalData.MarkAllRead();

    private void NavMessagesBtn_Click(object sender, RoutedEventArgs e) => FocusSection(PersonalSection.Messages);
    private void NavContactsBtn_Click(object sender, RoutedEventArgs e) => FocusSection(PersonalSection.Contacts);
    private void NavGoogleMessagesBtn_Click(object sender, RoutedEventArgs e) => FocusSection(PersonalSection.GoogleMessages);

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearchEvent) return;
        if (_host.PersonalData.Section == PersonalSection.Contacts)
            _host.PersonalData.ContactSearchText = SearchTextBox.Text;
        else
            _host.PersonalData.MessageSearchText = SearchTextBox.Text;
        _lastListSignature = string.Empty;
        Refresh();
    }

    private async void FabButton_Click(object sender, RoutedEventArgs e)
    {
        var s = new Strings(_host.Settings.Language);
        var palette = SkeinLinkPalette.ForTheme(EffectiveTheme());
        if (_host.PersonalData.Section == PersonalSection.Contacts)
            await ShowContactEditorDialogAsync(null, s, palette);
        else
            await ShowNewMessageDialogAsync(s);
    }

    private void ComposerTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressComposerEvent) return;
        _host.PersonalData.Draft = ComposerTextBox.Text;
        SendSmsBtn.IsEnabled = !string.IsNullOrWhiteSpace(ComposerTextBox.Text);
    }

    private void ComposerTextBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
            if (!shift.HasFlag(CoreVirtualKeyStates.Down))
            {
                e.Handled = true;
                SendCurrentSms();
            }
        }
    }

    private void SendSmsBtn_Click(object sender, RoutedEventArgs e) => SendCurrentSms();

    private void SendCurrentSms()
    {
        var thread = _host.PersonalData.SelectedThread;
        if (thread is null || string.IsNullOrWhiteSpace(_host.PersonalData.Draft)) return;
        _ = _host.SendSmsAsync(thread.Address, _host.PersonalData.Draft);
    }

    private async void AttachMmsBtn_Click(object sender, RoutedEventArgs e)
    {
        var thread = _host.PersonalData.SelectedThread;
        if (thread is null || !_host.HasBulkConnection) return;

        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        if (_host.PersonalData.SelectedThreadId != PersonalDataStore.ConversationId(thread)) return;
        _ = _host.SendMmsAsync(thread.Address, file.Path, _host.PersonalData.Draft);
    }

    private void GmReloadBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_webViewInitialized && MessagesWebView.CoreWebView2 is not null)
            MessagesWebView.Reload();
        else
            _ = EnsureGoogleMessagesWebViewAsync();
    }

    private async void GmSignOutBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_webViewInitialized && MessagesWebView.CoreWebView2 is not null)
        {
            await MessagesWebView.CoreWebView2.Profile.ClearBrowsingDataAsync();
            MessagesWebView.CoreWebView2.Navigate(GoogleMessagesUrl);
        }
    }
}

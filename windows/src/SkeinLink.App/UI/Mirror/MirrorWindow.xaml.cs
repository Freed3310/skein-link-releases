using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.Core.Mirror;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Settings;
using SkeinLink.Platform.Windows.Mirror;
using SkeinLink.Transports;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.Imaging;
using Windows.UI;
using WinRT.Interop;

namespace SkeinLink.App.UI.Mirror;

public sealed partial class MirrorWindow : Window
{
    private readonly SkeinLinkHost _host;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private enum Source { None, Android, PC }
    private Source _selected;
    private bool _shutdown, _live, _choosing, _control, _pending, _dialog;
    private ScreenBroadcast? _cast;
    private int _width, _height, _angle, _request;
    private string? _error, _snapshot;
    private long _start;
    private WriteableBitmap? _bitmap;
    private byte[]? _pixels;
    private bool IsPC => _selected == Source.PC;
    private bool Streaming => _live || _cast != null;
    private bool Ru => _host.Settings.Language == AppLanguage.Ru;
    private string T(string en, string ru) => Ru ? ru : en;
    private static Visibility V(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private ElementTheme Theme => _host.Settings.Theme switch
    {
        AppThemeMode.Light => ElementTheme.Light, AppThemeMode.Dark => ElementTheme.Dark, _ => RootGrid.ActualTheme
    };
    private string WindowState => $"{Theme}|{Ru}|{_host.AndroidDeviceName}|{_host.HasBulkConnection}";
    private string _appearance = "";

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    private double Scale => GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96d;

    internal MirrorWindow(SkeinLinkHost host)
    {
        _host = host;
        InitializeComponent();
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleDragRegion);
        }
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int w = (int)(980 * Scale), h = (int)(760 * Scale);
        AppWindow.ResizeClient(new SizeInt32(w, h));
        AppWindow.Move(new PointInt32(work.X + Math.Max(0, (work.Width - AppWindow.Size.Width)/2),
            work.Y + Math.Max(0, (work.Height - AppWindow.Size.Height)/2)));
        AppWindow.Changed += (_, e) =>
        {
            if (_shutdown || !e.DidSizeChange || AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored }) return;
            var size = AppWindow.ClientSize;
            int minW = (int)(900 * Scale), minH = (int)(680 * Scale);
            if (size.Width > 0 && size.Height > 0 && (size.Width < minW || size.Height < minH))
                AppWindow.ResizeClient(new SizeInt32(Math.Max(size.Width,minW), Math.Max(size.Height,minH)));
        };
        AppWindow.Closing += (_, e) =>
        {
            if (_shutdown) return;
            e.Cancel = true;
            HideSetup();
            AppWindow.Hide();
            if (!Streaming) _timer.Stop();
        };
        _timer.Tick += (_, _) => { if (_appearance != WindowState) Refresh(); else StatusText(); };
        _typing.Tick += (_, _) => FlushText();
        RootGrid.PreviewKeyDown += OnKey;
        RootGrid.CharacterReceived += OnCharacter;
        RootGrid.ActualThemeChanged += (_, _) => Refresh();
        Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated) CancelPointer(); };
        Refresh();
    }

    internal void Show()
    {
        Refresh();
        _timer.Start();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        AppWindow.Show();
        SkeinLink.App.UI.StartPanel.StartPanelNative.BringWindowToForeground(WindowNative.GetWindowHandle(this));
        Activate();
    }

    internal void Shutdown()
    {
        _shutdown = true;
        _timer.Stop();
        CancelPointer();
        StopPC();
        Close();
    }

    private void Fade(FrameworkElement element)
    {
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
        var animation = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(200),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        Storyboard.SetTarget(animation, element);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var story = new Storyboard();
        story.Children.Add(animation);
        if (element == Overlay || element == Navigation)
        {
            var offset = new TranslateTransform();
            ((FrameworkElement)(element == Overlay ? Panel : Navigation)).RenderTransform = offset;
            var slide = new DoubleAnimation { From = element == Overlay ? 14 : -8, To = 0,
                Duration = TimeSpan.FromMilliseconds(220), EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(slide, offset);
            Storyboard.SetTargetProperty(slide, "Y");
            story.Children.Add(slide);
        }
        story.Begin();
    }

    private void Select(Source source)
    {
        if (_selected == source || Streaming || _choosing) return;
        _request++;
        _pending = false;
        _error = _snapshot = null;
        _selected = source;
        _angle = _width = _height = 0;
        Refresh();
        Fade(Body);
    }
    internal void SelectAndroid() => Select(Source.Android);
    internal void SelectPC() => Select(Source.PC);
    private void Android_Click(object sender, RoutedEventArgs args) => SelectAndroid();
    private void Pc_Click(object sender, RoutedEventArgs args) => SelectPC();

    private void Refresh()
    {
        if (_shutdown) return;
        if (_disconnectedError && _host.HasBulkConnection) { _disconnectedError = false; _error = null; }
        RootGrid.RequestedTheme = _host.Settings.Theme == AppThemeMode.System ? ElementTheme.Default : Theme;
        _appearance = WindowState;
        var p = SkeinLinkPalette.ForTheme(Theme);
        if (AppWindowTitleBar.IsCustomizationSupported()) {
            var tb = AppWindow.TitleBar;
            tb.ButtonForegroundColor = p.OnSurface;
            tb.ButtonHoverForegroundColor = p.OnSurface;
            tb.ButtonPressedForegroundColor = p.OnSurface;
            tb.ButtonHoverBackgroundColor = Color.FromArgb(20, p.OnSurface.R, p.OnSurface.G, p.OnSurface.B);
            tb.ButtonPressedBackgroundColor = Color.FromArgb(36, p.OnSurface.R, p.OnSurface.G, p.OnSurface.B);
            tb.ButtonInactiveForegroundColor = Color.FromArgb(140, p.OnSurface.R, p.OnSurface.G, p.OnSurface.B);
        }
        ApplyBackdropGradients(p);
        SolidColorBrush Ink(byte a) => new(Color.FromArgb(a,p.OnSurface.R,p.OnSurface.G,p.OnSurface.B));
        var clear = Ink(0);
        bool android = _selected == Source.Android, empty = _selected == Source.None;
        Heading.Text = T("Screen Streaming","Трансляция экрана");
        Title = Caption.Text = _host.AndroidDeviceName + " – " + Heading.Text;
        Choose.Text = T("Choose what you want to stream:", "Выберите, что хотите транслировать:");
        Caption.Foreground = Choose.Foreground = Ink(168);
        Heading.Foreground = StateTitle.Foreground = p.OnSurfaceBrush;
        Divider.Background = Ink(26);
        EmptyLabel.Text = T("Select a screen above to begin","Выберите экран для начала трансляции");
        EmptyIcon.StrokeBrush = EmptyLabel.Foreground = Ink(122);
        Empty.Visibility = V(empty);
        Stage.Visibility = Toolbar.Visibility = Playback.Visibility = V(!empty);
        Glass.Background = p.SurfaceFillBrush;
        Glass.BorderBrush = p.SurfaceStrokeBrush;
        Glass.CornerRadius = new CornerRadius(IsPC ? 13 : 20);
        DropOutline.Stroke = p.BrandInkBrush;
        DisplayIcon.IconName = IsPC ? "mirror-pc" : "screen";
        DisplayIcon.StrokeBrush = Hint.Foreground = Ink(140);
        Hint.Text = IsPC ? T("PC preview appears here","Здесь появится предпросмотр экрана PC")
            : T("Live preview appears here","Здесь появится изображение с Android");
        Placeholder.Visibility = V(_bitmap == null);
        void Icon(Button b, string name, string label, string? text = null, bool active = false, int size = 18)
        {
            var brush = b == Stop ? p.DangerInkBrush : p.OnSurfaceBrush;
            var icon = new SkeinIcon { IconName = name, Width = size, Height = size, StrokeBrush = brush, VerticalAlignment = VerticalAlignment.Center };
            b.Foreground = brush;
            b.Background = active ? Ink(22) : b == Info || b == ClosePanel ? clear : p.SurfaceFillBrush;
            b.BorderBrush = b == Info || b == ClosePanel ? clear : p.SurfaceStrokeBrush;
            if (text == null) b.Content = icon;
            else
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
                row.Children.Add(icon);
                row.Children.Add(new TextBlock { Text = text, FontSize = b == Setup || b == Wifi ? 11 : 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = brush, VerticalAlignment = VerticalAlignment.Center });
                b.Content = row;
            }
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b,label);
            if (text == null || b == Stop) ToolTipService.SetToolTip(b,label);
        }
        string a = T("Stream Android screen","Транслировать экран Android");
        string pc = T("Stream this PC's screen","Транслировать экран этого PC");
        string gear = T("Start from PC without confirmation","Запуск с PC без подтверждения");
        Icon(Android,"iphone",a,a,android,16);
        Icon(Pc,"mirror-pc",pc,pc,IsPC,17);
        Android.IsEnabled = _cast == null && !_choosing;
        Pc.IsEnabled = !_live;
        Icon(Info,"info",T("Streaming quality","Качество трансляции"));
        Icon(Setup,"gear",gear,gear,false,14);
        Setup.Visibility = V(android && !_live);
        Icon(ControlButton,"mirror-control",T("Remote control","Удалённое управление"),active:_control);
        Icon(Unlock,"mirror-unlock",T("Enter Android PIN or password","Ввести PIN или пароль Android"));
        Icon(Rotate,"mirror-rotate",T("Rotate","Повернуть"));
        Icon(Photo,"mirror-photo",T("Save screenshot","Сохранить снимок экрана"));
        Icon(Full,"mirror-full",T("Full screen","На весь экран"));
        Icon(Back,"mirror-back",T("Android back","Назад"));
        Icon(Home,"mirror-home",T("Android home","Домой"));
        Icon(Recent,"mirror-recent",T("Android recent apps","Недавние приложения"));
        foreach (var b in new[] {ControlButton,Unlock,Rotate,Photo,Full,Back,Home,Recent})
        {
            b.Width = b.Height = 38;
            b.Visibility = V(android || b == Full);
        }
        ControlButton.IsEnabled = Unlock.IsEnabled = _live;
        Navigation.Visibility = V(_control);
        Start.Visibility = V(!Streaming);
        Stop.Visibility = V(Streaming);
        Start.IsEnabled = !_choosing && !_pending;
        Start.Background = Configure.Background = PairButton.Background = p.PrimaryActionFillBrush;
        Start.Foreground = Configure.Foreground = PairButton.Foreground = p.PrimaryActionLabelBrush;
        Start.Content = T("Start streaming","Начать трансляцию");
        Icon(Stop,"stop",T("Stop screen streaming","Остановить трансляцию"),T("Stop streaming","Остановить трансляцию"),false,13);
        Detail.Foreground = _error != null ? p.DangerInkBrush : Ink(189);
        Saved.Visibility = V(_snapshot != null);
        Saved.Foreground = Ink(166);
        SavedLabel.Text = _snapshot == null ? "" : T("Saved to ", "Сохранено в ") + Path.GetFileName(_snapshot);
        ToolTipService.SetToolTip(Saved,T("Show in Explorer","Показать в Проводнике"));
        Playback.Children.Remove(Status);
        Playback.Children.Insert(IsPC ? 0 : Playback.Children.Count, Status);
        var scrimColor = Theme == ElementTheme.Light ? p.OnSurface : p.PrimaryActionLabel;
        Overlay.Background = new SolidColorBrush(Color.FromArgb(80, scrimColor.R, scrimColor.G, scrimColor.B));
        Panel.Background = new SolidColorBrush(p.BackdropMiddle);
        Panel.BorderBrush = p.GlassBorderBrush;
        PanelTitle.Text = gear;
        PanelTitle.Foreground = p.OnSurfaceBrush;
        Icon(ClosePanel,"close",T("Close","Закрыть"));
        ClosePanel.Height = ClosePanel.Width = 32;
        Instructions.Foreground = SetupNote.Foreground = SetupState.Foreground = Ink(180);
        Instructions.Text = T("Enable USB or Wireless debugging in Android developer options. Connect to this PC, authorize it on Android, then choose Set up PC start. You can turn debugging off afterwards. Keep Skein Link accessibility enabled.",
            "В настройках разработчика Android включите отладку по USB или Wi-Fi. Подключите Android к PC, разрешите подключение на Android и нажмите «Настроить запуск». После настройки отладку можно отключить. Оставьте включёнными специальные возможности Skein Link.");
        SetupNote.Text = T("Without setup, start on Android and approve screen sharing there.","Можно начать трансляцию на Android и подтвердить системный запрос без настройки.");
        Configure.Content = T("Set up PC start","Настроить запуск");
        string wifi = T("Connect over Wi-Fi","Подключиться по Wi-Fi");
        Icon(Wifi,Pair.Visibility == Visibility.Visible ? "chevron-up" : "chevron-down",wifi,wifi,false,13);
        PairNote.Text = T("In Android Wireless debugging, choose Pair device with pairing code. Enter the address and code below.",
            "На Android в разделе «Отладка по Wi-Fi» выберите «Подключить устройство с помощью кода сопряжения». Введите адрес и код ниже.");
        PairNote.Foreground = Instructions.Foreground;
        PairNote.Visibility = Pair.Visibility;
        Endpoint.Header = T("Android address and port","Адрес и порт Android");
        Endpoint.PlaceholderText = "192.168.1.2:12345";
        Code.Header = Code.PlaceholderText = T("Pairing code","Код сопряжения");
        PairButton.Content = T("Connect","Подключиться");
        StatusText();
        Layout();
    }

    private void StatusText()
    {
        string elapsed = TimeSpan.FromMilliseconds(Environment.TickCount64 - _start).ToString(@"hh\:mm\:ss");
        StateTitle.Text = IsPC ? _choosing ? T("Choose a screen or window","Выберите экран или окно")
            : Streaming ? T("This PC is streaming its screen","Этот PC транслирует свой экран")
            : _error != null ? T("Screen streaming is unavailable","Трансляция экрана недоступна")
            : T("Ready to stream this PC","PC готов к трансляции")
            : (Streaming ? T("Streaming from ","Трансляция с ") : T("Waiting for ","Ожидание ")) + _host.AndroidDeviceName;
        Detail.Text = _error ?? (IsPC ? Streaming ? elapsed : T("Android will be notified after streaming starts","После запуска Android получит уведомление")
            : Streaming ? T("Connected","Подключено") + " · " + _host.ActiveTransportDisplayName + " · " + elapsed
            : _pending ? T("Waiting for Android…","Ожидание подтверждения Android…") : T("Start here or on Android","Запустите трансляцию здесь или на Android"));
    }

    private void LayoutChanged(object sender, SizeChangedEventArgs e) => Layout();
    private void Layout()
    {
        if (Playback == null || Body.ActualHeight < 120) return;
        double ratio = _width == 0 ? IsPC ? 1.6 : 9d/16 : (double)_width/_height;
        if (_angle % 180 != 0) ratio = 1 / ratio;
        bool portrait = !IsPC && ratio < 1;
        Playback.HorizontalAlignment = portrait ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        Playback.Width = portrait ? 260 : 500;
        Playback.Margin = new Thickness(0,0,portrait ? 12 : 0,16);
        double h = portrait ? Math.Min(Body.ActualHeight-24,(Body.ActualWidth-560)/ratio)
            : Math.Min(Body.ActualHeight-90-Playback.ActualHeight,(Body.ActualWidth-56)/ratio);
        if (IsPC) h = Math.Min(h,Math.Min(420,720 / ratio));
        h = Math.Max(60,h);
        Stage.Width = h * ratio;
        Stage.Height = h;
        Stage.Margin = new Thickness(0,portrait ? (Body.ActualHeight-h)/2 : 62,0,0);
        Rotation.Angle = _angle;
        Picture.Width = (_angle % 180 == 0 ? Stage.Width : Stage.Height)-12;
        Picture.Height = (_angle % 180 == 0 ? Stage.Height : Stage.Width)-12;
        Canvas.SetLeft(Picture,(Stage.Width-12-Picture.Width)/2);
        Canvas.SetTop(Picture,(Stage.Height-12-Picture.Height)/2);
    }
    private void ApplyBackdropGradients(SkeinLinkColorSet palette)
    {
        RootGrid.Background = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = palette.BackdropTop, Offset = 0 },
                new GradientStop { Color = palette.BackdropMiddle, Offset = 0.55 },
                new GradientStop { Color = palette.BackdropBottom, Offset = 1 }
            }
        };
        GlowStartLayer.Background = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0.7, 0.7),
            GradientStops =
            {
                new GradientStop { Color = palette.BackdropGlowStart, Offset = 0 },
                new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 1 }
            }
        };
        GlowEndLayer.Background = new LinearGradientBrush
        {
            StartPoint = new Point(1, 0),
            EndPoint = new Point(0.3, 0.8),
            GradientStops =
            {
                new GradientStop { Color = palette.BackdropGlowEnd, Offset = 0 },
                new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 1 }
            }
        };
    }

}

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using SkeinLink.App.Localization;
using SkeinLink.App.Notifications;
using SkeinLink.App.UI.Personal;
using SkeinLink.App.UI.StartPanel;
using SkeinLink.Core.Updates;
using SkeinLink.Platform.Windows.Personal;
using SkeinLink.Platform.Windows.Security;
using SkeinLink.Platform.Windows.Shell;
using SkeinLink.Transports;

namespace SkeinLink.App;

public partial class App : Application
{
    private SkeinLinkHost? _host;
    private AppUpdateStore? _updates;
    private WindowsAppNotificationPresenter? _notificationPresenter;
    private MainWindow? _mainWindow;
    private StartPanelController? _startPanel;
    private Win32TrayIcon? _trayIcon;
    private DispatcherQueue? _dispatcherQueue;
    private readonly WindowsCallRingtonePlayer _ringtonePlayer = new();
    private CallAudioClient? _audio;
    private CallPopupWindow? _callPopup;
    private string? _dismissedCallNumber;
    private bool _exiting;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => { _host?.ReleaseAllControlInputSync(); LogCrash("XamlUnhandled", e.Exception); };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { _host?.ReleaseAllControlInputSync(); LogCrash("DomainUnhandled", e.ExceptionObject as Exception, e.ExceptionObject?.ToString()); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _host?.ReleaseAllControlInputSync();
        TaskScheduler.UnobservedTaskException += (_, e) => LogCrash("UnobservedTask", e.Exception);
    }

    private static void LogCrash(string kind, Exception? ex, string? fallback = null)
    {
        try
        {
            Directory.CreateDirectory(WindowsAppPaths.DefaultDataDirectory);
            var path = Path.Combine(WindowsAppPaths.DefaultDataDirectory, "crash.log");
            File.AppendAllText(path, $"[{DateTimeOffset.Now:O}] {kind}: {ex?.ToString() ?? fallback}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }

    private readonly ShareActivation _activation = new("SkeinLink.Desktop");

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        var cmdArgs = Environment.GetCommandLineArgs();
        bool quitRequested = cmdArgs.Skip(1).Any(a => string.Equals(a, "--quit", StringComparison.OrdinalIgnoreCase));
        bool autostart = cmdArgs.Skip(1).Any(a => string.Equals(a, LaunchAtLogin.AutostartArg, StringComparison.OrdinalIgnoreCase));
        string sharePath = string.Empty;
        for (int i = 1; i + 1 < cmdArgs.Length; i++)
        {
            if (string.Equals(cmdArgs[i], "--share", StringComparison.OrdinalIgnoreCase))
            {
                sharePath = cmdArgs[i + 1];
                break;
            }
        }

        if (quitRequested)
        {
            if (!_activation.IsPrimary)
            {
                try { await _activation.RequestQuitAsync(); }
                catch (Exception ex) { LogCrash("QuitRequest", ex); }
            }
            _activation.Dispose();
            Exit();
            return;
        }

        if (!_activation.IsPrimary)
        {
            if (!autostart || sharePath.Length > 0)
            {
                try { await _activation.ForwardAsync(sharePath); }
                catch (Exception ex) { LogCrash("ShareActivation", ex); }
            }
            _activation.Dispose();
            Exit();
            return;
        }

        _ = _activation.ListenAsync(payload =>
        {
            if (payload == ShareActivation.QuitToken)
            {
                _dispatcherQueue?.TryEnqueue(ExitGracefully);
                return;
            }
            _dispatcherQueue?.TryEnqueue(() => _mainWindow?.ActivateShare(payload));
        });

        var notifLogPath = Path.Combine(WindowsAppPaths.DefaultDataDirectory, "notifications.log");
        _notificationPresenter = new WindowsAppNotificationPresenter(
            () => _host?.Settings.Language == SkeinLink.Core.Settings.AppLanguage.Ru,
            msg =>
            {
                try
                {
                    Directory.CreateDirectory(WindowsAppPaths.DefaultDataDirectory);
                    File.AppendAllText(notifLogPath, $"[{DateTimeOffset.Now:O}] {msg}{Environment.NewLine}");
                }
                catch { }
            });
        _notificationPresenter.Initialize();

        _host = new SkeinLinkHost(notificationPresenter: _notificationPresenter);
        _updates = new AppUpdateStore(ct => GitHubReleases.CheckAsync(AppVersionHelper.InstalledVersion, cancellationToken: ct));
        _mainWindow = new MainWindow(_host, _updates);
        _startPanel = new StartPanelController(_host, _dispatcherQueue, _mainWindow);

        _trayIcon = new Win32TrayIcon("Skein Link", visible: _host.Settings.ShowTrayIcon);
        _trayIcon.LeftClicked += () => _dispatcherQueue?.TryEnqueue(ShowMainWindow);
        _trayIcon.MenuItems = () =>
        {
            var s = new Strings(_host.Settings.Language);
            bool paired = _host.IsPaired && !_host.AwaitingPairingActivation && !_host.PairingSucceeded;
            bool clipboard = _host.Settings.ClipboardSyncEnabled;
            return [
                new(TrayCommand.Home, s.TrayStatus(_host.IsPaired, _host.IsConnected, _host.AndroidDeviceName)),
                new(TrayCommand.Files, s.SendFilesSheetTitle, paired),
                new(TrayCommand.Mirror, s.SecMirror, paired && _host.IsConnected),
                new(TrayCommand.Clipboard, s.TrayClipboard(clipboard), paired && !_host.FocusMode.IsActive, clipboard),
                new(TrayCommand.Notifications, s.NotificationsTitle, paired),
                new(TrayCommand.Settings, s.Settings, paired),
                new(TrayCommand.Updates, s.CheckForUpdates),
                new(TrayCommand.Exit, s.TrayExit)
            ];
        };
        _trayIcon.ClockChanged += () => _dispatcherQueue?.TryEnqueue(() => _host.RefreshVisibleQr());
        _trayIcon.CommandRequested += command => _dispatcherQueue?.TryEnqueue(() =>
        {
            if (_exiting) return;
            if (command == TrayCommand.Exit) ExitGracefully();
            else _mainWindow.RunTrayCommand(command);
        });

        _host.StateChanged += OnStateChanged;
        _host.UniversalControlStateChanged += OnStateChanged;
        _host.FeedbackToastRequested += OnFeedbackToast;
        _audio = new CallAudioClient(_dispatcherQueue);
        _audio.Changed += route => _callPopup?.SetRoute(route);
        _host.CallStateChanged += OnCallStateChanged;
        _updates.StateChanged += OnStateChanged;
        _mainWindow.CallSettingsChanged += UpdateCallPresentation;
        _ = _host.StartAsync();
        _updates.CheckOnLaunch();

        RefreshUI();
        if (!autostart || sharePath.Length > 0)
        {
            _mainWindow.ActivateShare(sharePath);
        }
    }

    private void OnStateChanged() => _dispatcherQueue?.TryEnqueue(RefreshUI);
    private void OnFeedbackToast(string msg) => _dispatcherQueue?.TryEnqueue(() => _mainWindow?.ShowToast(msg));
    private void OnCallStateChanged() => _dispatcherQueue?.TryEnqueue(UpdateCallPresentation);

    private void ShowMainWindow()
    {
        if (_exiting) return;
        _mainWindow?.ShowAndActivate();
    }

    private void RefreshUI()
    {
        if (_exiting) return;
        _mainWindow?.Refresh();
        _startPanel?.Sync();
        if (_host != null) _audio?.Update(_host.IsPaired ? _host.AndroidDeviceName : null, _host.PersonalData.Call.State);
        if (_callPopup is not null && _host?.PersonalData.Call.State is "ringing" or "active") UpdateCallPresentation();
        if (_host is not null && _trayIcon is not null)
        {
            var s = new Strings(_host.Settings.Language);
            _host.SetUniversalControlHintText(s.UcActiveHudHint(_host.UniversalControlExitShortcut.DisplayName));
            bool connected = _host.IsConnected;
            _trayIcon.SetConnected(connected);
            _trayIcon.SetVisible(_host.Settings.ShowTrayIcon);
            _trayIcon.UpdateTooltip(connected
                ? $"Skein Link – {s.ConnectedWithChannel(_host.ActiveTransportDisplayName)}"
                : _host.IsConnectingSecondary
                    ? $"Skein Link – {s.ConnectingStatus}"
                    : $"Skein Link – {s.Disconnected}");
        }
    }

    private void UpdateCallPresentation()
    {
        if (_host is null || _exiting) return;
        var call = _host.PersonalData.Call;
        _audio?.Update(_host.IsPaired ? _host.AndroidDeviceName : null, call.State);
        var settings = _host.Settings;

        if (call.State is not ("ringing" or "active"))
        {
            _dismissedCallNumber = null;
            _ringtonePlayer.Stop();
            _callPopup?.HidePopup();
            return;
        }

        bool suppressedByDnd = settings.CallRespectDoNotDisturb && call.IsDoNotDisturbActive;
        if (call.State == "ringing" && settings.CallPlayRingtone && !suppressedByDnd)
        {
            _ringtonePlayer.Start(settings.CallCustomRingtonePath);
        }
        else
        {
            _ringtonePlayer.Stop();
        }

        bool showWidget = !suppressedByDnd &&
                          settings.CallShowActiveWidget &&
                          !string.Equals(_dismissedCallNumber, call.PhoneNumber, StringComparison.Ordinal);
        if (showWidget)
        {
            if (_callPopup is null)
            {
                _callPopup = new CallPopupWindow();
                _callPopup.CallActionRequested += action => _ = _host?.SendCallActionAsync(action);
                _callPopup.RouteRequested += route => _audio?.Select(route);
                _callPopup.Dismissed += phone => _dismissedCallNumber = phone;
            }
            var theme = settings.Theme switch
            {
                SkeinLink.Core.Settings.AppThemeMode.Light => ElementTheme.Light,
                SkeinLink.Core.Settings.AppThemeMode.Dark => ElementTheme.Dark,
                _ => _mainWindow?.Content is FrameworkElement root ? root.ActualTheme : ElementTheme.Dark
            };
            _callPopup.ShowCall(call, _host.AndroidDeviceName, new Strings(settings.Language), theme, _audio!.Route);
        }
        else
        {
            _callPopup?.HidePopup();
        }
    }

    private async void ExitGracefully()
    {
        if (_exiting) return;
        _exiting = true;

        if (_host is not null)
        {
            _host.StateChanged -= OnStateChanged;
            _host.UniversalControlStateChanged -= OnStateChanged;
            _host.FeedbackToastRequested -= OnFeedbackToast;
            _host.CallStateChanged -= OnCallStateChanged;
        }
        if (_updates is not null)
        {
            _updates.StateChanged -= OnStateChanged;
            _updates.Cancel();
            _updates = null;
        }

        _activation.Dispose();
        _startPanel?.Dispose();
        _startPanel = null;
        _ringtonePlayer.Dispose();
        if (_audio != null) await _audio.StopAsync();
        if (_callPopup is not null)
        {
            _callPopup.AllowClose();
            _callPopup.Close();
            _callPopup = null;
        }
        _mainWindow?.CloseAuxiliaryWindows();
        _trayIcon?.Dispose();
        _trayIcon = null;

        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
            _host = null;
        }

        _notificationPresenter?.Dispose();
        _notificationPresenter = null;

        _mainWindow?.AllowClose();
        _mainWindow?.Close();
        Exit();
    }
}

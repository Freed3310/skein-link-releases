using System.Security.Cryptography;
using SkeinLink.Core.Clipboard;
using SkeinLink.Core.Cloud;
using SkeinLink.Core.Control;
using SkeinLink.Core.Files;
using SkeinLink.Core.Focus;
using SkeinLink.Core.Notifications;
using SkeinLink.Core.Pairing;
using SkeinLink.Core.Personal;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Routing;
using SkeinLink.Core.Security;
using SkeinLink.Core.Settings;
using SkeinLink.Platform.Windows.Clipboard;
using SkeinLink.Platform.Windows.Control;
using SkeinLink.Platform.Windows.Files;
using SkeinLink.Platform.Windows.Input;
using SkeinLink.Platform.Windows.Network;
using SkeinLink.Platform.Windows.Notifications;
using SkeinLink.Platform.Windows.Security;
using SkeinLink.Platform.Windows.Shell;
using SkeinLink.Transports.Lan;

namespace SkeinLink.Transports;

public enum HostConnectionState
{
    Disconnected,
    Connected
}

public enum PairingStage
{
    Starting,
    Qr,
    ConfirmSas,
    AwaitingActivation,
    Success,
    Error
}

public sealed partial class SkeinLinkHost : IDisposable
{
    private readonly string _dataDirectory;
    private readonly AppSettingsStore _settingsStore;
    private readonly IClipboardWatcher _clipboardWatcher;
    private readonly bool _ownsClipboardWatcher;
    private readonly IUrlLauncher _urlLauncher;
    private readonly INotificationPresenter _notificationPresenter;
    private readonly ITextInserter _textInserter;
    private readonly OneTimeCodeEventGate _oneTimeCodeGate = new();
    private readonly LinkHandoffGate _linkHandoffGate = new();
    private readonly object _stateLock = new();
    private readonly Dictionary<string, DateTimeOffset> _pendingNotificationReplies = [];
    private readonly Dictionary<string, (DateTimeOffset ExpiresAt, string? DeliveredTag)> _pendingNotificationQuickActions = [];

    private WindowsTlsIdentity? _tlsIdentity;
    private WindowsBleLocalIdentity? _bleIdentity;
    private EnrollmentStore? _enrollmentStore;
    private LanServer? _lanServer;
    private LanPeerCheckServer? _peerCheckServer;
    private FileTransferHttpServer? _fileServer;
    private SyncFolderScheduler? _syncScheduler;
    private WindowsMdnsAdvertiser? _mdns;
    private Timer? _qrRefreshTimer;
    private string _activeLinkToken = string.Empty;
    private readonly Dictionary<string, TaskCompletionSource<Message.DataPermissionStatus>> _pendingPermissionChecks = [];
    private readonly Dictionary<string, CancellationTokenSource> _browserRequestTimeouts = [];
    private CancellationTokenSource? _previewTimeoutCts;

    private sealed class HostMediaImportTransport(SkeinLinkHost host) : IMediaImportTransport
    {
        public bool IsConnected => host.HasBulkConnection;
        public string? CurrentPeerId => host.PairedAndroidFingerprintHex;
        public string CurrentLinkToken => host._activeLinkToken;
        public Task SendAsync(Message message, CancellationToken ct = default) =>
            host._router is null || !host.HasBulkConnection
                ? Task.CompletedTask
                : host._router.SendBulkControlAsync(message, ct);
        public void ExpectBrowserUpload(string requestId, string transferId, string fileName, long sizeBytes, bool isDirectory, BrowserUploadPurpose purpose) =>
            host._fileServer?.ExpectBrowserUpload(requestId, transferId, fileName, sizeBytes, isDirectory, purpose);
        public void CancelExpectedBrowserUpload(string transferId) =>
            host._fileServer?.CancelExpectedBrowserUpload(transferId);
        public void CancelTransfer(string transferId) =>
            host._fileServer?.Cancel(transferId);
        public DateTimeOffset? GetBrowserUploadLastActivity(string transferId) =>
            host._fileServer?.GetBrowserUploadLastActivity(transferId);
    }

    private byte[]? _pendingLegacyFingerprint;
    private PreparedAndroidEnrollment? _pendingPreparation;
    private bool _pairingSucceeded;
    private string? _lastAppliedRemoteEventId;
    private (ClipboardContent Content, string EventId, long Timestamp)? _currentClipboardSnapshot;
    private string? _latestFindPhoneRequestId;
    private string? _activeFindPhoneSessionId;
    private DateTimeOffset _ringerOverrideUntil = DateTimeOffset.MinValue;
    private DateTimeOffset _dndOverrideUntil = DateTimeOffset.MinValue;
    private CancellationTokenSource? _findPhoneDeadlineCts;
    private CancellationTokenSource? _remoteScanTimeoutCts;
    private CancellationTokenSource? _musicDismissResetCts;
    private bool _disposed;

    public AppSettings Settings { get; private set; }
    public ClipboardHistoryStore ClipboardHistory { get; }
    public FocusModeStore FocusMode { get; }
    public NotificationMirrorStore NotificationMirror { get; }
    public RemoteScanCoordinator RemoteScan { get; } = new();
    public FileTransferStore FileTransfers { get; }
    public FileBrowserStore FileBrowser { get; } = new();
    public DocumentScanStore DocumentScan { get; }
    public MediaImportLedger MediaImportLedger { get; }
    public MediaImportCoordinator MediaImport { get; }
    public SyncFolderManager SyncFolder { get; }
    public int FileServerPort { get; private set; }
    public string DeviceId { get; }
    public string MachineName { get; }
    public string AndroidDeviceName => string.IsNullOrWhiteSpace(Settings.PairedAndroidName) ? "Android" : Settings.PairedAndroidName;

    public bool IsListening { get; private set; }
    public int LanPort { get; private set; }
    public int PeerCheckPort { get; private set; }
    public string LocalIpAddress { get; private set; } = "0.0.0.0";
    public string MdnsStatus { get; private set; } = "Not started";
    public string ServerFingerprintHex { get; private set; } = string.Empty;
    public bool IsPaired => _enrollmentStore?.IsPaired ?? false;
    public string? PairedAndroidFingerprintHex =>
        _enrollmentStore?.PinnedFingerprint is { } fp ? HexColon.Encode(fp) : null;
    public HostConnectionState ConnectionState { get; private set; } = HostConnectionState.Disconnected;
    public bool IsConnected => ConnectionState == HostConnectionState.Connected;
    public PairingPayload? CurrentPairingPayload { get; private set; }
    public byte[]? PairingQrCborBytes { get; private set; }
    public string? SasCode { get; private set; }
    public bool AwaitingPairingActivation { get; private set; }
    public bool PairingSucceeded => _pairingSucceeded;
    public int? PeerBatteryLevel { get; private set; }
    public bool? PeerIsCharging { get; private set; }
    public bool? PeerIsDoNotDisturbActive { get; private set; }
    public bool? PeerHasNotificationPolicyAccess { get; private set; }
    public string? PeerRingerMode { get; private set; }
    public DateTimeOffset? PeerLastSeenUtc { get; private set; }
    public bool IsFindingPhone { get; private set; }
    public string? ActiveFindPhoneSessionId => _activeFindPhoneSessionId;
    private readonly HotspotCoordinator _hotspot = new();
    public HotspotState Hotspot => _hotspot.State;
    public bool LanConnected => _lanServer?.IsConnected == true;

    public async Task ToggleHotspotRequestAsync(bool reopen = false)
    {
        if (!IsConnected || _router is not { } router) return;
        Message? command = !reopen && _hotspot.State == HotspotState.AwaitingUser
            ? _hotspot.Cancel() : _hotspot.Begin(reopen);
        if (command is null) return;
        NotifyStateChanged();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await router.SendLightAsync(command, timeout.Token).ConfigureAwait(false);
            if (command is Message.HotspotRequest)
                await Task.Delay(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            if (command is Message.HotspotStop) FeedbackToastRequested?.Invoke(ex.Message);
        }
        if (!_disposed && command is Message.HotspotRequest request && _hotspot.State == HotspotState.Requesting)
        {
            _hotspot.Answer(request.RequestId, failed: true);
            NotifyStateChanged();
        }
    }

    public bool CanFindPhone => IsConnected;
    public bool CanRemoteScan => IsConnected && !RemoteScan.IsPending;
    public bool IsRemoteScanPending => RemoteScan.IsPending;
    public RemoteScanCard? ActiveRemoteScanCard { get; private set; }
    public MusicStateData? CurrentMusic { get; private set; }
    public DateTimeOffset? MusicStateReceivedAt { get; private set; }
    public bool IsMusicWidgetDismissed { get; private set; }
    public bool ShouldShowMusicWidget => Settings.ShowAndroidMusicWidget && !IsMusicWidgetDismissed && CurrentMusic is not null;
    public bool NotificationPermissionRequired => _notificationPresenter.PermissionRequired;
    public string? StartupError { get; private set; }
    public string? LastError { get; private set; }

    public event Action? StateChanged;
    public event Action<string>? FeedbackToastRequested;
    public event Action<string, byte[]>? BrowserThumbnailReady;
    public event Action<string>? BrowserPreviewReady;

    public PairingStage CurrentPairingStage
    {
        get
        {
            if (StartupError is not null && !IsListening) return PairingStage.Error;
            if (SasCode is not null) return PairingStage.ConfirmSas;
            if (AwaitingPairingActivation) return PairingStage.AwaitingActivation;
            if (_pairingSucceeded) return PairingStage.Success;
            if (IsPaired) return PairingStage.Success;
            if (PairingQrCborBytes is not null) return PairingStage.Qr;
            return PairingStage.Starting;
        }
    }

    public Func<DesktopApps> DesktopAppsSnapshot { get; }

    public SkeinLinkHost(
        string? dataDirectory = null,
        IClipboardWatcher? clipboardWatcher = null,
        IUrlLauncher? urlLauncher = null,
        bool enableFocusTimer = true,
        INotificationPresenter? notificationPresenter = null,
        ITextInserter? textInserter = null,
        Func<DesktopApps>? desktopAppsSnapshot = null,
        IRemoteControlDispatcher? remoteControlDispatcher = null,
        IUniversalControlPlatform? universalControlPlatform = null)
    {
        _dataDirectory = dataDirectory ?? WindowsAppPaths.DefaultDataDirectory;
        Directory.CreateDirectory(_dataDirectory);
        _settingsStore = new AppSettingsStore(_dataDirectory);
        Settings = _settingsStore.Load(Microsoft.Win32.Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Skein Link", "InstallerLanguage", null) as string);
        DesktopAppsSnapshot = desktopAppsSnapshot ?? new WindowsDesktopApps().Snapshot;
        DeviceId = WindowsDeviceIdentity.GetOrCreateDeviceId(_dataDirectory);
        MachineName = WindowsDeviceIdentity.MachineName;

        ClipboardHistory = new ClipboardHistoryStore(_dataDirectory, Settings.HistoryLimit);
        FocusMode = new FocusModeStore(_dataDirectory, enableTimer: enableFocusTimer);
        NotificationMirror = new NotificationMirrorStore(_dataDirectory, Settings.DisabledNotificationAppIds);
        FileTransfers = new FileTransferStore(_dataDirectory);
        DocumentScan = new DocumentScanStore(FileTransfers);
        MediaImportLedger = new MediaImportLedger(_dataDirectory);
        MediaImport = new MediaImportCoordinator(
            MediaImportLedger,
            new HostMediaImportTransport(this),
            () => new MediaImportOptions
            {
                Enabled = Settings.MediaImportEnabled,
                Mode = Settings.MediaImportMode,
                SinceMillis = Settings.MediaImportSinceMillis,
                DestinationDirectory = ResolveMediaImportDirectory()
            });
        SyncFolder = new SyncFolderManager(_dataDirectory);
        PersonalData = new PersonalDataStore(Path.Combine(_dataDirectory, "personal-read-marks.json"));

        FileTransfers.Changed += NotifyStateChanged;
        FileBrowser.Changed += NotifyStateChanged;
        FileBrowser.ThumbnailReady += (id, bytes) => BrowserThumbnailReady?.Invoke(id, bytes);
        DocumentScan.StateChanged += NotifyStateChanged;
        MediaImport.StateChanged += NotifyStateChanged;
        SyncFolder.StateChanged += NotifyStateChanged;
        PersonalData.Changed += () => { PersonalDataChanged?.Invoke(); NotifyStateChanged(); };

        if (clipboardWatcher is null)
        {
            _clipboardWatcher = new WindowsClipboardWatcher();
            _ownsClipboardWatcher = true;
        }
        else
        {
            _clipboardWatcher = clipboardWatcher;
            _ownsClipboardWatcher = false;
        }
        _urlLauncher = urlLauncher ?? new WindowsUrlLauncher();
        _notificationPresenter = notificationPresenter ?? new NullNotificationPresenter();
        _textInserter = textInserter ?? new WindowsTextInserter();

        _clipboardWatcher.IsFocusPaused = FocusMode.IsActive;
        _clipboardWatcher.LocalChangeDetected += OnLocalClipboardChange;
        ClipboardHistory.Changed += NotifyStateChanged;
        NotificationMirror.Changed += NotifyStateChanged;
        FocusMode.StateChanged += () =>
        {
            _clipboardWatcher.IsFocusPaused = FocusMode.IsActive;
            _notificationPresenter.SetFocusActive(FocusMode.IsActive);
            NotifyStateChanged();
        };

        _notificationPresenter.OpenOnPhoneRequested += id => _ = OpenNotificationOnPhoneAsync(id);
        _notificationPresenter.ReplyRequested += (id, text) => _ = ReplyToNotificationAsync(id, text);
        _notificationPresenter.QuickActionRequested += (id, pt, act, tag) => _ = PerformNotificationQuickActionAsync(id, pt, act, tag);
        _notificationPresenter.PermissionStateChanged += NotifyStateChanged;

        RemoteScan.PendingChanged += _ => NotifyStateChanged();
        RemoteScan.CardChanged += card =>
        {
            ActiveRemoteScanCard = card;
            NotifyStateChanged();
        };
        RemoteScan.ErrorOccurred += err =>
        {
            var msg = FormatRemoteScanError(err);
            LastError = msg;
            FeedbackToastRequested?.Invoke(msg);
            NotifyStateChanged();
        };

        InitializeControlSubsystem(remoteControlDispatcher, universalControlPlatform);
    }

    public Task StartAsync(
        int lanPort = ProtocolConstants.LanPort,
        int peerCheckPort = ProtocolConstants.LanPeerCheckPort,
        bool enableMdns = true,
        TimeSpan? heartbeatInterval = null,
        int fileServerPort = -1,
        bool enableSecondaryTransports = true)
    {
        if (IsListening) return Task.CompletedTask;
        _explorerStopped = false;
        _enableSecondaryTransports = enableSecondaryTransports;

        try
        {
            StartupError = null;
            LastError = null;

            _tlsIdentity ??= WindowsTlsIdentity.LoadOrCreate(_dataDirectory);
            _bleIdentity ??= WindowsBleLocalIdentity.LoadOrCreate(_dataDirectory);
            _enrollmentStore ??= new EnrollmentStore(_dataDirectory);
            ServerFingerprintHex = _tlsIdentity.FingerprintHex;
            LocalIpAddress = LocalNetworkResolver.GetPrimaryIPv4Address() ?? "0.0.0.0";

            AwaitingPairingActivation = !_enrollmentStore.IsPaired && _enrollmentStore.Prepared is not null;

            InitializeRouter();

            _lanServer = new LanServer(
                _tlsIdentity,
                _enrollmentStore,
                DeviceId,
                () => _bleIdentity.PublicKeyRaw,
                BuildSyncSettingsMessage,
                _ => _pendingPreparation is not null,
                RegisterPendingLegacyEnrollment,
                _ =>
                {
                    _router?.RecordActivity(TransportPriorityDefaults.Lan, DateTimeOffset.UtcNow);
                    RefreshActiveTransport();
                    Task.Run(SendCurrentClipboardSnapshotIfAllowedAsync);
                },
                _ =>
                {
                    _router?.ClearActivity(TransportPriorityDefaults.Lan);
                    RefreshActiveTransport();
                },
                msg => HandleIncomingMessageAsync(msg, TransportPriorityDefaults.Lan),
                logDirectory: _dataDirectory,
                heartbeatInterval: heartbeatInterval);

            _lanServer.Start(lanPort);
            LanPort = _lanServer.ListeningPort;

            _peerCheckServer = new LanPeerCheckServer(
                _tlsIdentity,
                _enrollmentStore,
                DeviceId,
                HandleRevocationAsync,
                HandlePreparationCommand);
            _peerCheckServer.Start(peerCheckPort);
            PeerCheckPort = _peerCheckServer.ListeningPort;

            _fileServer = new FileTransferHttpServer(
                _tlsIdentity,
                _enrollmentStore,
                FileTransfers,
                _dataDirectory,
                ResolveFileReceiveDirectory,
                () => AndroidDeviceName)
            {
                OnError = msg =>
                {
                    LastError = msg;
                    NotifyStateChanged();
                },
                OnBrowserPreviewReady = (transferId, path) =>
                {
                    CancelPreviewTimeout();
                    if (FileBrowser.CompletePreview(transferId))
                    {
                        BrowserPreviewReady?.Invoke(path);
                    }
                },
                OnBrowserPreviewFailed = (transferId, err) =>
                {
                    CancelPreviewTimeout();
                    FileBrowser.FailPreview(null, transferId, err);
                },
                OnExplorerReady = ExplorerReady,
                OnMediaImportReady = (transferId, path) => MediaImport.FinishMediaImport(transferId, path),
                OnSyncFolderPackageReady = path =>
                {
                    string? syncDir = Settings.SyncFolderPath;
                    if (string.IsNullOrWhiteSpace(syncDir) || !Directory.Exists(syncDir))
                        throw new DirectoryNotFoundException("Synchronized folder is not configured.");
                    SyncFolder.ApplyPackage(path, syncDir, AndroidDeviceName);
                }
            };
            int resolvedFilePort = fileServerPort >= 0
                ? fileServerPort
                : (lanPort == 0 ? 0 : ProtocolConstants.FileServerPort);
            _fileServer.Start(resolvedFilePort);
            FileServerPort = _fileServer.ListeningPort;
            if (Settings.ShowPhoneInExplorer || Directory.Exists(Path.Combine(_dataDirectory, "Explorer")))
                PhoneExplorer.UnregisterStaleSyncRoot(_dataDirectory);
            RunExplorerTempCleanup(isStartup: true);
            StartMirrorListener(lanPort == 0 ? 0 : ProtocolConstants.MirrorStreamPort);

            if (enableMdns)
            {
                _mdns = new WindowsMdnsAdvertiser();
                _mdns.Start(DeviceId, ProtocolConstants.MdnsServiceType, (ushort)LanPort);
                MdnsStatus = _mdns.Status;
            }
            else
            {
                MdnsStatus = "Disabled";
            }

            _clipboardWatcher.Start();

            IsListening = true;
            StartControlSubsystem();
            if (!IsPaired && !AwaitingPairingActivation)
            {
                RegeneratePairingPayload();
            }
            else
            {
                StartSecondaryTransportsIfEligible();
            }
            NotifyStateChanged();
        }
        catch (Exception ex)
        {
            StartupError = ex.Message;
            LastError = ex.Message;
            IsListening = false;
            NotifyStateChanged();
        }

        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        StopExplorer();
        UpdateMicrophoneRoute(false);
        StopQrRefreshTimer();
        StopSyncScheduler();
        StopControlSubsystem();
        StopSecondaryTransports();
        MediaImport.Stop();
        _clipboardWatcher.Stop();
        _mdns?.Dispose();
        _mdns = null;
        StopMirrorListener();
        _fileServer?.Dispose();
        _fileServer = null;
        FileServerPort = 0;
        _peerCheckServer?.Dispose();
        _peerCheckServer = null;
        _lanServer?.Dispose();
        _lanServer = null;
        IsListening = false;
        ActiveTransportId = null;
        _lastBulkConnected = false;
        ConnectionState = HostConnectionState.Disconnected;
        NotifyStateChanged();
        return Task.CompletedTask;
    }

    public void UpdateSettings(Action<AppSettings> mutate)
    {
        mutate(Settings);
        if (ClipboardLimits.AllowedHistoryLimits.Contains(Settings.HistoryLimit))
        {
            ClipboardHistory.SetLimit(Settings.HistoryLimit);
        }
        NotificationMirror.ReplaceDisabledAppIds(Settings.DisabledNotificationAppIds);
        Settings.SyncSettingsUpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _settingsStore.Save(Settings);
        _router?.UpdatePolicy(Settings.TransportPriority, Settings.CloudFallbackEnabled);
        NotifyStateChanged();
        if (IsConnected)
        {
            _ = SendLightBestEffortAsync(BuildSyncSettingsMessage());
        }
    }

    public void UpdateLocalSettings(Action<AppSettings> mutate)
    {
        mutate(Settings);
        _settingsStore.Save(Settings);
        NotifyStateChanged();
    }

    public void SetNotificationDedup(bool enabled, string appId)
    {
        var exceptions = Settings.NotificationDedupExceptions.ToHashSet(StringComparer.Ordinal);
        if (enabled) exceptions.Remove(appId);
        else exceptions.Add(appId);
        Settings.NotificationDedupExceptions = [.. exceptions];
        _settingsStore.Save(Settings);
        NotifyStateChanged();
    }

    public bool AllNotificationAppsEnabled
    {
        get
        {
            var apps = NotificationMirror.GetApps();
            return apps.Count > 0 && apps.All(app => NotificationMirror.IsEnabled(app.AppId));
        }
    }

    public void SetAllNotificationAppsEnabled(bool enabled)
    {
        var ids = NotificationMirror.GetApps().Select(app => app.AppId).ToArray();
        if (ids.Length == 0) return;
        UpdateSettings(s => s.DisabledNotificationAppIds = enabled
            ? [.. s.DisabledNotificationAppIds.Except(ids)]
            : [.. s.DisabledNotificationAppIds.Union(ids)]);
    }

    public void SetNotificationAppEnabled(string appId, bool enabled)
    {
        if (!NotificationMirror.SetEnabled(appId, enabled)) return;
        UpdateSettings(s => s.DisabledNotificationAppIds = [.. NotificationMirror.GetDisabledAppIds()]);
    }

    public void RefreshNotificationPermission()
    {
        _notificationPresenter.RefreshPermissionState();
        NotifyStateChanged();
    }

    public void SetShowMusicWidget(bool show)
    {
        Settings.ShowAndroidMusicWidget = show;
        if (show) IsMusicWidgetDismissed = false;
        _settingsStore.Save(Settings);
        NotifyStateChanged();
    }

    public void DismissMusicWidget()
    {
        IsMusicWidgetDismissed = true;
        NotifyStateChanged();
    }

    public async Task ToggleFindPhoneAsync()
    {
        if (!CanFindPhone || _router is null)
        {
            var msg = Settings.Language == AppLanguage.Ru
                ? "Для поиска Android нужно активное подключение."
                : "Android search requires an active connection.";
            LastError = msg;
            FeedbackToastRequested?.Invoke(msg);
            NotifyStateChanged();
            return;
        }

        var requestId = Guid.NewGuid().ToString();
        string action;
        string sessionId;
        lock (_stateLock)
        {
            _latestFindPhoneRequestId = requestId;
            action = IsFindingPhone ? "stop" : "start";
            sessionId = _activeFindPhoneSessionId ?? string.Empty;
            IsFindingPhone = action == "start";
        }
        ScheduleFindPhoneDeadline(requestId, action);
        NotifyStateChanged();

        var cmd = new Message.FindPhoneCommand(requestId, action, sessionId);
        await SendBestEffortAsync(cmd).ConfigureAwait(false);
    }

    public async Task SetAndroidPhoneModeAsync(string mode, string value)
    {
        if (!IsConnected || _router is null) return;
        bool valid = (mode == "dnd" && value is ("on" or "off") && PeerHasNotificationPolicyAccess == true) ||
                     (mode == "ringer" && value is ("normal" or "vibrate" or "silent"));
        if (!valid) return;

        string? prevRinger = null;
        bool? prevDnd = null;
        var holdUntil = DateTimeOffset.UtcNow.AddSeconds(3);
        lock (_stateLock)
        {
            if (mode == "ringer")
            {
                prevRinger = PeerRingerMode;
                PeerRingerMode = value;
                _ringerOverrideUntil = holdUntil;
            }
            else
            {
                prevDnd = PeerIsDoNotDisturbActive;
                PeerIsDoNotDisturbActive = value == "on";
                _dndOverrideUntil = holdUntil;
            }
        }
        NotifyStateChanged();

        var cmd = new Message.PhoneModeCommand(
            RequestId: Guid.NewGuid().ToString(),
            CreatedAt: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Mode: mode,
            Value: value);
        try
        {
            await _router.SendLightAsync(cmd).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            lock (_stateLock)
            {
                if (mode == "ringer")
                {
                    _ringerOverrideUntil = DateTimeOffset.MinValue;
                    PeerRingerMode = prevRinger;
                }
                else
                {
                    _dndOverrideUntil = DateTimeOffset.MinValue;
                    PeerIsDoNotDisturbActive = prevDnd;
                }
            }
            NotifyStateChanged();
        }
    }

    public async Task ControlAndroidMusicAsync(string action, long? positionMs = null, int? volumeLevel = null)
    {
        var state = CurrentMusic;
        if (!IsConnected || state is null || _router is null) return;

        bool allowed = action switch
        {
            "play" or "pause" => state.CanPlayPause,
            "previous" => state.CanSkipPrevious,
            "next" => state.CanSkipNext,
            "like" => state.CanLike,
            "dislike" => state.CanDislike,
            "seek" => state.CanSeekTo && state.DurationMs > 0 && positionMs is long p && p >= 0 && p <= state.DurationMs,
            "volume" => state.CanSetVolume && state.VolumeMax > state.VolumeMin && volumeLevel is int v && v >= state.VolumeMin && v <= state.VolumeMax,
            _ => false
        };
        if (!allowed) return;

        var cmd = new Message.MusicCommand(
            SessionId: state.SessionId,
            RequestId: Guid.NewGuid().ToString(),
            CreatedAt: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Action: action,
            PositionMs: positionMs,
            VolumeLevel: volumeLevel);
        await SendBestEffortAsync(cmd).ConfigureAwait(false);
    }

    public async Task RequestRemoteScanAsync()
    {
        if (!CanRemoteScan || _router is null) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var req = RemoteScan.CreateRequest(now);
        ScheduleRemoteScanTimeout(req.RequestId);
        await SendBestEffortAsync(req).ConfigureAwait(false);
    }

    public void CancelRemoteScan()
    {
        CancelRemoteScanTimeout();
        RemoteScan.Cancel();
    }

    public void DismissRemoteScanCard()
    {
        ActiveRemoteScanCard = null;
        if (PersonalData.CallConnectionChanged(false)) CallStateChanged?.Invoke();
        NotifyStateChanged();
    }

    public void CopyRemoteScanValue()
    {
        if (ActiveRemoteScanCard is not { } card) return;
        if (card.Kind == "card_pan")
        {
            _clipboardWatcher.CopySensitiveText(card.Value);
        }
        else
        {
            _clipboardWatcher.CopyToClipboard(new ClipboardContent.Text(card.Value));
        }
        FeedbackToastRequested?.Invoke(Settings.Language == AppLanguage.Ru ? "Скопировано" : "Copied");
    }

    public bool InsertRemoteScanValue()
    {
        if (ActiveRemoteScanCard is not { } card) return false;
        bool ok = _textInserter.InsertText(card.Value);
        if (!ok)
        {
            CopyRemoteScanValue();
            FeedbackToastRequested?.Invoke(Settings.Language == AppLanguage.Ru
                ? "Не удалось вставить – скопировано в буфер"
                : "Could not insert – copied to clipboard");
        }
        return ok;
    }

    public void OpenRemoteScanLink()
    {
        if (ActiveRemoteScanCard is not { IsWebLink: true } card) return;
        _urlLauncher.OpenUrl(card.Value);
    }

    private int _copyingHistoryImage;

    public async Task<bool> CopyHistoryEntryAsync(ClipboardHistoryEntry entry)
    {
        if (Volatile.Read(ref _copyingHistoryImage) != 0) return false;
        if (!entry.IsImage) return CopyHistoryEntry(entry);

        if (Interlocked.Exchange(ref _copyingHistoryImage, 1) != 0) return false;
        try
        {
            return await Task.Run(() => !_disposed && CopyHistoryEntry(entry)).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _copyingHistoryImage, 0);
        }
    }

    private bool CopyHistoryEntry(ClipboardHistoryEntry entry)
    {
        if (entry.IsOneTimeCode)
        {
            if (!_clipboardWatcher.CopySensitiveText(entry.Text)) return false;
            ClipboardHistory.Promote(entry.EventId);
            return true;
        }
        if (entry.IsImage)
        {
            var data = ClipboardHistory.LoadImageBytes(entry);
            if (data is not { Length: > 0 }) return false;
            if (!_clipboardWatcher.TryCopyToClipboard(new ClipboardContent.Image(data, entry.ImageMimeType ?? "image/png")))
                return false;
            ClipboardHistory.Promote(entry.EventId);
            return true;
        }
        if (string.IsNullOrEmpty(entry.Text)) return false;
        if (!_clipboardWatcher.TryCopyToClipboard(new ClipboardContent.Text(entry.Text)))
            return false;
        ClipboardHistory.Promote(entry.EventId);
        return true;
    }

    public void TogglePinClipboardEntry(string eventId) => ClipboardHistory.TogglePin(eventId);

    public bool ClearClipboardHistory() => ClipboardHistory.Clear();

    public async Task<(bool Ok, string? Error)> SendLinkAsync(string rawUrl)
    {
        if (!LinkHandoffValidator.TryNormalizeUrl(rawUrl, out var normalized))
        {
            return (false, Settings.Language == AppLanguage.Ru
                ? "Можно отправлять только ссылки HTTP и HTTPS."
                : "Only HTTP and HTTPS links can be sent.");
        }
        if (!IsConnected || _router is null)
        {
            return (false, Settings.Language == AppLanguage.Ru
                ? "Для отправки ссылки нужно активное подключение."
                : "Sending a link requires an active connection.");
        }
        try
        {
            var msg = new Message.LinkHandoff(
                RequestId: Guid.NewGuid().ToString(),
                Url: normalized,
                CreatedAt: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await _router.SendLightAsync(msg).ConfigureAwait(false);
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private void OnLocalClipboardChange(ClipboardContent content)
    {
        ulong generation = FocusMode.Generation;
        if (!FocusMode.AcceptsLocalChange(generation)) return;

        string eventId = Guid.NewGuid().ToString();
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_stateLock)
        {
            _currentClipboardSnapshot = (content, eventId, timestamp);
        }

        switch (content)
        {
            case ClipboardContent.Text text:
                ClipboardHistory.RecordText(text.Value, eventId, timestamp, ClipboardHistorySource.Local);
                break;
            case ClipboardContent.Image img:
                ClipboardHistory.RecordImage(img.Data, img.MimeType, eventId, timestamp, ClipboardHistorySource.Local);
                break;
        }

        if (!Settings.ClipboardSyncEnabled || !IsConnected || _router is null)
        {
            return;
        }

        Message msg = content switch
        {
            ClipboardContent.Text text => new Message.Clipboard(text.Value, timestamp, eventId, DeviceId),
            ClipboardContent.Image img => new Message.ClipboardImage(img.Data, img.MimeType, timestamp, eventId, DeviceId),
            _ => throw new InvalidOperationException("Unsupported clipboard content")
        };
        if (ActiveTransportId == TransportPriorityDefaults.Ble && !TransportRoutingPolicy.IsAllowedOverBle(msg))
        {
            return;
        }
        _ = SendBestEffortAsync(msg);
    }

    private async Task SendCurrentClipboardSnapshotIfAllowedAsync()
    {
        try
        {
            if (!Settings.ClipboardSyncEnabled || !FocusMode.AllowsClipboardSnapshot || _router is null) return;
            ulong generation = FocusMode.Generation;
            var content = _clipboardWatcher.ReadCurrentContent();
            if (content is null || !FocusMode.AcceptsLocalChange(generation) || !Settings.ClipboardSyncEnabled) return;

            (ClipboardContent Content, string EventId, long Timestamp) snapshot;
            lock (_stateLock)
            {
                if (_currentClipboardSnapshot is { } existing && existing.Content.Equals(content))
                {
                    snapshot = existing;
                }
                else
                {
                    snapshot = (content, Guid.NewGuid().ToString(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    _currentClipboardSnapshot = snapshot;
                }
            }

            if (!IsConnected) return;
            Message msg = snapshot.Content switch
            {
                ClipboardContent.Text text => new Message.Clipboard(text.Value, snapshot.Timestamp, snapshot.EventId, DeviceId),
                ClipboardContent.Image img => new Message.ClipboardImage(img.Data, img.MimeType, snapshot.Timestamp, snapshot.EventId, DeviceId),
                _ => throw new InvalidOperationException("Unsupported clipboard content")
            };
            if (ActiveTransportId == TransportPriorityDefaults.Ble && !TransportRoutingPolicy.IsAllowedOverBle(msg))
            {
                return;
            }
            await SendBestEffortAsync(msg).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private Task SendBestEffortAsync(Message message) => SendLightBestEffortAsync(message);

    public void RefreshVisibleQr() => RefreshVisibleQr(CurrentPairingPayload);

    public void RefreshVisibleQr(PairingPayload? expected)
    {
        if (expected is not null) RegeneratePairingPayload(expected);
    }

    public void RegeneratePairingPayload() => RegeneratePairingPayload(null);

    private void RegeneratePairingPayload(PairingPayload? expected)
    {
        lock (_stateLock)
        {
            if (expected is not null &&
                (CurrentPairingStage != PairingStage.Qr || !ReferenceEquals(expected, CurrentPairingPayload))) return;
            StopQrRefreshTimer();
            if (IsPaired || _enrollmentStore?.Prepared is not null || !IsListening || _tlsIdentity is null || _bleIdentity is null)
            {
                return;
            }

            _pendingLegacyFingerprint = null;
            _pendingPreparation = null;
            SasCode = null;
            _pairingSucceeded = false;

            LocalIpAddress = LocalNetworkResolver.GetPrimaryIPv4Address() ?? LocalIpAddress;
            var nonce = RandomNumberGenerator.GetBytes(Fingerprint.PairingNonceSizeBytes);
            var expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (ProtocolConstants.MaxPairingOfferLifetimeMs / 2);

            var payload = new PairingPayload(
                protocolVersion: ProtocolConstants.CurrentPairingProtocolVersion,
                macDeviceId: DeviceId,
                macName: MachineName,
                macHost: LocalIpAddress,
                macPort: LanPort,
                macCertFingerprint: _tlsIdentity.FingerprintHex,
                pairingNonce: HexColon.Encode(nonce),
                expiresAt: expiresAt,
                macBleStaticKey: HexColon.Encode(_bleIdentity.PublicKeyRaw),
                peerPlatform: "windows");

            CurrentPairingPayload = payload;
            PairingQrCborBytes = payload.Encode();
            LastError = null;

            var refreshAfter = TimeSpan.FromMilliseconds(Math.Max(30_000, ProtocolConstants.MaxPairingOfferLifetimeMs / 2 - 5_000));
            _qrRefreshTimer = new Timer(_ => RefreshVisibleQr(payload), null, refreshAfter, Timeout.InfiniteTimeSpan);
        }
        NotifyStateChanged();
    }

    public void ConfirmPendingPairing()
    {
        lock (_stateLock)
        {
            if (_enrollmentStore is null) return;
            if (CurrentPairingPayload?.IsExpired() == true)
            {
                RejectPendingPairing();
                return;
            }

            if (_pendingPreparation is not null)
            {
                _enrollmentStore.Prepare(_pendingPreparation);
                _pendingPreparation = null;
                StopQrRefreshTimer();
                CurrentPairingPayload = null;
                PairingQrCborBytes = null;
                SasCode = null;
                AwaitingPairingActivation = true;
            }
            else if (_pendingLegacyFingerprint is not null)
            {
                _enrollmentStore.Enroll(_pendingLegacyFingerprint);
                _pendingLegacyFingerprint = null;
                StopQrRefreshTimer();
                CurrentPairingPayload = null;
                PairingQrCborBytes = null;
                SasCode = null;
                AwaitingPairingActivation = false;
                _pairingSucceeded = true;
            }
        }
        NotifyStateChanged();
    }

    public void RejectPendingPairing()
    {
        lock (_stateLock)
        {
            if (_enrollmentStore?.Prepared is { } prepared && !IsPaired)
            {
                _enrollmentStore.AbortPreparation(prepared);
            }
            _pendingPreparation = null;
            _pendingLegacyFingerprint = null;
            AwaitingPairingActivation = false;
            SasCode = null;
        }
        RegeneratePairingPayload();
    }

    public void CompletePairingSuccess()
    {
        _pairingSucceeded = false;
        NotifyStateChanged();
    }

    public async Task UnpairAsync()
    {
        if (IsConnected && _router is not null)
        {
            try
            {
                await _router.SendLightAsync(Message.Unpair.Instance).ConfigureAwait(false);
            }
            catch
            {
            }
        }
        StopSecondaryTransports();
        ClearEnrollmentLocal();
    }

    private void ClearEnrollmentLocal()
    {
        string? previousPeer = PairedAndroidFingerprintHex;
        lock (_stateLock)
        {
            _enrollmentStore?.Clear();
            _pendingLegacyFingerprint = null;
            _pendingPreparation = null;
            AwaitingPairingActivation = false;
            _pairingSucceeded = false;
            SasCode = null;
            PeerBatteryLevel = null;
            PeerIsCharging = null;
            PeerLastSeenUtc = null;
            _lastAppliedRemoteEventId = null;
            ResetPeerTransientState();
            ConnectionState = HostConnectionState.Disconnected;
            Settings.BleAutoLock = false;
            Settings.BleAutoUnlock = false;
            ForgetUnlockData();
            Settings.BleNearBaselineDbm = null;
            Settings.PairedAndroidName = "Android";
            Settings.StartPanelPairEpochMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _settingsStore.Save(Settings);
        }
        _hotspot.Status(false);
        UpdateMicrophoneRoute(false);
        RefreshExplorer();
        CleanupExplorerForUnpairedPeer(previousPeer);
        OnPeerChangedOrUnpaired();
        NotificationMirror.Reset();
        RegeneratePairingPayload();
    }

    private void RegisterPendingLegacyEnrollment(byte[] androidFingerprint)
    {
        lock (_stateLock)
        {
            if (_pendingLegacyFingerprint is not null || _tlsIdentity is null ||
                CurrentPairingPayload is not { } payload || payload.IsExpired())
            {
                return;
            }
            var nonce = HexColon.Decode(payload.PairingNonce);
            var transcript = SasTranscript.Compute(nonce, _tlsIdentity.FingerprintBytes, androidFingerprint);
            _pendingLegacyFingerprint = androidFingerprint;
            SasCode = SasTranscript.DeriveShortCode(transcript);
        }
        NotifyStateChanged();
    }

    private PreparationState HandlePreparationCommand(byte[] fingerprint, PreparationCommand command)
    {
        lock (_stateLock)
        {
            if (_enrollmentStore is null || _enrollmentStore.IsPaired || _tlsIdentity is null || _bleIdentity is null)
            {
                return PreparationState.Rejected;
            }

            switch (command)
            {
                case PreparationCommand.Abort abort:
                    if (_enrollmentStore.Prepared is { } prepared &&
                        prepared.FingerprintBytes.AsSpan().SequenceEqual(fingerprint) &&
                        prepared.Nonce.AsSpan().SequenceEqual(abort.Nonce))
                    {
                        _enrollmentStore.AbortPreparation(prepared);
                        AwaitingPairingActivation = false;
                        Task.Run(RegeneratePairingPayload);
                    }
                    else if (_pendingPreparation is { } pending &&
                             pending.FingerprintBytes.AsSpan().SequenceEqual(fingerprint) &&
                             pending.Nonce.AsSpan().SequenceEqual(abort.Nonce))
                    {
                        Task.Run(RegeneratePairingPayload);
                    }
                    return PreparationState.Rejected;

                case PreparationCommand.Prepare prep:
                    if (!_bleIdentity.PublicKeyRaw.AsSpan().SequenceEqual(prep.ExpectedMacPublicKey))
                        return PreparationState.Rejected;

                    var candidate = new PreparedAndroidEnrollment(prep.Nonce, fingerprint, prep.AndroidPublicKey);
                    if (_enrollmentStore.Prepared is { } existingPrepared)
                        return existingPrepared.Equals(candidate) ? PreparationState.Prepared : PreparationState.Rejected;

                    if (CurrentPairingPayload is not { } payload || payload.IsExpired())
                        return PreparationState.Rejected;

                    var expectedNonce = HexColon.Decode(payload.PairingNonce);
                    if (!expectedNonce.AsSpan().SequenceEqual(prep.Nonce) || _pendingLegacyFingerprint is not null)
                        return PreparationState.Rejected;

                    if (_pendingPreparation is { } currentPending)
                        return currentPending.Equals(candidate) ? PreparationState.WaitingForMac : PreparationState.Rejected;

                    var transcript = SasTranscript.Compute(prep.Nonce, _tlsIdentity.FingerprintBytes, fingerprint);
                    _pendingPreparation = candidate;
                    SasCode = SasTranscript.DeriveShortCode(transcript);
                    Task.Run(NotifyStateChanged);
                    return PreparationState.WaitingForMac;

                default:
                    return PreparationState.Rejected;
            }
        }
    }

    private Task<bool> HandleRevocationAsync(byte[] fingerprint, byte[]? nonce, bool hasNonce)
    {
        if (_enrollmentStore is null) return Task.FromResult(false);
        if (!_enrollmentStore.AuthorizesRevocation(fingerprint, nonce ?? [], hasNonce))
            return Task.FromResult(false);
        ClearEnrollmentLocal();
        return Task.FromResult(true);
    }

    private Task HandleIncomingMessageAsync(Message message) =>
        HandleIncomingMessageAsync(message, TransportPriorityDefaults.Lan);

    private Task HandleIncomingMessageAsync(Message message, string sourceTransportId)
    {
        _router?.OnIncomingFrame(sourceTransportId, DateTimeOffset.UtcNow);
        switch (message)
        {
            case Message.PeerStatus status:
            {
                var statusNow = DateTimeOffset.UtcNow;
                PeerBatteryLevel = status.BatteryLevel;
                PeerIsCharging = status.IsCharging;
                if (status.HasNotificationPolicyAccess.HasValue) PeerHasNotificationPolicyAccess = status.HasNotificationPolicyAccess;
                lock (_stateLock)
                {
                    if (status.IsDoNotDisturbActive.HasValue)
                    {
                        if (statusNow >= _dndOverrideUntil || status.IsDoNotDisturbActive == PeerIsDoNotDisturbActive)
                        {
                            PeerIsDoNotDisturbActive = status.IsDoNotDisturbActive;
                            if (status.IsDoNotDisturbActive == PeerIsDoNotDisturbActive) _dndOverrideUntil = DateTimeOffset.MinValue;
                        }
                    }
                    if (status.RingerMode is not null)
                    {
                        if (statusNow >= _ringerOverrideUntil || status.RingerMode == PeerRingerMode)
                        {
                            PeerRingerMode = status.RingerMode;
                            if (status.RingerMode == PeerRingerMode) _ringerOverrideUntil = DateTimeOffset.MinValue;
                        }
                    }
                }
                PeerLastSeenUtc = statusNow;
                NotifyStateChanged();
                break;
            }

            case Message.SyncSettings remoteSettings:
            {
                if (sourceTransportId == TransportPriorityDefaults.Lan) OnMicrophoneError(remoteSettings);
                bool relayChanged = false;
                bool routingChanged = false;
                var currentRelay = Settings.RelayUpdatedAt > 0
                    ? new RelaySetting(Settings.RelayAddress ?? string.Empty, Settings.RelayUpdatedAt)
                    : null;
                var incomingRelay = RelaySetting.Receive(remoteSettings.RelayAddress, remoteSettings.RelayUpdatedAt, currentRelay);
                if (incomingRelay is not null)
                {
                    relayChanged = !string.Equals(Settings.RelayAddress ?? string.Empty, incomingRelay.Address, StringComparison.Ordinal);
                    Settings.RelayAddress = incomingRelay.Address.Length == 0 ? null : incomingRelay.Address;
                    Settings.RelayUpdatedAt = incomingRelay.UpdatedAt;
                }

                bool applyMain = remoteSettings.UpdatedAt > Settings.SyncSettingsUpdatedAt;
                if (applyMain)
                {
                    Settings.HistoryLimit = ClipboardLimits.AllowedHistoryLimits.Contains(remoteSettings.HistoryLimit)
                        ? remoteSettings.HistoryLimit
                        : ClipboardLimits.DefaultHistoryLimit;
                    Settings.ClipboardSyncEnabled = remoteSettings.ClipboardSyncEnabled;
                    Settings.NotificationsEnabled = remoteSettings.NotificationsEnabled;
                    if (remoteSettings.OneTimeCodeEnabled.HasValue)
                    {
                        Settings.OneTimeCodeEnabled = remoteSettings.OneTimeCodeEnabled.Value;
                    }
                    if (remoteSettings.CloudFallbackEnabled.HasValue &&
                        remoteSettings.CloudFallbackEnabled.Value != Settings.CloudFallbackEnabled)
                    {
                        Settings.CloudFallbackEnabled = remoteSettings.CloudFallbackEnabled.Value;
                        routingChanged = true;
                    }
                    if (remoteSettings.MediaImportEnabled.HasValue)
                        Settings.MediaImportEnabled = remoteSettings.MediaImportEnabled.Value;
                    if (!string.IsNullOrEmpty(remoteSettings.MediaImportMode))
                        Settings.MediaImportMode = remoteSettings.MediaImportMode;
                    if (remoteSettings.MediaImportSince.HasValue)
                        Settings.MediaImportSinceMillis = Math.Max(0, remoteSettings.MediaImportSince.Value);
                    Settings.DisabledNotificationAppIds = [.. remoteSettings.DisabledNotificationAppIds];
                    NotificationMirror.ReplaceDisabledAppIds(Settings.DisabledNotificationAppIds);
                    if (remoteSettings.TransportPriority is { Count: > 0 })
                    {
                        var normalizedPriority = TransportPriorityDefaults.Normalize(remoteSettings.TransportPriority);
                        if (!normalizedPriority.SequenceEqual(Settings.TransportPriority))
                        {
                            Settings.TransportPriority = normalizedPriority;
                            routingChanged = true;
                        }
                    }
                    Settings.SyncSettingsUpdatedAt = remoteSettings.UpdatedAt;
                    ClipboardHistory.SetLimit(Settings.HistoryLimit);
                }

                if (applyMain || incomingRelay is not null)
                {
                    _settingsStore.Save(Settings);
                    MediaImport.Refresh();
                    if (relayChanged || routingChanged)
                    {
                        _router?.UpdatePolicy(Settings.TransportPriority, Settings.CloudFallbackEnabled);
                        if (Settings.CloudFallbackEnabled) RestartCloudTransport();
                        else StopCloudTransport();
                        RefreshActiveTransport();
                    }
                    NotifyStateChanged();
                }
                break;
            }

            case Message.Notification notif:
                if (!FocusMode.AcceptsRemoteEvent(notif.Timestamp)) break;
                NotificationMirror.RecordSeen(notif.AppId, notif.AppName);
                if (!Settings.NotificationsEnabled || !NotificationMirror.IsEnabled(notif.AppId)) break;
                if (Settings.SuppressNotificationsDuringAndroidDnd && notif.IsDoNotDisturbActive) break;
                if (!Settings.NotificationDedupExceptions.Contains(notif.AppId) &&
                    DesktopAppsSnapshot().Match(notif.AppId, notif.AppName)?.Running == true) break;
                var iconPath = Settings.ShowNotificationAppIcon
                    ? NotificationMirror.GetIconFilePath(notif.AppId)
                    : null;
                _notificationPresenter.PresentNotification(new MirroredNotificationRequest(
                    AppId: notif.AppId,
                    AppName: notif.AppName,
                    Title: notif.Title,
                    Body: notif.Body,
                    IconFilePath: iconPath,
                    NotificationId: notif.NotificationId,
                    NotificationPostTime: notif.Timestamp,
                    CanOpenOnPhone: notif.CanOpenOnPhone,
                    CanReply: notif.CanReply,
                    CanMarkRead: notif.CanMarkRead,
                    CanArchive: notif.CanArchive,
                    PlaySound: Settings.PlayNotificationSound));
                break;

            case Message.NotificationReplyResult replyResult:
            {
                bool tracked;
                lock (_stateLock) tracked = _pendingNotificationReplies.Remove(replyResult.RequestId);
                if (tracked && !replyResult.Accepted)
                {
                    bool ru = Settings.Language == AppLanguage.Ru;
                    var title = ru ? "Не удалось отправить ответ" : "Could not send reply";
                    var body = ru ? "Откройте переписку на Android и попробуйте снова." : "Open the conversation on your Android and try again.";
                    _notificationPresenter.PresentReplyNotice(title, body);
                    FeedbackToastRequested?.Invoke(title);
                }
                break;
            }

            case Message.NotificationQuickActionResult qaResult:
            {
                (DateTimeOffset ExpiresAt, string? DeliveredTag) pending;
                bool tracked;
                lock (_stateLock) tracked = _pendingNotificationQuickActions.Remove(qaResult.RequestId, out pending);
                if (tracked)
                {
                    if (qaResult.Accepted && !string.IsNullOrEmpty(pending.DeliveredTag))
                    {
                        _notificationPresenter.DismissDeliveredNotification(pending.DeliveredTag);
                    }
                    else if (!qaResult.Accepted)
                    {
                        var msg = Settings.Language == AppLanguage.Ru
                            ? "Не удалось выполнить действие с уведомлением"
                            : "Could not perform notification action";
                        LastError = msg;
                        FeedbackToastRequested?.Invoke(msg);
                    }
                }
                break;
            }

            case Message.NotificationAppCatalog catalog:
                if (!string.IsNullOrWhiteSpace(catalog.DeviceName) && Settings.PairedAndroidName != catalog.DeviceName)
                {
                    Settings.PairedAndroidName = catalog.DeviceName;
                    _settingsStore.Save(Settings);
                }
                NotificationMirror.ApplyCatalogPage(
                    catalog.CatalogId,
                    catalog.DeviceName,
                    catalog.PageIndex,
                    catalog.PageCount,
                    catalog.Apps);
                if (sourceTransportId == TransportPriorityDefaults.Ble &&
                    catalog.PageCount > 0 && catalog.PageIndex + 1 >= catalog.PageCount)
                {
                    CompleteBleStartupSyncAfterCatalog();
                }
                NotifyStateChanged();
                break;

            case Message.MusicState musicMsg:
                if (string.IsNullOrEmpty(musicMsg.State.SessionId))
                {
                    CurrentMusic = null;
                    MusicStateReceivedAt = null;
                    ScheduleMusicDismissReset();
                }
                else
                {
                    CancelMusicDismissReset();
                    CurrentMusic = musicMsg.State;
                    MusicStateReceivedAt = DateTimeOffset.UtcNow;
                }
                NotifyStateChanged();
                break;

            case Message.FindPhoneState fpState:
            {
                bool handled = false;
                lock (_stateLock)
                {
                    bool ackLatest = fpState.RequestId == _latestFindPhoneRequestId;
                    bool stopsActive = !fpState.Active &&
                                       !string.IsNullOrEmpty(fpState.SessionId) &&
                                       fpState.SessionId == _activeFindPhoneSessionId;
                    if (ackLatest || stopsActive)
                    {
                        handled = true;
                        if (ackLatest) _latestFindPhoneRequestId = null;
                        _activeFindPhoneSessionId = fpState.Active ? fpState.SessionId : null;
                        IsFindingPhone = fpState.Active;
                    }
                }
                if (handled)
                {
                    if (fpState.Active)
                    {
                        ScheduleFindPhoneDeadline(fpState.SessionId, "start");
                    }
                    else
                    {
                        CancelFindPhoneDeadline();
                    }
                    if (!string.IsNullOrEmpty(fpState.Error))
                    {
                        var errText = Settings.Language == AppLanguage.Ru
                            ? "Android не смог изменить сигнал поиска"
                            : "Android could not change the search signal";
                        LastError = errText;
                        FeedbackToastRequested?.Invoke(errText);
                    }
                    NotifyStateChanged();
                }
                break;
            }

            case Message.HotspotCredentials answer:
                _hotspot.Answer(answer.RequestId, !string.IsNullOrEmpty(answer.Error));
                NotifyStateChanged();
                break;
            case Message.HotspotStatus status:
                _hotspot.Status(status.Active);
                NotifyStateChanged();
                break;
            case Message.HotspotStop:
                _hotspot.Status(false);
                NotifyStateChanged();
                break;

            case Message.RemoteScanResult scanResult:
            {
                if (DocumentScan.AcceptResult(
                    scanResult.RequestId, scanResult.Kind, scanResult.Format, scanResult.Value, scanResult.Error))
                {
                    break;
                }
                long scanNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var (handled, _, _) = RemoteScan.AcceptResult(
                    scanResult.RequestId, scanResult.Kind, scanResult.Format, scanResult.Value, scanResult.Error, scanNow);
                if (handled) CancelRemoteScanTimeout();
                break;
            }

            case Message.FileResult fileRes:
                _fileServer?.ApplyResult(fileRes.TransferId, fileRes.Success, fileRes.Error);
                SyncFolder.ApplyResult(fileRes.TransferId, fileRes.Success, fileRes.Error);
                break;

            case Message.StorageListResponse listResp:
                if (ExplorerResponse(listResp.RequestId, listResp)) break;
                if (MediaImport.HandleMessage(listResp)) break;
                CancelBrowserTimeout(listResp.RequestId);
                var (nextList, thumbs, sidebarPreload) = FileBrowser.ApplyListResponse(listResp);
                if (nextList is not null) _ = SendBrowserListRequestAsync(nextList);
                if (sidebarPreload is not null) _ = SendBrowserListRequestAsync(sidebarPreload);
                foreach (var tr in thumbs) _ = SendBrowserThumbnailRequestAsync(tr);
                break;

            case Message.StorageDownloadResult dlRes:
                if (ExplorerResponse(dlRes.RequestId, dlRes)) break;
                if (MediaImport.HandleMessage(dlRes)) break;
                bool isPreview = FileBrowser.IsPendingPreview(dlRes.TransferId);
                if (isPreview && !dlRes.Success) CancelPreviewTimeout();
                if (!dlRes.Success) _fileServer?.CancelExpectedBrowserUpload(dlRes.TransferId);
                FileBrowser.ApplyDownloadResult(dlRes);
                break;

            case Message.StorageThumbnailResult thumbRes:
                if (_thumbnails.TryGetValue(thumbRes.RequestId, out var thumbnail))
                {
                    thumbnail.TrySetResult(thumbRes);
                    break;
                }
                CancelBrowserTimeout(thumbRes.RequestId);
                var (recoveryReload, nextThumb) = FileBrowser.ApplyThumbnailResult(thumbRes);
                if (recoveryReload is not null) _ = SendBrowserListRequestAsync(recoveryReload);
                if (nextThumb is not null) _ = SendBrowserThumbnailRequestAsync(nextThumb);
                break;

            case Message.StorageMutationResult mutRes:
                if (_mutations.TryGetValue(mutRes.RequestId, out var mutation))
                {
                    mutation.TrySetResult(mutRes);
                    break;
                }
                CancelBrowserTimeout(mutRes.RequestId);
                var mutReload = FileBrowser.ApplyMutationResult(mutRes);
                if (mutReload is not null) _ = SendBrowserListRequestAsync(mutReload);
                break;

            case Message.StorageUploadResult upRes:
                if (_writes.TryGetValue(upRes.RequestId, out var write))
                {
                    write.TrySetResult(upRes);
                    break;
                }
                _fileServer?.ApplyResult(upRes.TransferId, upRes.Success, upRes.Error);
                if (upRes.Success) ReloadFileBrowser();
                break;

            case Message.MirrorFeedback feedback:
                BroadcastQuality?.Report(feedback, Environment.TickCount64);
                break;
            case Message.RemoteControl rc:
                HandleIncomingRemoteControl(rc, sourceTransportId);
                break;
            case Message.RemoteControlResult rcResult:
                HandleIncomingRemoteControlResult(rcResult, sourceTransportId);
                break;
            case Message.MirrorRequest or Message.MirrorState:
                if (sourceTransportId != TransportPriorityDefaults.Ble && HasBulkConnection) MirrorCommand?.Invoke(message);
                break;
            case var m when TryHandlePersonalMessage(m, sourceTransportId):
                break;

            case Message.DataPermissionStatus perm:
                TaskCompletionSource<Message.DataPermissionStatus>? permTcs;
                lock (_stateLock) _pendingPermissionChecks.Remove(perm.RequestId, out permTcs);
                permTcs?.TrySetResult(perm);
                break;

            case Message.Clipboard clip:
                if (!Settings.ClipboardSyncEnabled) break;
                if (!FocusMode.AcceptsRemoteEvent(clip.Timestamp)) break;
                if (clip.EventId == _lastAppliedRemoteEventId) break;
                _lastAppliedRemoteEventId = clip.EventId;
                lock (_stateLock)
                {
                    _currentClipboardSnapshot = (new ClipboardContent.Text(clip.Text), clip.EventId, clip.Timestamp);
                }
                ClipboardHistory.RecordText(clip.Text, clip.EventId, clip.Timestamp, ClipboardHistorySource.Remote, peerId: PairedAndroidFingerprintHex);
                _clipboardWatcher.ApplyRemoteText(clip.Text);
                break;

            case Message.ClipboardImage clipImg:
                if (!Settings.ClipboardSyncEnabled) break;
                if (!FocusMode.AcceptsRemoteEvent(clipImg.Timestamp)) break;
                if (clipImg.Data.Length == 0 || clipImg.Data.Length > ClipboardLimits.MaximumClipboardImageBytes) break;
                if (clipImg.EventId == _lastAppliedRemoteEventId) break;
                _lastAppliedRemoteEventId = clipImg.EventId;
                lock (_stateLock)
                {
                    _currentClipboardSnapshot = (new ClipboardContent.Image(clipImg.Data, clipImg.MimeType), clipImg.EventId, clipImg.Timestamp);
                }
                ClipboardHistory.RecordImage(clipImg.Data, clipImg.MimeType, clipImg.EventId, clipImg.Timestamp, ClipboardHistorySource.Remote, PairedAndroidFingerprintHex);
                _clipboardWatcher.ApplyRemoteImage(clipImg.Data, clipImg.MimeType);
                break;

            case Message.OneTimeCode otp:
                if (!Settings.OneTimeCodeEnabled) break;
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (!_oneTimeCodeGate.Accept(otp.Code, otp.RequestId, otp.CreatedAt, otp.ExpiresAt, now)) break;
                if (!FocusMode.AcceptsRemoteEvent(otp.CreatedAt) || otp.ExpiresAt <= now) break;
                if (!_clipboardWatcher.CopySensitiveText(otp.Code))
                {
                    LastError = "Could not copy the one-time code";
                    break;
                }
                ClipboardHistory.RecordText(otp.Code, $"otp:{otp.RequestId}", now, ClipboardHistorySource.Remote, isOneTimeCode: true);
                _notificationPresenter.PresentOneTimeCodeCopied(otp.RequestId, otp.ExpiresAt);
                FeedbackToastRequested?.Invoke(Settings.Language == AppLanguage.Ru
                    ? "Код подтверждения скопирован"
                    : "Verification code copied");
                NotifyStateChanged();
                break;

            case Message.LinkHandoff link:
                long linkNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (_linkHandoffGate.Accept(link.RequestId, link.Url, link.CreatedAt, linkNow, out var normalizedUrl))
                {
                    _urlLauncher.OpenUrl(normalizedUrl);
                }
                break;

            case Message.BleIdentity bleId:
                _enrollmentStore?.SaveAndroidBleKeyIfUnset(bleId.StaticPublicKey);
                StartSecondaryTransportsIfEligible();
                break;

            case Message.DataTunnelOpen tunnel:
                _cloudTransport?.OpenDataTunnel(tunnel.Service, tunnel.RequestId);
                break;

            case Message.Unpair:
                StopSecondaryTransports();
                ClearEnrollmentLocal();
                break;
        }
        return Task.CompletedTask;
    }

    private Message.SyncSettings BuildSyncSettingsMessage() => new(
        HistoryLimit: Settings.HistoryLimit,
        ClipboardSyncEnabled: Settings.ClipboardSyncEnabled,
        NotificationsEnabled: Settings.NotificationsEnabled,
        DisabledNotificationAppIds: Settings.DisabledNotificationAppIds,
        UpdatedAt: Settings.SyncSettingsUpdatedAt,
        OriginDeviceId: DeviceId,
        TransportPriority: Settings.TransportPriority,
        CloudFallbackEnabled: Settings.CloudFallbackEnabled,
        MediaImportEnabled: Settings.MediaImportEnabled,
        MediaImportMode: Settings.MediaImportMode,
        MediaImportSince: Settings.MediaImportSinceMillis,
        OneTimeCodeEnabled: Settings.OneTimeCodeEnabled,
        RelayAddress: Settings.RelayUpdatedAt > 0 ? (Settings.RelayAddress ?? string.Empty) : null,
        RelayUpdatedAt: Settings.RelayUpdatedAt > 0 ? Settings.RelayUpdatedAt : null);

    private async Task OpenNotificationOnPhoneAsync(string notificationId)
    {
        if (string.IsNullOrEmpty(notificationId) || !IsConnected || _router is null) return;
        await SendBestEffortAsync(new Message.NotificationAction(notificationId)).ConfigureAwait(false);
    }

    private async Task ReplyToNotificationAsync(string notificationId, string text)
    {
        if (string.IsNullOrEmpty(notificationId) || string.IsNullOrWhiteSpace(text) || text.Length > 4_096) return;
        var now = DateTimeOffset.UtcNow;
        var requestId = Guid.NewGuid().ToString();
        lock (_stateLock)
        {
            foreach (var key in _pendingNotificationReplies.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList())
                _pendingNotificationReplies.Remove(key);
            if (_pendingNotificationReplies.Count >= 64)
            {
                var oldest = _pendingNotificationReplies.MinBy(kv => kv.Value).Key;
                _pendingNotificationReplies.Remove(oldest);
            }
            _pendingNotificationReplies[requestId] = now.AddSeconds(180);
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            bool expired;
            lock (_stateLock) expired = _pendingNotificationReplies.Remove(requestId);
            if (expired)
            {
                bool ru = Settings.Language == AppLanguage.Ru;
                var title = ru ? "Ответ не подтверждён" : "Reply not confirmed";
                var body = ru ? "Проверьте переписку на Android перед повтором." : "Check the conversation on your Android before trying again.";
                LastError = title;
                _notificationPresenter.PresentReplyNotice(title, body);
                FeedbackToastRequested?.Invoke(title);
            }
        });

        if (!IsConnected || _router is null)
        {
            bool removed;
            lock (_stateLock) removed = _pendingNotificationReplies.Remove(requestId);
            if (removed)
            {
                bool ru = Settings.Language == AppLanguage.Ru;
                var title = ru ? "Не удалось отправить ответ" : "Could not send reply";
                var body = ru ? "Нет подключения к Android." : "Android is disconnected.";
                _notificationPresenter.PresentReplyNotice(title, body);
                FeedbackToastRequested?.Invoke(title);
            }
            return;
        }

        try
        {
            await _router.SendLightAsync(new Message.NotificationReply(
                notificationId, requestId, now.ToUnixTimeMilliseconds(), text)).ConfigureAwait(false);
        }
        catch
        {
            bool removed;
            lock (_stateLock) removed = _pendingNotificationReplies.Remove(requestId);
            if (removed)
            {
                bool ru = Settings.Language == AppLanguage.Ru;
                var title = ru ? "Не удалось отправить ответ" : "Could not send reply";
                var body = ru ? "Откройте переписку на Android и попробуйте снова." : "Open the conversation on your Android and try again.";
                _notificationPresenter.PresentReplyNotice(title, body);
                FeedbackToastRequested?.Invoke(title);
            }
        }
    }

    private async Task PerformNotificationQuickActionAsync(string notificationId, long postTime, string action, string deliveredTag)
    {
        if (string.IsNullOrEmpty(notificationId) || postTime <= 0 || action is not ("mark_read" or "archive" or "close")) return;
        var now = DateTimeOffset.UtcNow;
        var requestId = Guid.NewGuid().ToString();
        lock (_stateLock)
        {
            foreach (var key in _pendingNotificationQuickActions.Where(kv => kv.Value.ExpiresAt <= now).Select(kv => kv.Key).ToList())
                _pendingNotificationQuickActions.Remove(key);
            _pendingNotificationQuickActions[requestId] = (now.AddSeconds(180), action == "close" ? deliveredTag : null);
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            bool expired;
            lock (_stateLock) expired = _pendingNotificationQuickActions.Remove(requestId);
            if (expired)
            {
                var msg = Settings.Language == AppLanguage.Ru
                    ? "Действие с уведомлением не подтверждено"
                    : "Notification action not confirmed";
                LastError = msg;
                FeedbackToastRequested?.Invoke(msg);
            }
        });

        if (!IsConnected || _router is null)
        {
            lock (_stateLock) _pendingNotificationQuickActions.Remove(requestId);
            return;
        }

        await SendBestEffortAsync(new Message.NotificationQuickAction(
            notificationId, requestId, now.ToUnixTimeMilliseconds(), postTime, action)).ConfigureAwait(false);
    }

    private void ScheduleFindPhoneDeadline(string requestId, string action)
    {
        CancelFindPhoneDeadline();
        if (action != "start") return;
        var cts = new CancellationTokenSource();
        _findPhoneDeadlineCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(65), cts.Token).ConfigureAwait(false);
                bool reset = false;
                lock (_stateLock)
                {
                    if (_latestFindPhoneRequestId == requestId || _activeFindPhoneSessionId == requestId)
                    {
                        _latestFindPhoneRequestId = null;
                        _activeFindPhoneSessionId = null;
                        IsFindingPhone = false;
                        reset = true;
                    }
                }
                if (reset) NotifyStateChanged();
            }
            catch (OperationCanceledException) { }
        });
    }

    private void CancelFindPhoneDeadline()
    {
        _findPhoneDeadlineCts?.Cancel();
        _findPhoneDeadlineCts?.Dispose();
        _findPhoneDeadlineCts = null;
    }

    private void ScheduleRemoteScanTimeout(string requestId)
    {
        CancelRemoteScanTimeout();
        var cts = new CancellationTokenSource();
        _remoteScanTimeoutCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(RemoteScanCoordinator.DefaultTimeoutMs), cts.Token).ConfigureAwait(false);
                RemoteScan.ExpireIfMatch(requestId);
            }
            catch (OperationCanceledException) { }
        });
    }

    private void CancelRemoteScanTimeout()
    {
        _remoteScanTimeoutCts?.Cancel();
        _remoteScanTimeoutCts?.Dispose();
        _remoteScanTimeoutCts = null;
    }

    private void ScheduleMusicDismissReset()
    {
        if (_musicDismissResetCts is not null) return;
        var cts = new CancellationTokenSource();
        _musicDismissResetCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), cts.Token).ConfigureAwait(false);
                if (CurrentMusic is null)
                {
                    IsMusicWidgetDismissed = false;
                    NotifyStateChanged();
                }
                _musicDismissResetCts = null;
            }
            catch (OperationCanceledException) { }
        });
    }

    private void CancelMusicDismissReset()
    {
        _musicDismissResetCts?.Cancel();
        _musicDismissResetCts?.Dispose();
        _musicDismissResetCts = null;
    }

    private void ResetPeerTransientState()
    {
        CancelFindPhoneDeadline();
        CancelRemoteScanTimeout();
        CancelMusicDismissReset();
        lock (_stateLock)
        {
            _latestFindPhoneRequestId = null;
            _activeFindPhoneSessionId = null;
            _ringerOverrideUntil = DateTimeOffset.MinValue;
            _dndOverrideUntil = DateTimeOffset.MinValue;
            IsFindingPhone = false;
            PeerIsDoNotDisturbActive = null;
            PeerHasNotificationPolicyAccess = null;
            PeerRingerMode = null;
            CurrentMusic = null;
            MusicStateReceivedAt = null;
        }
        RemoteScan.Reset();
        ActiveRemoteScanCard = null;
    }

    private string FormatRemoteScanError(RemoteScanErrorKind kind)
    {
        bool ru = Settings.Language == AppLanguage.Ru;
        return kind switch
        {
            RemoteScanErrorKind.Expired => ru ? "Время ожидания сканера Android истекло" : "Android scanner request expired",
            RemoteScanErrorKind.CardNumberUnavailable => ru ? "Номер карты недоступен по NFC" : "No payment card number was available over NFC",
            RemoteScanErrorKind.NfcReadFailed => ru ? "Не удалось прочитать NFC-карту" : "The NFC card could not be read",
            RemoteScanErrorKind.InvalidResult => ru ? "Android вернул некорректный результат" : "Android returned an invalid scan result",
            _ => ru ? "Android не смог считать код" : "Android could not scan the code"
        };
    }

    private void StopQrRefreshTimer()
    {
        _qrRefreshTimer?.Dispose();
        _qrRefreshTimer = null;
    }

    private void NotifyStateChanged()
    {
        if (_mdns is not null)
        {
            MdnsStatus = _mdns.Status;
        }
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        UpdateMicrophoneRoute(false);
        _disposed = true;
        StopExplorer();
        StopQrRefreshTimer();
        StopSyncScheduler();
        CancelFindPhoneDeadline();
        CancelRemoteScanTimeout();
        CancelMusicDismissReset();
        CancelPreviewTimeout();
        DisposeControlSubsystem();
        StopSecondaryTransports();
        MediaImport.Dispose();
        DocumentScan.Dispose();
        StopMirrorListener();
        _fileServer?.Dispose();
        _mdns?.Dispose();
        _peerCheckServer?.Dispose();
        _lanServer?.Dispose();
        FocusMode.Dispose();
        if (_ownsClipboardWatcher) _clipboardWatcher.Dispose();
        _tlsIdentity?.Dispose();
    }
}

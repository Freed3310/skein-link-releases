import AppKit
import ApplicationServices
import Combine
import CoreBluetooth
import Foundation
import IOKit.ps
import Network
import OSLog
import Security

private let skeinLinkLanPort: NWEndpoint.Port = 57_996
private let lanHeartbeatIntervalNanoseconds: UInt64 = 5_000_000_000
private let fallbackLanSilenceThreshold: TimeInterval = 10
private let bleHeartbeatIntervalNanoseconds: UInt64 = 5_000_000_000
private let bleStartupCatalogFallbackNanoseconds: UInt64 = 60_000_000_000
private let bleSidecarRevalidationThreshold: TimeInterval = 10
private let startupTimeoutNanoseconds: UInt64 = 20_000_000_000
private let blePeerSilenceTimeout: TimeInterval = 60
private let startupLogger = Logger(subsystem: "com.skeinlink.mac", category: "startup")

private struct PendingNotificationQuickAction {
    let expiresAt: Date
    let deliveredNotificationId: String?
}

func pairingPayloadRefreshDelayNanoseconds(expiresAt: Int64, nowMillis: Int64) -> UInt64 {
    let difference = expiresAt.subtractingReportingOverflow(nowMillis)
    guard !difference.overflow else { return UInt64.max }
    guard difference.partialValue > 0 else { return 0 }
    let nanoseconds = UInt64(difference.partialValue).multipliedReportingOverflow(by: 1_000_000)
    return nanoseconds.overflow ? UInt64.max : nanoseconds.partialValue
}

enum PeerConnectionState {
    case disconnected
    case connected
}

enum ServerStartupIssue: Equatable {
    case localNetworkUnavailable
    case anotherInstance
    case failed
}

private struct StartupSecurityContext: @unchecked Sendable {
    let identity: SecIdentity
    let fingerprint: [UInt8]
    let enrollmentStore: EnrollmentStore
    let isPaired: Bool
    let androidPairedAt: Date?
    let blePeerIdentityStore: BlePeerIdentityStore
}

struct BleStartupSyncGate {
    private(set) var isWaitingForCatalog = false

    mutating func begin(hasActiveLanConnection: Bool) -> Bool {
        isWaitingForCatalog = !hasActiveLanConnection
        return !isWaitingForCatalog
    }

    mutating func catalogCompleted() -> Bool {
        guard isWaitingForCatalog else { return false }
        isWaitingForCatalog = false
        return true
    }

    mutating func fallbackExpired() -> Bool {
        catalogCompleted()
    }

    mutating func reset() {
        isWaitingForCatalog = false
    }
}

struct AndroidDataPermissions: Equatable {
    let files: Bool
    let photos: Bool
    let contacts: Bool
}

@MainActor
final class SkeinLinkServer: ObservableObject {
    var onFileBrowserPreviewReady: ((URL) -> Void)?
    @Published private(set) var isListening = false
    @Published private(set) var startupIssue: ServerStartupIssue?
    @Published private(set) var connectionState: PeerConnectionState = .disconnected {
        didSet {
            guard oldValue != connectionState else { return }
            hotspotCoordinator.lanConnectionChanged(connected: connectionState == .connected)
            refreshCableExpectation()
        }
    }
    @Published private(set) var bleConnectionState: BleConnectionState = .stopped
    @Published private(set) var usbConnectionState: UsbConnectionState = .stopped
    @Published private(set) var cloudConnectionState: CloudConnectionState = .stopped
    @Published private(set) var activeTransportId: String? = nil {
        didSet {
            guard oldValue != activeTransportId else { return }
            personalDataStore.callConnectionChanged(activeTransportId != nil)
            if activeTransportId == nil {
                universalControlSendQueue.clear()
                musicState = nil
                musicStateReceivedAt = nil
                peerBatteryLevel = nil
                peerBatteryCharging = nil
                androidDoNotDisturbActive = nil
                androidNotificationPolicyAccess = nil
                androidRingerMode = nil
            }
            macUnlockManager.peerConnectionChanged(activeTransportId != nil)
            universalControlManager.peerConnectionChanged(activeTransportId != nil)
        }
    }
    @Published private(set) var pairingPayload: PairingPayload?
    @Published private(set) var pairingCode: String?
    @Published private(set) var pairingSucceeded = false
    @Published private(set) var awaitingPairingActivation = false
    @Published private(set) var isPaired = false
    private(set) var androidPairedAt: Date?
    @Published private(set) var lastError: String?
    @Published private(set) var macNotificationPermissionRequired = false
    private let macRemoteControlDispatcher = MacRemoteControlDispatcher()
    private var macRemoteCommandReplayGuard = MacRemoteCommandReplayGuard()
    lazy var macUnlockManager = MacUnlockManager()
    let universalControlManager = UniversalControlManager()
    private var universalControlSendQueue = UniversalControlSendQueue()
    private var universalControlSendTask: Task<Void, Never>?
    private let remoteControlLogger = Logger(subsystem: "com.skeinlink.mac", category: "RemoteControl")
    private let pairingLogger = Logger(subsystem: "com.skeinlink.mac", category: "Pairing")
    private let findPhoneLogger = Logger(subsystem: "com.skeinlink.mac", category: "FindPhone")
    private let notificationReplyLogger = Logger(subsystem: "com.skeinlink.mac", category: "NotificationReply")
    private let wifiLocationAuthorizer = WiFiLocationAuthorizer()
    @Published private(set) var androidDeviceName =
        UserDefaults.standard.string(forKey: "skeinlink.androidDeviceName") ?? "Android Device"
    @Published private(set) var peerBatteryLevel: Int?
    @Published private(set) var peerBatteryCharging: Bool?
    @Published private(set) var androidDoNotDisturbActive: Bool?
    @Published private(set) var androidNotificationPolicyAccess: Bool?
    @Published private(set) var androidRingerMode: String?
    @Published private(set) var musicState: MusicState?
    @Published private(set) var musicStateReceivedAt: Date?
    @Published private(set) var isAndroidMusicWidgetDismissed = false
    private var musicDismissResetTask: Task<Void, Never>?
    var shouldShowAndroidMusicWidget: Bool {
        showsAndroidMusicWidget && activeTransportId != nil &&
            musicState != nil && !isAndroidMusicWidgetDismissed
    }

    func dismissAndroidMusicWidget() {
        musicDismissResetTask?.cancel()
        isAndroidMusicWidgetDismissed = true
    }
    @Published var showsAndroidMusicWidget =
        UserDefaults.standard.object(forKey: "skeinlink.showsAndroidMusicWidget") as? Bool ?? true {
        didSet {
            UserDefaults.standard.set(showsAndroidMusicWidget, forKey: "skeinlink.showsAndroidMusicWidget")
        }
    }
    @Published private(set) var isFindingPhone = false
    @Published private(set) var isRemoteScanPending = false
    @Published private(set) var remoteScanCard: RemoteScanCard?
    @Published private(set) var wifiSharePresentation: WiFiSharePresentation?
    private lazy var remoteScanCoordinator = RemoteScanCoordinator(
        sendControl: { [weak self] in self?.sendControl($0) },
        onPending: { [weak self] in self?.isRemoteScanPending = $0 },
        onCard: { [weak self] in self?.remoteScanCard = $0 },
        onError: { [weak self] in self?.lastError = $0 }
    )
    private lazy var wifiShareCoordinator = WiFiShareCoordinator(
        authorize: { [weak self] in self?.wifiLocationAuthorizer.authorize($0) },
        onPresentation: { [weak self] in self?.wifiSharePresentation = $0 }
    )
    private var activeFindPhoneSessionId: String?
    private var latestFindPhoneRequestId: String?
    private var findPhoneResetTask: Task<Void, Never>?
    private var seenLinkHandoffIds = Set<String>()
    private var recentLinkHandoffIds: [String] = []
    private var pendingNotificationReplies: [String: Date] = [:]
    private var pendingNotificationQuickActions: [String: PendingNotificationQuickAction] = [:]
    @Published var clipboardSyncEnabled = UserDefaults.standard.object(forKey: "clipboardSyncEnabled") as? Bool ?? true {
        didSet {
            UserDefaults.standard.set(clipboardSyncEnabled, forKey: "clipboardSyncEnabled")
            settingsDidChange()
        }
    }
    @Published var oneTimeCodeEnabled = UserDefaults.standard.bool(forKey: "oneTimeCodeEnabled") {
        didSet {
            UserDefaults.standard.set(oneTimeCodeEnabled, forKey: "oneTimeCodeEnabled")
            if oldValue != oneTimeCodeEnabled { settingsDidChange() }
        }
    }
    @Published var notificationsEnabled = UserDefaults.standard.object(forKey: "notificationsEnabled") as? Bool ?? true {
        didSet {
            UserDefaults.standard.set(notificationsEnabled, forKey: "notificationsEnabled")
            settingsDidChange()
        }
    }
    let androidMicrophoneDriverInstaller = AndroidMicrophoneDriverInstaller()
    @Published var androidMicrophoneError: String?
    @Published var androidMicrophoneEnabled =
        UserDefaults.standard.object(forKey: "skeinlink.androidMicrophoneEnabled") as? Bool ?? false {
        didSet {
            guard androidMicrophoneEnabled != oldValue else { return }
            UserDefaults.standard.set(androidMicrophoneEnabled, forKey: "skeinlink.androidMicrophoneEnabled")
            if androidMicrophoneEnabled {
                androidMicrophoneDriverInstaller.ensureInstalled { [weak self] installed in
                    guard let self, !installed, self.androidMicrophoneEnabled else { return }
                    self.androidMicrophoneEnabled = false
                }
            }
            settingsDidChange()
        }
    }
    @Published var suppressNotificationsDuringAndroidDoNotDisturb =
        UserDefaults.standard.object(forKey: "suppressNotificationsDuringAndroidDoNotDisturb") as? Bool ?? false {
        didSet {
            UserDefaults.standard.set(
                suppressNotificationsDuringAndroidDoNotDisturb,
                forKey: "suppressNotificationsDuringAndroidDoNotDisturb"
            )
        }
    }
    let focusMode = FocusModeStore()
    let clipboardHistoryStore = ClipboardHistoryStore()
    let transportPriorityStore = TransportPriorityStore()
    let hotspotCoordinator = HotspotCoordinator()
    let notificationMirrorStore = NotificationMirrorSettingsStore()
    let fileTransferStore = FileTransferStore()
    lazy var documentScanStore: DocumentScanStore = {
        let store = DocumentScanStore(transfers: fileTransferStore)
        store.onStateChange = { [weak self] in self?.objectWillChange.send() }
        return store
    }()
    private var fileQueueRetryTask: Task<Void, Never>?
    private var sendingFileOffers = false

    private var fileQueuePeerId: String? {
        enrollmentStore?.pinnedFingerprint?.map { String(format: "%02x", $0) }.joined()
    }
    var androidCertificateFingerprint: String? { fileQueuePeerId }
    let fileStorageSettings = FileStorageSettingsStore()
    let mediaImportSettings = MediaImportSettingsStore()
    private let mediaImportLedger = MediaImportLedger()
    private let systemPhotoLibraryImporter = SystemPhotoLibraryImporter()
    let syncFolderManager = SyncFolderManager(loadImmediately: false)
    let fileBrowserStore = FileBrowserStore()
    private lazy var fileBrowserCoordinator = FileBrowserCoordinator(
        store: fileBrowserStore,
        transfers: fileTransferServer,
        currentLink: { [weak self] in self?.preferredBulkControlLink },
        peerName: { [weak self] in self?.androidDeviceName ?? "Android" },
        onPreviewReady: { [weak self] url in self?.onFileBrowserPreviewReady?(url) }
    )
    let screenMirrorSession = ScreenMirrorSession()
    let macScreenBroadcastSession = MacScreenBroadcastSession()
    let personalDataStore = PersonalDataStore()
    let callRingtoneSettings = CallRingtoneSettings()
    @Published var calendarSyncIntervalMinutes: Int = CalendarSyncInterval.sanitize(
        UserDefaults.standard.object(forKey: "skeinlink.calendarSyncIntervalMinutes") as? Int
    ) {
        didSet {
            guard calendarSyncIntervalMinutes != oldValue else { return }
            UserDefaults.standard.set(calendarSyncIntervalMinutes, forKey: "skeinlink.calendarSyncIntervalMinutes")
            startPeriodicCalendarSync()
            if !applyingRemoteSettings { settingsDidChange() }
        }
    }

    @Published private(set) var nextCalendarSyncDate: Date?

    let calendarSync = CalendarSyncCoordinator()
    let reminderSync = ReminderSyncCoordinator()

    private var listener: NWListener?
    private var peerCheckListener: NWListener?
    private var peerCheckConnections: [ObjectIdentifier: NWConnection] = [:]
    private var startupTask: Task<Void, Never>?
    private var startupWatchdogTask: Task<Void, Never>?
    private var pairingPayloadRefreshTask: Task<Void, Never>?
    private var fingerprint: [UInt8] = []
    private let clipboardWatcher = ClipboardWatcher()
    private let snapshotStore = ClipboardSnapshotStore()
    private let notificationPresenter = NotificationPresenter()
    private var oneTimeCodeGate = OneTimeCodeEventGate()
    private var enrollmentStore: EnrollmentStore?
    private var blePeerIdentityStore: BlePeerIdentityStore?
    private var bleCentral: BleCentralManager?
    var bluetoothAvailability: CBManagerState? { bleCentral?.bluetoothAvailability }
    private var usbTransport: UsbTransport?
    private var cloudTransport: CloudTransport?
    private var periodicCalendarSyncTask: Task<Void, Never>?
    private var syncFolderScheduler: SyncFolderScheduler?
    private var syncFolderSelectionTask: Task<Void, Never>?
    private var syncFolderSelectionID = UUID()
    private var syncFolderSelectionInProgress = false
    private var syncFolderTaskKey: String?
    private var syncFolderRetryAfter: Date?
    private lazy var mediaImportCoordinator = MediaImportCoordinator(
        settings: mediaImportSettings, ledger: mediaImportLedger,
        transfers: fileTransferServer, photoLibrary: systemPhotoLibraryImporter,
        currentLink: { [weak self] in self?.preferredBulkControlLink },
        currentPeerID: { [weak self] in self?.fileQueuePeerId }
    )
    private var connectionWorkEnabled = false
    private var lanHeartbeatTask: Task<Void, Never>?
    private var bleHeartbeatTask: Task<Void, Never>?
    private var bleStartupSyncFallbackTask: Task<Void, Never>?
    private var bleStartupSyncGate = BleStartupSyncGate()
    private var lastLanPayloadAt: Date?
    private var lastBlePayloadAt: Date?
    private var pendingDataPermissionRequests: [String: (AndroidDataPermissions?) -> Void] = [:]
    private var pendingAndroidFingerprint: [UInt8]?
    private var pendingPreparation: PreparedAndroidEnrollment?
    private var pendingLanActivation: AsyncFramedConnection?
    private var activeConnection: AsyncFramedConnection? {
        didSet {
            refreshFileBrowserSession()
            refreshLanHeartbeat()
            refreshSyncFolderTask()
        }
    }
    var hasActiveLanConnection: Bool {
        preferredBulkControlLink != nil
    }
    var isBleOnlyConnection: Bool { resolveActiveTransportId() == TransportPriority.ble }
    private var historyCopyTask: Task<Void, Never>?
    private var currentClipboardSnapshot: ClipboardSnapshot?
    private var lastAppliedRemoteEventId: String?
    private let peerSettingsVersionStore = PeerSettingsVersionStore()
    private var applyingRemoteSettings = false

    func setMediaImportEnabled(_ enabled: Bool) {
        guard mediaImportSettings.enabled != enabled else { return }
        resetMediaImportWork()
        mediaImportSettings.setEnabled(enabled)
        settingsDidChange()
        refreshMediaImportTask()
        if enabled, mediaImportSettings.destination == .photos { requestPhotoLibraryAccess() }
    }

    func setMediaImportMode(_ mode: MediaImportMode) {
        guard mediaImportSettings.mode != mode else { return }
        resetMediaImportWork()
        mediaImportSettings.setMode(mode)
        settingsDidChange()
        refreshMediaImportTask()
    }

    func selectMediaImportDirectory(_ url: URL) {
        do {
            try mediaImportSettings.selectDirectory(url)
            resetMediaImportWork()
            refreshMediaImportTask()
        } catch {
            mediaImportSettings.lastError = error.localizedDescription
        }
    }

    func setMediaImportDestination(_ destination: MediaImportDestination) {
        guard mediaImportSettings.destination != destination else { return }
        resetMediaImportWork()
        mediaImportSettings.setDestination(destination)
        refreshMediaImportTask()
        if destination == .photos { requestPhotoLibraryAccess() }
    }

    var photoLibraryNeedsRequest: Bool {
        systemPhotoLibraryImporter.authorizationStatus == .notDetermined
    }

    var photoLibraryHasAddAccess: Bool {
        systemPhotoLibraryImporter.hasAddAccess
    }

    func requestPhotoLibraryAccess() {
        fileBrowserLogger.info("Photos add access request, current status: \(self.systemPhotoLibraryImporter.authorizationStatus.rawValue)")
        Task { [weak self] in
            guard let self else { return }
            let status = await systemPhotoLibraryImporter.requestAddAccess()
            fileBrowserLogger.info("Photos add access result: \(status.rawValue)")
            guard mediaImportSettings.destination == .photos else { return }
            if status == .authorized {
                mediaImportSettings.lastError = nil
                refreshMediaImportTask()
                tickMediaImport()
            } else {
                mediaImportSettings.lastError = SystemPhotoLibraryImporter.accessError(for: status)?.localizedDescription
            }
        }
    }

    func refreshPhotoLibraryAccess() {
        guard mediaImportSettings.destination == .photos else { return }
        if systemPhotoLibraryImporter.hasAddAccess {
            if Self.isPhotoLibraryAccessError(mediaImportSettings.lastError) {
                mediaImportSettings.lastError = nil
            }
            if mediaImportSettings.enabled {
                refreshMediaImportTask()
                tickMediaImport()
            }
        } else if mediaImportSettings.enabled {
            mediaImportSettings.lastError = systemPhotoLibraryImporter.accessError?.localizedDescription
        }
    }

    private static func isPhotoLibraryAccessError(_ message: String?) -> Bool {
        guard let message else { return false }
        return [
            SystemPhotoLibraryImportError.accessNotRequested,
            .accessDenied,
            .accessRestricted,
        ].contains { $0.localizedDescription == message }
    }
    private var pendingCatalogId: String?
    private var pendingCatalogPageCount = 0
    private var pendingCatalogPages: [Int: [NotificationAppInfo]] = [:]
    private let fileBrowserLogger = Logger(subsystem: "com.skeinlink.mac", category: "FileBrowser")
    private let calendarSyncLogger = Logger(subsystem: "com.skeinlink.mac", category: "CalendarSync")
    private lazy var fileTransferServer = FileTransferHTTPServer(
        store: fileTransferStore,
        storageSettings: fileStorageSettings,
        mediaImportSettings: mediaImportSettings,
        peerNameProvider: { [weak self] in self?.androidDeviceName ?? "Android" }
    )
    private lazy var screenMirrorServer = ScreenMirrorServer(
        session: screenMirrorSession,
        macBroadcastSession: macScreenBroadcastSession
    )
    private let androidMediaDeviceServer = AndroidMediaDeviceServer()
    var onMacScreenMirrorRequested: (() -> Void)?

    init() {
        focusMode.onStateChange = { [weak self] in self?.applyFocusMode() }
        applyFocusMode()
        hotspotCoordinator.attach(server: self)
        universalControlManager.onSend = { [weak self] gesture, requestID in
            self?.sendUniversalControlGesture(gesture, requestID: requestID)
        }
        macScreenBroadcastSession.isCloudDataPlane = { [weak self] in
            let active = self?.resolveActiveTransportId()
            return active != TransportPriority.lan && active != TransportPriority.usb
        }
        clipboardHistoryStore.onLimitChanged = { [weak self] in self?.settingsDidChange() }
        notificationMirrorStore.onSettingsChanged = { [weak self] in self?.settingsDidChange() }
        macScreenBroadcastSession.onStateChanged = { [weak self] state, startedAt in
            self?.sendMacMirrorState(state, startedAt: startedAt)
        }
        transportPriorityStore.onSettingsChanged = { [weak self] in
            self?.transportSettingsDidChange()
        }
        calendarSync.onCalendarChanged = { [weak self] in
            Task { @MainActor in
                guard let self else { return }
                await self.sendCalendarSnapshot()
                await self.resetCalendarSyncSchedule()
            }
        }
        calendarSync.onEnabledChanged = { [weak self] in self?.syncFeaturesDidChange() }
        reminderSync.onRemindersChanged = { [weak self] in
            Task { @MainActor in
                guard let self else { return }
                await self.sendReminderSnapshot()
                await self.resetCalendarSyncSchedule()
            }
        }
        reminderSync.onEnabledChanged = { [weak self] in self?.syncFeaturesDidChange() }
        startPeriodicCalendarSync()
        notificationPresenter.onError = { [weak self] message in
            Task { @MainActor in self?.lastError = message }
        }
        notificationPresenter.onPermissionRequired = { [weak self] required in
            Task { @MainActor in self?.macNotificationPermissionRequired = required }
        }
        notificationPresenter.onOpenOnPhone = { [weak self] notificationId in
            Task { @MainActor in await self?.openNotificationOnPhone(notificationId) }
        }
        notificationPresenter.onReplyToNotification = { [weak self] notificationId, text in
            Task { @MainActor in await self?.replyToNotification(notificationId, text: text) }
        }
        notificationPresenter.onQuickAction = { [weak self] notificationId, postTime, action, deliveredNotificationId in
            Task { @MainActor in
                await self?.performNotificationQuickAction(
                    notificationId,
                    postTime: postTime,
                    action: action,
                    deliveredNotificationId: deliveredNotificationId
                )
            }
        }
        notificationPresenter.onOpenScreenMirror = { [weak self] in
            Task { @MainActor in self?.onMacScreenMirrorRequested?() }
        }
        fileTransferServer.onError = { [weak self] message in
            Task { @MainActor in self?.lastError = message }
        }
        fileTransferServer.onBrowserPreviewReady = { [weak self] transferID, url in
            Task { @MainActor in
                guard let self else {
                    try? FileManager.default.removeItem(at: url.deletingLastPathComponent())
                    return
                }
                self.fileBrowserCoordinator.previewReady(transferID: transferID, url: url)
            }
        }
        fileTransferServer.onBrowserPreviewFailed = { [weak self] transferID, message in
            Task { @MainActor in
                self?.fileBrowserCoordinator.previewFailed(transferID: transferID, message: message)
            }
        }
        fileTransferServer.onSyncFolderPackageReady = { [weak self] url in
            guard let self else { throw SyncFolderError.directoryUnavailable }
            let manager = self.syncFolderManager
            let context = DispatchQueue.main.sync {
                (self.syncFolderSelectionInProgress ? nil : self.fileStorageSettings.syncDirectoryURL,
                 self.androidDeviceName, manager.currentFolderGeneration)
            }
            guard let directory = context.0 else { throw SyncFolderError.directoryUnavailable }
            do {
                try manager.performBlocking(generation: context.2) {
                    try manager.applyPackage(url, to: directory, peerName: context.1)
                }
            } catch {
                if manager.currentFolderGeneration == context.2 { manager.report(error) }
                throw error
            }
        }
        fileTransferServer.onMediaImportReady = { [weak self] transferID, url in
            Task { @MainActor in self?.mediaImportCoordinator.finishMediaImport(transferID: transferID, destination: url) }
        }
        fileTransferServer.replayPendingSyncPackages()
        screenMirrorServer.onError = { [weak self] message in
            Task { @MainActor in self?.lastError = message }
        }
        screenMirrorServer.onFeedback = { [weak self] message in self?.sendControl(message) }
        androidMediaDeviceServer.onError = { [weak self] message in
            Task { @MainActor in self?.lastError = message }
        }
    }

    private var blePairingBootstrap: BleCentralManager?
    private var pendingBleAndroidStaticKey: Data?
    private var armLanTofuAfterBleConfirm = false

    func start() {
        guard listener == nil, startupTask == nil else { return }
        connectionWorkEnabled = true
        macUnlockManager.start()
        macUnlockManager.peerConnectionChanged(activeTransportId != nil)
        universalControlManager.peerConnectionChanged(activeTransportId != nil)
        refreshSyncFolderTask()
        refreshMediaImportTask()
        ensureAndroidMicrophoneDriverInstalledIfNeeded()
        startupIssue = nil
        startStartupWatchdog()
        startupTask = Task { [weak self] in
            await self?.startListening()
            self?.startupTask = nil
        }
    }

    private func ensureAndroidMicrophoneDriverInstalledIfNeeded() {
        guard androidMicrophoneEnabled, !androidMicrophoneDriverInstaller.isInstalled else { return }
        androidMicrophoneDriverInstaller.ensureInstalled { [weak self] installed in
            guard let self, !installed, self.androidMicrophoneEnabled else { return }
            self.androidMicrophoneEnabled = false
        }
    }

    func retryStartup() {
        startupTask?.cancel()
        startupTask = nil
        startupWatchdogTask?.cancel()
        startupWatchdogTask = nil
        listener?.cancel()
        listener = nil
        stopLanPeerCheck()
        pendingLanActivation?.cancel()
        pendingLanActivation = nil
        isListening = false
        startupIssue = nil
        start()
    }

    func stop() {
        fileBrowserCoordinator.invalidatePendingRequests()
        connectionWorkEnabled = false
        historyCopyTask?.cancel()
        historyCopyTask = nil
        personalDataStore.callConnectionChanged(false)
        macUnlockManager.peerConnectionChanged(false)
        universalControlManager.peerConnectionChanged(false)
        macUnlockManager.suspendAutoLockMonitoring()
        syncFolderScheduler?.stop()
        syncFolderScheduler = nil
        syncFolderTaskKey = nil
        mediaImportCoordinator.stop()
        startupTask?.cancel()
        startupTask = nil
        startupWatchdogTask?.cancel()
        startupWatchdogTask = nil
        pairingPayloadRefreshTask?.cancel()
        pairingPayloadRefreshTask = nil
        listener?.cancel()
        listener = nil
        stopLanPeerCheck()
        pendingLanActivation?.cancel()
        pendingLanActivation = nil
        enrollmentStore?.setFeatureConnectionAvailable(false)
        isListening = false
        activeConnection?.cancel()
        activeConnection = nil
        clipboardWatcher.stop()
        lanHeartbeatTask?.cancel()
        lanHeartbeatTask = nil
        bleHeartbeatTask?.cancel()
        bleHeartbeatTask = nil
        cancelBleStartupSync()
        lastLanPayloadAt = nil
        lastBlePayloadAt = nil
        bleCentral?.stop()
        bleCentral = nil
        usbTransport?.stop()
        usbTransport = nil
        cloudTransport?.stop()
        cloudTransport = nil
        stopBlePairingBootstrap()
        fileTransferServer.stop()
        fileQueueRetryTask?.cancel()
        fileQueueRetryTask = nil
        fileTransferStore.markOutgoingWaiting()
        screenMirrorServer.stop()
        androidMediaDeviceServer.stop()
        connectionState = .disconnected
        bleConnectionState = .stopped
        usbConnectionState = .stopped
        cloudConnectionState = .stopped
        activeTransportId = nil
        fileBrowserCoordinator.dataConnectionChanged(false)
    }

    func copyHistoryEntry(_ entry: ClipboardHistoryEntry) {
        historyCopyTask?.cancel()
        if entry.isOneTimeCode == true {
            guard clipboardWatcher.copySensitiveText(entry.text) else {
                lastError = String(localized: "Could not copy the one-time code")
                return
            }
            clipboardHistoryStore.promote(entry)
            return
        }
        let changeCount = clipboardWatcher.changeCount
        historyCopyTask = Task { [weak self] in
            guard let self, let content = await self.clipboardHistoryStore.content(for: entry),
                  !Task.isCancelled, self.clipboardWatcher.changeCount == changeCount else { return }
            self.clipboardHistoryStore.promote(entry)
            self.clipboardWatcher.copyToClipboard(content)
        }
    }

    private func startListening() async {
        do {
            startupLogger.notice("Startup security bootstrap dispatched")
            let securityContext = try await Task.detached(priority: .userInitiated) {
                try Self.loadStartupSecurityContext()
            }.value
            try Task.checkCancellation()
            startupLogger.notice("Startup security bootstrap completed")

            let identity = securityContext.identity
            let enrollmentStore = securityContext.enrollmentStore
            fingerprint = securityContext.fingerprint
            self.enrollmentStore = enrollmentStore
            androidPairedAt = securityContext.androidPairedAt
            isPaired = securityContext.isPaired
            awaitingPairingActivation = !isPaired && enrollmentStore.prepared != nil
            blePeerIdentityStore = securityContext.blePeerIdentityStore
            currentClipboardSnapshot = await snapshotStore.load()
            try Task.checkCancellation()
            startupLogger.notice("Starting auxiliary listeners")
            try fileTransferServer.start(
                identity: identity,
                enrollmentStore: enrollmentStore,
                serviceName: MacDeviceIdentity.getOrCreate()
            )
            try screenMirrorServer.start(
                identity: identity,
                enrollmentStore: enrollmentStore,
                serviceName: MacDeviceIdentity.getOrCreate()
            )
            do {
                try androidMediaDeviceServer.start(
                    identity: identity,
                    enrollmentStore: enrollmentStore,
                    serviceName: MacDeviceIdentity.getOrCreate()
                )
            } catch {
                androidMediaDeviceServer.stop()
                lastError = "Android media devices are unavailable: \(error.localizedDescription)"
                startupLogger.error(
                    "Android media listeners failed without blocking startup: \(String(describing: error), privacy: .public)"
                )
            }
            startupLogger.notice("Auxiliary listeners started")

            guard let secIdentity = sec_identity_create(identity) else {
                throw MacIdentityError.noIdentityInImportResult
            }
            let parameters = Self.lanParameters(
                identity: secIdentity,
                enrollmentStore: enrollmentStore,
                applicationProtocol: LanPeerCheck.activationProtocol
            )
            let listener = try NWListener(using: parameters, on: skeinLinkLanPort)
            listener.service = NWListener.Service(name: MacDeviceIdentity.getOrCreate(), type: "_skeinlink._tcp")
            self.listener = listener
            listener.newConnectionHandler = { [weak self] connection in
                Task { await self?.handleIncoming(connection) }
            }
            listener.stateUpdateHandler = { [weak self] state in
                Task { @MainActor in
                    guard let self else { return }
                    switch state {
                    case .ready:
                        guard self.listener === listener else { return }
                        self.finishStartupWatchdog()
                        self.isListening = true
                        self.startupIssue = nil
                        startupLogger.notice("LAN listener is ready")
                        self.startLanPeerCheck(identity: secIdentity, enrollmentStore: enrollmentStore)
                        if !self.isPaired { self.regeneratePairingPayload() }
                    case let .waiting(error):
                        guard self.listener === listener else { return }
                        self.stopLanPeerCheck()
                        self.finishStartupWatchdog()
                        self.isListening = false
                        self.startupIssue = .localNetworkUnavailable
                        startupLogger.error("LAN listener is waiting: \(String(describing: error), privacy: .public)")
                    case let .failed(error):
                        guard self.listener === listener else { return }
                        self.stopLanPeerCheck()
                        self.finishStartupWatchdog()
                        self.isListening = false
                        self.lastError = "\(error)"
                        self.listener = nil
                        self.startupIssue = Self.startupIssue(for: error)
                        startupLogger.error("LAN listener failed: \(String(describing: error), privacy: .public)")
                    case .cancelled:
                        guard self.listener === listener else { return }
                        self.stopLanPeerCheck()
                        self.finishStartupWatchdog()
                        self.isListening = false
                        self.listener = nil
                    default:
                        break
                    }
                }
            }
            startupLogger.notice("Starting LAN listener")
            listener.start(queue: .main)

            clipboardWatcher.onLocalChange = { [weak self] content in
                guard let self else { return }
                self.focusMode.refresh()
                guard !self.focusMode.isActive else { return }
                let generation = self.focusMode.generation
                let changeCount = self.clipboardWatcher.changeCount
                Task { await self.sendLocalChange(content, generation: generation, changeCount: changeCount) }
            }
            clipboardWatcher.start()
            notificationPresenter.requestAuthorization()
            startBleIfEligible()
            startUsbIfEligible()
            startCloudIfEligible()
        } catch is CancellationError {
            startupLogger.notice("Startup cancelled")
        } catch {
            finishStartupWatchdog()
            lastError = "\(error)"
            startupIssue = .failed
            startupLogger.error("Startup failed: \(String(describing: error), privacy: .public)")
        }
    }

    private static func lanParameters(
        identity: sec_identity_t,
        enrollmentStore: EnrollmentStore,
        applicationProtocol: String? = nil
    ) -> NWParameters {
        let tls = NWProtocolTLS.Options()
        let options = tls.securityProtocolOptions
        if let applicationProtocol { sec_protocol_options_add_tls_application_protocol(options, applicationProtocol) }
        sec_protocol_options_set_local_identity(options, identity)
        sec_protocol_options_set_peer_authentication_required(options, true)
        sec_protocol_options_set_verify_block(options, { _, trust, complete in
            guard let fingerprint = Self.peerFingerprint(from: trust) else {
                complete(false)
                return
            }
            complete(enrollmentStore.allows(fingerprint))
        }, DispatchQueue(label: "SkeinLinkMac.mtls.verify"))
        let parameters = NWParameters(tls: tls, tcp: LanTCPPolicy.makeOptions())
        parameters.includePeerToPeer = false
        parameters.serviceClass = .responsiveData
        return parameters
    }

    private func startLanPeerCheck(identity: sec_identity_t, enrollmentStore: EnrollmentStore) {
        guard peerCheckListener == nil else { return }
        let parameters = Self.lanParameters(
            identity: identity,
            enrollmentStore: enrollmentStore,
            applicationProtocol: LanPeerCheck.applicationProtocol
        )
        do {
            let checkListener = try NWListener(using: parameters, on: LanPeerCheck.port)
            let macId = MacDeviceIdentity.getOrCreate()
            checkListener.newConnectionHandler = { [weak self, weak checkListener] connection in
                Task { @MainActor in
                    guard let self, let checkListener, self.peerCheckListener === checkListener,
                          self.peerCheckConnections.count < 4 else {
                        connection.cancel()
                        return
                    }
                    let id = ObjectIdentifier(connection)
                    self.peerCheckConnections[id] = connection
                    defer { self.peerCheckConnections.removeValue(forKey: id) }
                    do {
                        try await LanPeerCheck.handle(
                            connection,
                            macId: macId,
                            enrollmentStore: enrollmentStore,
                            onRevocation: { [weak self] fingerprint, nonce in
                                guard let self, self.peerCheckListener === checkListener else { return false }
                                return await self.revokePairing(fingerprint: fingerprint, nonce: nonce)
                            }
                        ) {
                            fingerprint, command in
                            guard self.peerCheckListener === checkListener else { return .rejected }
                            return try self.handlePairingPreparation(fingerprint: fingerprint, command: command)
                        }
                    } catch {
                        self.pairingLogger.debug("LAN peer check ended before confirmation")
                    }
                }
            }
            checkListener.stateUpdateHandler = { [weak self, weak checkListener] state in
                guard case .failed = state else { return }
                Task { @MainActor in
                    guard let self, let checkListener, self.peerCheckListener === checkListener else { return }
                    self.pairingLogger.error("LAN peer check listener failed")
                    self.stopLanPeerCheck()
                }
            }
            peerCheckListener = checkListener
            checkListener.start(queue: .main)
        } catch {
            pairingLogger.error("LAN peer check listener could not start")
        }
    }

    private func stopLanPeerCheck() {
        peerCheckListener?.cancel()
        peerCheckListener = nil
        peerCheckConnections.values.forEach { $0.cancel() }
        peerCheckConnections.removeAll()
    }

    nonisolated private static func loadStartupSecurityContext() throws -> StartupSecurityContext {
        startupLogger.notice("Loading or creating TLS identity")
        let identity = try MacIdentity.loadOrCreate()
        let fingerprint = try MacIdentity.fingerprint(of: identity)
        startupLogger.notice("TLS identity is ready")

        let enrollmentStore = try EnrollmentStore()
        let isPaired = enrollmentStore.pinnedFingerprint != nil
        startupLogger.notice("Enrollment record loaded; paired=\(isPaired, privacy: .public)")

        let blePeerIdentityStore = try BlePeerIdentityStore()
        if !isPaired, blePeerIdentityStore.pinnedPublicKey != nil {
            try blePeerIdentityStore.clear()
        }
        startupLogger.notice("BLE peer identity loaded")
        return StartupSecurityContext(
            identity: identity,
            fingerprint: fingerprint,
            enrollmentStore: enrollmentStore,
            isPaired: isPaired,
            androidPairedAt: Self.pairingDate(enrollmentStore, blePeerIdentityStore),
            blePeerIdentityStore: blePeerIdentityStore
        )
    }

    nonisolated private static func pairingDate(_ enrollment: EnrollmentStore?, _ ble: BlePeerIdentityStore?) -> Date? {
        [enrollment?.pinCreationDate, ble?.pinCreationDate].compactMap { $0 }.min()
    }

    private func startStartupWatchdog() {
        startupWatchdogTask?.cancel()
        startupWatchdogTask = Task { [weak self] in
            do {
                try await Task.sleep(nanoseconds: startupTimeoutNanoseconds)
            } catch {
                return
            }
            guard let self, !self.isListening, self.startupIssue == nil else { return }
            self.startupIssue = .failed
            startupLogger.error("Startup timed out after 20 seconds")
        }
    }

    private func finishStartupWatchdog() {
        startupWatchdogTask?.cancel()
        startupWatchdogTask = nil
    }

    private static func startupIssue(for error: NWError) -> ServerStartupIssue {
        if case .posix(.EADDRINUSE) = error { return .anotherInstance }
        return .failed
    }

    nonisolated private static func peerFingerprint(from trust: sec_trust_t) -> [UInt8]? {
        let secTrust = sec_trust_copy_ref(trust).takeRetainedValue()
        guard
            let chain = SecTrustCopyCertificateChain(secTrust) as? [SecCertificate],
            let leaf = chain.first
        else { return nil }
        return sha256Fingerprint(derCertificate: SecCertificateCopyData(leaf) as Data)
    }

    func regeneratePairingPayload() {
        pairingPayloadRefreshTask?.cancel()
        pairingPayloadRefreshTask = nil
        guard !isPaired, enrollmentStore?.prepared == nil, let listener, let port = listener.port else { return }
        pendingAndroidFingerprint = nil
        pendingBleAndroidStaticKey = nil
        pendingPreparation = nil
        pairingCode = nil
        pairingSucceeded = false
        let nonce = (0..<pairingNonceSizeBytes).map { _ in UInt8.random(in: 0...255) }
        let expiresAt = Int64(Date().timeIntervalSince1970 * 1000) + maxPairingOfferLifetimeMs / 2
        let host = LocalNetwork.primaryIPv4Address() ?? "0.0.0.0"
        do {
            let bleIdentity = try BleLocalIdentityStore().loadOrCreate()
            let payload = try PairingPayload(
                protocolVersion: currentPairingProtocolVersion,
                macDeviceId: MacDeviceIdentity.getOrCreate(),
                macName: MacDeviceIdentity.machineName,
                macHost: host,
                macPort: Int(port.rawValue),
                macCertFingerprint: HexColon.encode(fingerprint),
                pairingNonce: HexColon.encode(nonce),
                expiresAt: expiresAt,
                macBleStaticKey: HexColon.encode([UInt8](bleIdentity.publicKeyRaw)),
                peerPlatform: "mac"
            )
            pairingPayload = payload
            schedulePairingPayloadRefresh(for: payload)
            lastError = nil
            startBlePairingBootstrapIfNeeded()
        } catch {
            lastError = "\(error)"
        }
    }

    private func schedulePairingPayloadRefresh(for payload: PairingPayload) {
        let expectedExpiresAt = payload.expiresAt
        let nowMillis = Int64(Date().timeIntervalSince1970 * 1_000)
        let delayNanoseconds = pairingPayloadRefreshDelayNanoseconds(
            expiresAt: expectedExpiresAt,
            nowMillis: nowMillis
        )
        pairingPayloadRefreshTask = Task { [weak self] in
            do {
                try await Task.sleep(nanoseconds: delayNanoseconds)
            } catch {
                return
            }
            guard
                let self,
                !self.isPaired,
                self.pairingCode == nil,
                self.pairingPayload?.expiresAt == expectedExpiresAt
            else { return }
            self.pairingLogger.notice("Pairing QR expired; generating a fresh offer")
            self.regeneratePairingPayload()
        }
    }

    func confirmPendingEnrollment() {
        if let pendingPreparation, let enrollmentStore {
            guard let payload = pairingPayload, !payload.isExpired() else {
                regeneratePairingPayload()
                return
            }
            do {
                try enrollmentStore.prepare(pendingPreparation)
                self.pendingPreparation = nil
                pairingPayloadRefreshTask?.cancel()
                pairingPayloadRefreshTask = nil
                pairingPayload = nil
                pairingCode = nil
                awaitingPairingActivation = true
            } catch {
                lastError = "Could not prepare Android enrollment: \(error)"
            }
        } else if let pendingAndroidFingerprint, let enrollmentStore {
            do {
                try enrollmentStore.enroll(pendingAndroidFingerprint)
                finishEnrollment()
            } catch {
                lastError = "Could not save Android identity: \(error)"
            }
        } else if let pendingBleAndroidStaticKey {
            do {
                let peerIdentityStore = try blePeerIdentityStore ?? BlePeerIdentityStore()
                try peerIdentityStore.enrollAfterSasConfirmation(pendingBleAndroidStaticKey)
                blePeerIdentityStore = peerIdentityStore
                armLanTofuAfterBleConfirm = true
                finishEnrollment()
            } catch {
                lastError = "Could not save Android BLE identity: \(error)"
            }
        }
    }

    private func finishEnrollment() {
        pairingPayloadRefreshTask?.cancel()
        pairingPayloadRefreshTask = nil
        androidPairedAt = Self.pairingDate(enrollmentStore, blePeerIdentityStore)
        isPaired = true
        pairingSucceeded = true
        awaitingPairingActivation = false
        pairingPayload = nil
        pairingCode = nil
        pendingAndroidFingerprint = nil
        pendingPreparation = nil
        pendingBleAndroidStaticKey = nil
        lastError = nil
        stopBlePairingBootstrap()
        startBleIfEligible()
        startUsbIfEligible()
        startCloudIfEligible()
    }

    func completePairingSuccess() {
        pairingSucceeded = false
    }

    func refreshNotificationPermission() {
        notificationPresenter.requestAuthorization()
    }

    var canFindPhone: Bool {
        resolveActiveTransportId() != nil
    }

    func toggleFindPhone() {
        guard canFindPhone else {
            lastError = String(localized: "Android search requires an active connection")
            return
        }
        let requestId = UUID().uuidString
        latestFindPhoneRequestId = requestId
        let action = isFindingPhone ? "stop" : "start"
        let message = Message.findPhoneCommand(
            requestId: requestId,
            action: action,
            sessionId: activeFindPhoneSessionId ?? ""
        )
        isFindingPhone = action == "start"
        sendLiveFindPhoneCommand(message, requestId: requestId)
        scheduleFindPhoneUiDeadline(requestId: requestId, action: action)
    }

    var canRemoteScan: Bool { resolveActiveTransportId() != nil && !isRemoteScanPending && !documentScanStore.isActive }

    var canSendLink: Bool { resolveActiveTransportId() != nil }

    @discardableResult
    func sendLink(_ value: String) -> Bool {
        guard let url = Self.validHandoffURL(value) else {
            lastError = String(localized: "Only HTTP and HTTPS links can be sent")
            return false
        }
        guard canSendLink else {
            lastError = String(localized: "Sending a link requires an active connection")
            return false
        }
        sendControl(.linkHandoff(
            requestId: UUID().uuidString,
            url: url.absoluteString,
            createdAt: Int64(Date().timeIntervalSince1970 * 1_000)
        ))
        return true
    }

    static func validHandoffURL(_ value: String) -> URL? {
        let text = value.trimmingCharacters(in: .whitespacesAndNewlines)
        guard text.count <= 4_096,
              let components = URLComponents(string: text),
              ["http", "https"].contains(components.scheme?.lowercased() ?? ""),
              let host = components.host, !host.isEmpty,
              components.user == nil, components.password == nil else { return nil }
        return components.url
    }

    func requestRemoteScan() {
        guard canRemoteScan else {
            lastError = String(localized: "Android scanning requires an active connection")
            return
        }
        remoteScanCoordinator.requestRemoteScan()
    }

    func cancelRemoteScan() { remoteScanCoordinator.cancelRemoteScan() }

    func requestDocumentScan() {
        guard hasActiveLanConnection else {
            documentScanStore.showConnectionRequired()
            return
        }
        guard !isRemoteScanPending, let message = documentScanStore.begin() else { return }
        sendControl(message)
    }

    func cancelDocumentScan() {
        guard let id = documentScanStore.cancel() else { return }
        sendControl(.remoteScanRequest(requestId: id, expiresAt: Int64(Date().timeIntervalSince1970 * 1_000), mode: "cancel_document"))
        fileTransferServer.cancel(transferId: id)
    }

    func dismissRemoteScanCard() {
        remoteScanCard = nil
    }

    func copyRemoteScanValue() {
        guard let card = remoteScanCard else { return }
        if card.kind == "card_pan" {
            if !clipboardWatcher.copySensitiveText(card.value) {
                lastError = String(localized: "Could not copy the card number")
            }
            return
        }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(card.value, forType: .string)
    }

    func openRemoteScanLink() {
        guard
            let card = remoteScanCard,
            card.isWebLink,
            let url = URL(string: card.value)
        else { return }
        NSWorkspace.shared.open(url)
    }

    func insertRemoteScanValue() {
        guard let value = remoteScanCard?.value else { return }
        guard AXIsProcessTrusted() else {
            lastError = String(localized: "Accessibility access is required to insert the scanned value")
            return
        }
        remoteScanCard = nil
        NSApp.hide(nil)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.2) { [weak self] in
            guard UnicodeTextInserter.insert(value) else {
                self?.lastError = String(localized: "Could not insert the scanned value")
                return
            }
        }
    }

    func prepareWiFiShare() { wifiShareCoordinator.prepareWiFiShare() }
    func dismissWiFiShare() { wifiShareCoordinator.dismissWiFiShare() }

    private func sendLiveFindPhoneCommand(_ message: Message, requestId: String) {
        if let preferred = preferredControlLink {
            findPhoneLogger.info("Sending live command over \(preferred.transport, privacy: .public)")
            Task { [weak self] in
                do {
                    try await preferred.link.send(MessageCodec.encode(message))
                    self?.findPhoneLogger.info("Live command accepted by \(preferred.transport, privacy: .public)")
                } catch {
                    guard let self, self.latestFindPhoneRequestId == requestId else { return }
                    self.findPhoneLogger.error(
                        "Live command failed over \(preferred.transport, privacy: .public): \(String(describing: error), privacy: .public)"
                    )
                    self.latestFindPhoneRequestId = nil
                    self.isFindingPhone = false
                    self.lastError = String(localized: "Could not send Android search command")
                }
            }
            return
        }
        guard resolveActiveTransportId() == TransportPriority.ble, let bleCentral else {
            latestFindPhoneRequestId = nil
            isFindingPhone = false
            lastError = String(localized: "Could not send Android search command")
            return
        }
        findPhoneLogger.info("Sending live command over BLE")
        Task { [weak self] in
            do {
                try await bleCentral.sendAwaitingDelivery(MessageCodec.encode(message))
                self?.findPhoneLogger.info("Live command accepted by BLE")
            } catch {
                guard let self, self.latestFindPhoneRequestId == requestId else { return }
                self.findPhoneLogger.error(
                    "Live command failed over BLE: \(String(describing: error), privacy: .public)"
                )
                self.latestFindPhoneRequestId = nil
                self.isFindingPhone = false
                self.lastError = String(localized: "Could not send Android search command")
            }
        }
    }

    private func scheduleFindPhoneUiDeadline(requestId: String, action: String) {
        findPhoneResetTask?.cancel()
        guard action == "start" else {
            findPhoneResetTask = nil
            return
        }
        findPhoneResetTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 65_000_000_000)
            guard !Task.isCancelled, let self else { return }
            guard self.latestFindPhoneRequestId == requestId || self.activeFindPhoneSessionId == requestId else { return }
            self.latestFindPhoneRequestId = nil
            self.activeFindPhoneSessionId = nil
            self.isFindingPhone = false
        }
    }

    func sendFiles(_ urls: [URL]) {
        Task {
            guard isPaired, let peerId = fileQueuePeerId else { return }
            for url in urls {
                guard isPaired, fileQueuePeerId == peerId else { return }
                do {
                    let preparedOffer = try await fileTransferServer.offer(
                        fileURL: url, peerName: androidDeviceName, peerId: peerId
                    )
                    guard isPaired, fileQueuePeerId == peerId else {
                        if case let .fileOffer(id, _, _, _, _, _) = preparedOffer { fileTransferServer.cancel(transferId: id) }
                        return
                    }
                    refreshFileQueue()
                } catch is CancellationError {
                    continue
                } catch {
                    let message = "Could not send \(url.lastPathComponent): \(error.localizedDescription)"
                    lastError = message
                }
            }
        }
    }

    func selectSyncDirectory(_ url: URL) { changeSyncDirectory(url.standardizedFileURL) }

    func disableSyncDirectory() { changeSyncDirectory(nil) }

    private func changeSyncDirectory(_ directory: URL?) {
        syncFolderSelectionTask?.cancel()
        let request = UUID()
        syncFolderSelectionID = request
        let canReuse = !syncFolderSelectionInProgress && fileStorageSettings.syncDirectoryURL?.standardizedFileURL == directory
        syncFolderSelectionTask = Task { [weak self] in
            guard let self else { return }
            let manager = self.syncFolderManager
            do {
                if canReuse, let directory,
                   try await manager.perform({ manager.canReuseDirectory(directory) }) {
                    return
                }
                try Task.checkCancellation()
                guard self.syncFolderSelectionID == request else { return }
                self.syncFolderSelectionInProgress = true
                self.syncFolderScheduler?.stop()
                self.syncFolderScheduler = nil
                self.syncFolderTaskKey = nil
                let pending = manager.pendingTransferId
                let generation = manager.invalidateFolder()
                if let pending { self.fileTransferServer.cancel(transferId: pending) }
                let resetPending = try await manager.perform(generation: generation) {
                    manager.resetForFolderChange(expectedGeneration: generation)
                }
                if let resetPending, resetPending != pending {
                    self.fileTransferServer.cancel(transferId: resetPending)
                }
                try Task.checkCancellation()
                guard self.syncFolderSelectionID == request else { return }
                if let directory { self.fileStorageSettings.selectSyncDirectory(directory) }
                else { self.fileStorageSettings.disableSyncDirectory() }
                self.syncFolderRetryAfter = nil
                self.syncFolderSelectionInProgress = false
                self.fileTransferServer.replayPendingSyncPackages()
                self.refreshSyncFolderTask()
            } catch {
                guard self.syncFolderSelectionID == request else { return }
                self.syncFolderSelectionInProgress = false
                if !(error is CancellationError) { manager.report(error) }
                self.refreshSyncFolderTask()
            }
        }
    }

    func clearFileTransferHistory() {
        fileTransferServer.clearFinishedHistory()
        TransferPreviewCache.shared.clear()
    }

    func pauseFileTransfer(_ transferId: String) {
        fileTransferServer.pause(transferId: transferId)
    }

    func resumeFileTransfer(_ transferId: String) {
        Task {
            await fileTransferServer.resume(transferId: transferId)
            refreshFileQueue()
        }
    }

    func cancelFileTransfer(_ transferId: String) {
        let shouldNotifyPeer = fileTransferStore.items.first(where: { $0.id == transferId }).map {
            $0.direction == .sent && $0.state.isUnfinished
        } ?? false
        guard shouldNotifyPeer else {
            fileTransferServer.cancel(transferId: transferId)
            return
        }
        fileTransferStore.cancel(id: transferId)
        if fileTransferStore.items.first(where: { $0.id == transferId })?.progress == 0 {
            fileTransferServer.cancel(transferId: transferId)
        }
        Task { [weak self] in
            guard let self else { return }
            if let link = self.preferredBulkControlLink {
                do {
                    let frame = MessageCodec.encode(.fileResult(
                        transferId: transferId,
                        success: false,
                        error: "cancelled"
                    ))
                    try await self.awaitDelivery(timeout: 1) { try await link.send(frame) }
                } catch {
                    self.pairingLogger.debug(
                        "Could not notify Android about cancelled transfer: \(String(describing: error), privacy: .public)"
                    )
                }
            }
            self.fileTransferServer.cancel(transferId: transferId)
        }
    }

    func uploadFilesToCurrentBrowserDirectory(_ urls: [URL]) {
        fileBrowserCoordinator.uploadFilesToCurrentBrowserDirectory(urls)
    }

    func rejectPendingEnrollment() {
        if let enrollmentStore, let prepared = enrollmentStore.prepared, !isPaired {
            do {
                try enrollmentStore.abortPreparation(prepared)
                awaitingPairingActivation = false
            } catch {
                lastError = "Could not cancel Android enrollment: \(error)"
                return
            }
        }
        regeneratePairingPayload()
    }

    func forgetAndroid() {
        Task { await forgetAndroid(notifyPeer: true) }
    }

    private func awaitDelivery(
        timeout: TimeInterval = 2,
        _ send: @escaping () async throws -> Void
    ) async throws {
        let outcome = DeliverySlot()
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            Task {
                do {
                    try await send()
                    outcome.finish(continuation, .success(()))
                } catch {
                    outcome.finish(continuation, .failure(error))
                }
            }
            DispatchQueue.main.asyncAfter(deadline: .now() + timeout) {
                outcome.finish(continuation, .failure(UnpairNoticeTimedOut()))
            }
        }
    }

    private func revokePairing(fingerprint: [UInt8], nonce: Data?) async -> Bool {
        guard let enrollmentStore else { return false }
        if enrollmentStore.pinnedFingerprint == nil, enrollmentStore.prepared == nil, !isPaired { return true }
        guard enrollmentStore.authorizesRevocation(fingerprint: fingerprint, nonce: nonce) else { return false }
        await forgetAndroid(notifyPeer: false)
        return enrollmentStore.pinnedFingerprint == nil && enrollmentStore.prepared == nil && !isPaired
    }

    private func forgetAndroid(notifyPeer: Bool) async {
        pairingLogger.notice(
            """
            Unpair requested (notifyPeer=\(notifyPeer, privacy: .public) \
            lan=\(self.activeConnection != nil, privacy: .public) \
            ble=\(self.bleConnectionState == .connected, privacy: .public))
            """
        )
        if notifyPeer { cancelBleStartupSync() }
        if notifyPeer {
            let frame = MessageCodec.encode(.unpair)
            var deliveryError: Error?
            var delivered = false
            if let preferred = preferredControlLink {
                do {
                    try await awaitDelivery { try await preferred.link.send(frame) }
                    delivered = true
                } catch {
                    deliveryError = error
                }
            }
            if !delivered, bleConnectionState == .connected, let bleCentral {
                do {
                    try await awaitDelivery { try await bleCentral.sendAwaitingDelivery(frame) }
                    delivered = true
                } catch {
                    deliveryError = error
                }
            }
            if !delivered, let deliveryError {
                lastError = "Could not notify Android about unpair: \(deliveryError)"
                pairingLogger.error("Unpair notice not delivered: \(String(describing: deliveryError), privacy: .public)")
            } else {
                pairingLogger.notice("Unpair notice delivered=\(delivered, privacy: .public)")
            }
        }

        do {
            try enrollmentStore?.clear()
        } catch {
            lastError = "Could not remove enrollment: \(error)"
            pairingLogger.error("Unpair aborted, keychain refused: \(String(describing: error), privacy: .public)")
            return
        }
        pairingLogger.notice("Enrollment cleared; returning to pairing")

        fileTransferServer.discardPendingOutgoing()
        fileQueueRetryTask?.cancel()
        fileQueueRetryTask = nil
        macRemoteCommandReplayGuard = MacRemoteCommandReplayGuard()
        remoteScanCoordinator.reset()
        documentScanStore.reset()
        androidPairedAt = nil
        isPaired = false
        pairingSucceeded = false
        awaitingPairingActivation = false
        pendingPreparation = nil
        pendingLanActivation?.cancel()
        pendingLanActivation = nil
        pairingCode = nil
        pairingPayload = nil
        pendingAndroidFingerprint = nil
        pendingBleAndroidStaticKey = nil
        pendingCatalogId = nil
        pendingCatalogPageCount = 0
        pendingCatalogPages.removeAll()
        androidDeviceName = "Android Device"
        peerBatteryLevel = nil
        peerBatteryCharging = nil
        androidDoNotDisturbActive = nil
        androidNotificationPolicyAccess = nil
        androidRingerMode = nil
        UserDefaults.standard.removeObject(forKey: "skeinlink.androidDeviceName")
        armLanTofuAfterBleConfirm = false
        bleHeartbeatTask?.cancel()
        bleHeartbeatTask = nil
        cancelBleStartupSync()
        macUnlockManager.suspendAutoLockMonitoring()
        bleCentral?.stop()
        usbTransport?.stop()
        cloudTransport?.stop()
        stopBlePairingBootstrap()
        activeConnection?.cancel()
        activeConnection = nil
        lastLanPayloadAt = nil
        bleCentral = nil
        usbTransport = nil
        cloudTransport = nil
        connectionState = .disconnected
        bleConnectionState = .stopped
        usbConnectionState = .stopped
        cloudConnectionState = .stopped

        do {
            try blePeerIdentityStore?.clear()
        } catch {
            lastError = "Enrollment removed, but BLE identity cleanup failed: \(error)"
        }
        blePeerIdentityStore = nil
        regeneratePairingPayload()
    }

    private func handleIncoming(_ rawConnection: NWConnection) async {
        let conn = AsyncFramedConnection(connection: rawConnection)
        conn.onViabilityChanged = { [weak self, weak conn] viable in
            guard !viable else { return }
            Task { @MainActor in
                guard let self, let conn, self.activeConnection === conn else { return }
                self.pairingLogger.notice("LAN path became non-viable; switching transport")
                conn.cancel()
            }
        }
        var becameActive = false
        do {
            try await conn.start()
            let peerFingerprint = try conn.peerCertificateFingerprint()

            if let prepared = enrollmentStore?.prepared {
                guard conn.negotiatedApplicationProtocol == LanPeerCheck.activationProtocol,
                      prepared.fingerprint == peerFingerprint,
                      try await acceptLanActivation(conn, prepared: prepared) else {
                    conn.cancel()
                    return
                }
            } else if pendingPreparation != nil {
                conn.cancel()
                return
            }

            if enrollmentStore?.pinnedFingerprint == nil, !tryAutoEnrollAfterBleConfirm(peerFingerprint) {
                registerPendingEnrollment(peerFingerprint)
                conn.cancel()
                return
            }
            guard let pinned = enrollmentStore?.pinnedFingerprint, peerFingerprint == pinned else {
                conn.cancel()
                return
            }

            if activeConnection != nil {
                hotspotCoordinator.lanConnectionChanged(connected: false)
            }
            activeConnection?.cancel()
            activeConnection = conn
            lastLanPayloadAt = Date()
            cancelBleStartupSync()
            becameActive = true
            connectionState = .connected
            if !isPaired { finishEnrollment() }
            await resendPendingFileOffers(via: conn)

            do {
                let localIdentity = try BleLocalIdentityStore().loadOrCreate()
                await send(.bleIdentity(staticPublicKey: localIdentity.publicKeyRaw), via: conn)
            } catch {
                lastError = "Could not load BLE identity to send over LAN: \(error)"
            }

            if let snapshot = await snapshotForCurrentClipboard() {
                await send(snapshot.message, via: conn)
            }
            await sendCurrentSettings()
            sendMacMirrorState(macScreenBroadcastSession.state, startedAt: macScreenBroadcastSession.startedAt)

            while let frameData = try await conn.receiveFrame() {
                guard activeConnection === conn else { break }
                lastLanPayloadAt = Date()
                await handleFrame(
                    frameData,
                    replyOn: conn,
                    sourceTransportId: TransportPriority.lan
                )
            }
        } catch {
            if becameActive, isPaired {
                lastError = "\(error)"
            }
        }

        conn.cancel()
        if activeConnection === conn {
            activeConnection = nil
            lastLanPayloadAt = nil
            connectionState = .disconnected
            sendCurrentSnapshotOverBleIfNeeded()
        }
    }

    private func acceptLanActivation(_ connection: AsyncFramedConnection, prepared: PreparedAndroidEnrollment) async throws -> Bool {
        let timeout = DispatchWorkItem { [raw = connection.connection] in raw.cancel() }
        DispatchQueue.global().asyncAfter(deadline: .now() + 5, execute: timeout)
        defer { timeout.cancel() }
        let request = try await LanPeerCheck.receiveActivation(
            on: connection, macId: MacDeviceIdentity.getOrCreate(), preparation: prepared
        )
        guard let profile = try await connection.receiveFrame(maxFrameSize: 1_048_576),
              case .syncSettings = try MessageCodec.decode(profile) else { return false }
        guard let enrollmentStore, enrollmentStore.prepared == prepared else { return false }
        if enrollmentStore.pinnedFingerprint == nil {
            await handleFrame(profile, initialProfile: true)
        }
        let peer = try blePeerIdentityStore ?? BlePeerIdentityStore()
        try peer.verifyOrEnroll(prepared.staticKey)
        guard try enrollmentStore.activate(prepared, revision: request.revision) else { return false }
        pendingLanActivation?.cancel()
        pendingLanActivation = connection
        defer { if pendingLanActivation === connection { pendingLanActivation = nil } }
        try await connection.send(request.ready)
        guard pendingLanActivation === connection, enrollmentStore.prepared == prepared else { return false }
        blePeerIdentityStore = peer
        return true
    }

    private func registerPendingEnrollment(_ androidFingerprint: [UInt8]) {
        guard pendingAndroidFingerprint == nil, let payload = pairingPayload, !payload.isExpired() else { return }
        do {
            let nonce = try HexColon.decode(payload.pairingNonce)
            let transcript = try computeSasTranscript(
                nonce: nonce,
                macIdentityBytes: fingerprint,
                androidIdentityBytes: androidFingerprint
            )
            pendingAndroidFingerprint = androidFingerprint
            pairingCode = deriveShortCode(transcript)
        } catch {
            lastError = "Could not derive pairing code: \(error)"
        }
    }

    private func handlePairingPreparation(
        fingerprint: [UInt8],
        command: LanPeerCheck.PreparationCommand
    ) throws -> LanPeerCheck.PreparationState {
        guard let enrollmentStore, enrollmentStore.pinnedFingerprint == nil, !isPaired else { return .rejected }
        switch command {
        case let .abort(nonce):
            if let prepared = enrollmentStore.prepared, prepared.fingerprint == fingerprint, prepared.nonce == nonce {
                try enrollmentStore.abortPreparation(prepared)
                awaitingPairingActivation = false
                regeneratePairingPayload()
            } else if let pendingPreparation, pendingPreparation.fingerprint == fingerprint,
                      pendingPreparation.nonce == nonce {
                regeneratePairingPayload()
            }
            return .rejected
        case let .prepare(nonce, androidPublicKey, expectedMacPublicKey):
            let macKey = try BleLocalIdentityStore().loadOrCreate().publicKeyRaw
            guard macKey == expectedMacPublicKey else { return .rejected }
            guard let candidate = PreparedAndroidEnrollment(nonce: nonce, fingerprint: fingerprint, staticKey: androidPublicKey)
            else { return .rejected }
            if let prepared = enrollmentStore.prepared { return prepared == candidate ? .prepared : .rejected }
            guard let payload = pairingPayload, !payload.isExpired(),
                  Data(try HexColon.decode(payload.pairingNonce)) == nonce,
                  pendingAndroidFingerprint == nil, pendingBleAndroidStaticKey == nil else { return .rejected }
            if let pendingPreparation { return pendingPreparation == candidate ? .waitingForMac : .rejected }
            let transcript = try computeSasTranscript(
                nonce: Array(nonce), macIdentityBytes: self.fingerprint, androidIdentityBytes: fingerprint
            )
            pendingPreparation = candidate
            stopBlePairingBootstrap()
            pairingCode = deriveShortCode(transcript)
            return .waitingForMac
        }
    }

    private func tryAutoEnrollAfterBleConfirm(_ peerFingerprint: [UInt8]) -> Bool {
        guard armLanTofuAfterBleConfirm, let enrollmentStore else { return false }
        armLanTofuAfterBleConfirm = false
        do {
            try enrollmentStore.enroll(peerFingerprint)
            return true
        } catch {
            lastError = "Could not pin Android identity after BLE-confirmed pairing: \(error)"
            return false
        }
    }

    private func startBlePairingBootstrapIfNeeded() {
        guard !isPaired, blePairingBootstrap == nil else { return }
        do {
            let localIdentity = try BleLocalIdentityStore().loadOrCreate()
            let peerIdentityStore = try blePeerIdentityStore ?? BlePeerIdentityStore()
            blePeerIdentityStore = peerIdentityStore
            let central = BleCentralManager(
                localStaticIdentity: localIdentity,
                peerIdentityStore: peerIdentityStore,
                peerIdentityVerificationPolicy: .deferUntilSasConfirmation
            )
            central.onReady = { [weak self, weak central] in
                guard let remoteKey = central?.remoteStaticPublicKey else { return }
                Task { @MainActor in self?.registerPendingBleEnrollment(remoteKey) }
            }
            central.onError = { [weak self] message in
                Task { @MainActor in self?.handleBleDiagnostic(message) }
            }
            blePairingBootstrap = central
            central.start()
        } catch {
            lastError = "Could not start BLE pairing bootstrap: \(error)"
        }
    }

    private func stopBlePairingBootstrap() {
        blePairingBootstrap?.stop()
        blePairingBootstrap = nil
    }

    private func registerPendingBleEnrollment(_ androidStaticKey: Data) {
        guard
            pendingPreparation == nil,
            enrollmentStore?.prepared == nil,
            pendingAndroidFingerprint == nil,
            pendingBleAndroidStaticKey == nil,
            let payload = pairingPayload,
            !payload.isExpired(),
            let macBleStaticKey = payload.macBleStaticKey
        else { return }
        do {
            let nonce = try HexColon.decode(payload.pairingNonce)
            let macKeyBytes = try HexColon.decode(macBleStaticKey)
            let transcript = try computeSasTranscript(
                nonce: nonce,
                macIdentityBytes: macKeyBytes,
                androidIdentityBytes: [UInt8](androidStaticKey)
            )
            pendingBleAndroidStaticKey = androidStaticKey
            pairingCode = deriveShortCode(transcript)
        } catch {
            lastError = "Could not derive BLE pairing code: \(error)"
        }
    }

    private func handleFrame(
        _ data: Data,
        replyOn connection: PeerLink? = nil,
        sourceTransportId: String? = nil,
        initialProfile: Bool = false
    ) async {
        do {
            let message = try MessageCodec.decode(data)
            if case .wallpaperPreview = message { return }
            focusMode.refresh()
            if fallbackTrafficCanSupersedeLan(
                sourceTransportId,
                lastLanActivity: lastLanPayloadAt,
                now: Date(),
                lanSilenceThreshold: fallbackLanSilenceThreshold
            ),
               activeTransportId == TransportPriority.lan {
                pairingLogger.notice(
                    "Authenticated \(sourceTransportId ?? "fallback", privacy: .public) traffic superseded stale LAN"
                )
                let staleConnection = activeConnection
                activeConnection = nil
                lastLanPayloadAt = nil
                connectionState = .disconnected
                staleConnection?.cancel()
            }
            switch message {
            case let .clipboard(text, timestamp, eventId, _):
                guard focusMode.acceptsRemoteEvent(timestamp: timestamp) else { return }
                guard eventId != lastAppliedRemoteEventId else { return }
                lastAppliedRemoteEventId = eventId
                if let snapshot = ClipboardSnapshot(message: message) {
                    currentClipboardSnapshot = snapshot
                    snapshotStore.save(snapshot)
                }
                clipboardHistoryStore.record(text: text, eventId: eventId, timestamp: timestamp, source: .remote)
                clipboardWatcher.applyRemoteText(text)
            case let .clipboardImage(data, mimeType, timestamp, eventId, _):
                guard focusMode.acceptsRemoteEvent(timestamp: timestamp) else { return }
                guard eventId != lastAppliedRemoteEventId else { return }
                lastAppliedRemoteEventId = eventId
                if let snapshot = ClipboardSnapshot(message: message) {
                    currentClipboardSnapshot = snapshot
                    snapshotStore.save(snapshot)
                }
                clipboardHistoryStore.record(
                    imageData: data,
                    mimeType: mimeType,
                    eventId: eventId,
                    timestamp: timestamp,
                    source: .remote
                )
                clipboardWatcher.applyRemoteImage(data, mimeType: mimeType)
            case .wallpaperPreview:
                break
            case let .notification(
                appId,
                appName,
                title,
                body,
                notificationPostTime,
                notificationId,
                canOpenOnPhone,
                canReply,
                canMarkRead,
                canArchive,
                isDoNotDisturbActive
            ):
                guard focusMode.acceptsRemoteEvent(timestamp: notificationPostTime) else { return }
                notificationMirrorStore.recordSeen(appId: appId, appName: appName)
                guard notificationsEnabled, notificationMirrorStore.isEnabled(appId: appId) else { return }
                guard !(suppressNotificationsDuringAndroidDoNotDisturb && isDoNotDisturbActive) else { return }
                guard !notificationMirrorStore.shouldSuppressMirroredNotification(
                    appId: appId,
                    appName: appName
                ) else { return }
                notificationPresenter.present(
                    appId: appId,
                    appName: appName,
                    title: title,
                    body: body,
                    appIconPng: notificationMirrorStore.showsSourceAppIcon
                        ? notificationMirrorStore.knownApps.first(where: { $0.appId == appId })?.iconPng
                        : nil,
                    notificationId: notificationId,
                    notificationPostTime: notificationPostTime,
                    canOpenOnPhone: canOpenOnPhone,
                    canReply: canReply,
                    canMarkRead: canMarkRead,
                    canArchive: canArchive,
                    playSound: notificationMirrorStore.playsNotificationSound
                )
            case let .oneTimeCode(code, requestId, createdAt, expiresAt):
                guard oneTimeCodeEnabled else { return }
                let now = Int64(Date().timeIntervalSince1970 * 1_000)
                guard oneTimeCodeGate.accept(
                    code: code,
                    requestId: requestId,
                    createdAt: createdAt,
                    expiresAt: expiresAt,
                    now: now
                ) else {
                    Logger(subsystem: "com.skeinlink.mac", category: "OneTimeCode")
                        .info("One-time code live event rejected by freshness or deduplication gate")
                    return
                }
                guard focusMode.acceptsRemoteEvent(timestamp: createdAt), expiresAt > now else { return }
                guard clipboardWatcher.copySensitiveText(code) else {
                    lastError = String(localized: "Could not copy the one-time code")
                    return
                }
                clipboardHistoryStore.record(
                    text: code, eventId: "otp:\(requestId)", timestamp: now,
                    source: .remote, isOneTimeCode: true
                )
                notificationPresenter.presentOneTimeCodeCopied(requestId: requestId, expiresAt: expiresAt)
            case let .musicState(state):
                if state.sessionId.isEmpty {
                    if musicDismissResetTask == nil {
                        musicDismissResetTask = Task { [weak self] in
                            try? await Task.sleep(for: .seconds(15))
                            guard !Task.isCancelled, let self, self.musicState == nil else { return }
                            self.isAndroidMusicWidgetDismissed = false
                            self.musicDismissResetTask = nil
                        }
                    }
                } else {
                    musicDismissResetTask?.cancel()
                    musicDismissResetTask = nil
                }
                musicState = state.sessionId.isEmpty ? nil : state
                musicStateReceivedAt = state.sessionId.isEmpty ? nil : Date()
            case .musicCommand:
                break
            case .phoneModeCommand:
                break
            case .notificationAction:
                break
            case .notificationReply:
                break
            case .notificationQuickAction:
                break
            case let .notificationReplyResult(requestId, accepted, error):
                guard pendingNotificationReplies.removeValue(forKey: requestId) != nil else { break }
                if !accepted {
                    notificationReplyLogger.warning("Android declined a notification reply: \(error, privacy: .public)")
                    reportNotificationReplyFailure()
                }
            case let .notificationQuickActionResult(requestId, accepted, error):
                guard let pending = pendingNotificationQuickActions.removeValue(forKey: requestId) else { break }
                if accepted, let deliveredNotificationId = pending.deliveredNotificationId {
                    notificationPresenter.dismissDeliveredNotification(identifier: deliveredNotificationId)
                } else if !accepted {
                    notificationReplyLogger.warning("Android declined a notification action: \(error, privacy: .public)")
                    lastError = String(localized: "Could not perform notification action")
                }
            case let .notificationAppCatalog(catalogId, deviceName, pageIndex, pageCount, apps):
                await applyCatalogPage(
                    catalogId: catalogId,
                    deviceName: deviceName,
                    pageIndex: pageIndex,
                    pageCount: pageCount,
                    apps: apps
                )
            case let .syncSettings(
                historyLimit,
                clipboardSyncEnabled,
                notificationsEnabled,
                disabledIds,
                updatedAt,
                originDeviceId,
                transportPriority,
                autoHotspotWhenNoLan,
                cloudFallbackEnabled,
                calendarSyncEnabled,
                reminderSyncEnabled,
                calendarSyncIntervalMinutes,
                androidMicrophoneEnabled,
                androidMicrophoneError,
                _, _,
                mediaImportEnabled,
                mediaImportMode,
                mediaImportSince,
                oneTimeCodeEnabled,
                relayAddress,
                relayUpdatedAt
            ):
                applyRemoteSettings(
                    historyLimit: historyLimit,
                    clipboardSyncEnabled: clipboardSyncEnabled,
                    notificationsEnabled: notificationsEnabled,
                    disabledIds: Set(disabledIds),
                    updatedAt: updatedAt,
                    originDeviceId: originDeviceId,
                    transportPriority: transportPriority,
                    autoHotspotWhenNoLan: autoHotspotWhenNoLan,
                    cloudFallbackEnabled: cloudFallbackEnabled,
                    relayAddress: relayAddress,
                    relayUpdatedAt: relayUpdatedAt,
                    calendarSyncEnabled: calendarSyncEnabled,
                    reminderSyncEnabled: reminderSyncEnabled,
                    calendarSyncIntervalMinutes: calendarSyncIntervalMinutes,
                    androidMicrophoneEnabled: androidMicrophoneEnabled,
                    androidMicrophoneError: androidMicrophoneError,
                    mediaImportEnabled: mediaImportEnabled,
                    mediaImportMode: mediaImportMode,
                    mediaImportSince: mediaImportSince,
                    oneTimeCodeEnabled: oneTimeCodeEnabled,
                    initialProfile: initialProfile
                )
            case .calendarSyncSchedule:
                break
            case let .bleIdentity(staticPublicKey):
                if blePeerIdentityStore == nil {
                    blePeerIdentityStore = try BlePeerIdentityStore()
                }
                try blePeerIdentityStore?.verifyOrEnroll(staticPublicKey)
                startCloudIfEligible()
            case let .dataTunnelOpen(service, requestId):
                cloudTransport?.openDataTunnel(service: service, requestId: requestId)
            case let .fileResult(transferId, success, error):
                let manager = syncFolderManager
                let wasSyncFolderTransfer = manager.pendingTransferId == transferId
                let generation = manager.currentFolderGeneration
                Task { [weak self] in
                    do {
                        try await manager.perform(generation: generation) {
                            manager.applyResult(transferId: transferId, success: success, error: error)
                        }
                        guard let self, manager.currentFolderGeneration == generation else { return }
                        if wasSyncFolderTransfer {
                            self.syncFolderRetryAfter = !success && error == "sync_folder_disabled"
                                ? Date().addingTimeInterval(60) : nil
                            self.syncFolderScheduler?.requestCheck()
                        }
                    } catch {
                        if !(error is CancellationError), manager.currentFolderGeneration == generation {
                            manager.report(error)
                        }
                    }
                }
                fileTransferServer.applyResult(transferId: transferId, success: success, error: error)
            case .syncFolderBatch:
                break
            case .storageListResponse, .storageDownloadResult:
                if !mediaImportCoordinator.handle(message) { fileBrowserCoordinator.handle(message) }
            case .storageThumbnailResult, .storageMutationResult, .storageUploadResult:
                fileBrowserCoordinator.handle(message)
            case let .dataPermissionStatus(requestID, files, photos, contacts):
                pendingDataPermissionRequests.removeValue(forKey: requestID)?(
                    AndroidDataPermissions(files: files, photos: photos, contacts: contacts)
                )
            case .storageListRequest, .storageDownloadRequest, .storageThumbnailRequest, .storageMutationRequest,
                 .storageUploadRequest,
                 .dataPermissionStatusRequest, .openAppSettings:
                break
            case let .mirrorFeedback(feedback):
                macScreenBroadcastSession.applyFeedback(feedback)
            case let .mirrorRequest(_, direction):
                if direction == "mac_to_android" {
                    notificationPresenter.presentScreenMirrorRequest(
                        deviceName: androidDeviceName,
                        playSound: notificationMirrorStore.playsNotificationSound
                    )
                    onMacScreenMirrorRequested?()
                }
            case let .mirrorState(direction, state, _, _, _):
                if state == "stop_requested" {
                    if direction == "mac_to_android" {
                        macScreenBroadcastSession.stop()
                    } else if direction == "android_to_mac" {
                        stopScreenMirror()
                    }
                }
            case let .hotspotCredentials(requestId, ssid, passphrase, error):
                hotspotCoordinator.handleCredentials(
                    requestId: requestId,
                    ssid: ssid,
                    passphrase: passphrase,
                    error: error
                )
            case .hotspotStop:
                hotspotCoordinator.handleRemoteStop()
            case let .hotspotStatus(active):
                hotspotCoordinator.handleRemoteStatus(active: active)
            case .hotspotRequest:
                break
            case .calendarSnapshotRequest:
                await sendCalendarSnapshot(replyOn: connection)
            case let .calendarSnapshotPage(id, index, count, _, calendars, events, error):
                if error == nil {
                    do {
                        try await calendarSync.receivePhonePage(
                            id: id, index: index, count: count, calendars: calendars, events: events
                        )
                    } catch {
                        lastError = "Calendar mirror failed: \(error.localizedDescription)"
                        NSLog("Skein Link: calendar mirror failed: %@", error.localizedDescription)
                    }
                }
            case let .calendarMutation(
                requestId, localKey, eventId, calendarId, reminder, deleted,
                title, notes, location, startAt, endAt, allDay, timeZoneId, _
            ):
                await applyCalendarMutation(
                    requestId: requestId, localKey: localKey, eventId: eventId,
                    calendarId: calendarId, reminder: reminder, deleted: deleted,
                    title: title, notes: notes, location: location,
                    startAt: startAt, endAt: endAt, allDay: allDay,
                    timeZoneId: timeZoneId, replyOn: connection
                )
            case .calendarMutationResult:
                break
            case .reminderSnapshotRequest:
                await sendReminderSnapshot(replyOn: connection)
            case .reminderSnapshotPage:
                break
            case let .remoteControl(requestId, action, startX, _, endX, endY, _, text):
                let result: MacRemoteControlResult
                if let cached = macRemoteCommandReplayGuard.cachedResult(for: requestId) {
                    result = cached
                    remoteControlLogger.info(
                        "Duplicate remote command \(action, privacy: .public) ignored"
                    )
                } else {
                    switch MacRemoteCommandTarget(action: action) {
                    case .lock:
                        result = macUnlockManager.requestRemoteLock()
                    case .unlock:
                        result = macUnlockManager.requestRemoteUnlock()
                    case .input:
                        result = macRemoteControlDispatcher.dispatch(
                            action: action,
                            modifierMask: startX,
                            deltaX: endX,
                            deltaY: endY,
                            text: text
                        )
                    }
                    macRemoteCommandReplayGuard.record(result, for: requestId)
                }
                if result.accepted {
                    remoteControlLogger.info(
                        "Remote command \(action, privacy: .public) accepted"
                    )
                } else {
                    remoteControlLogger.error(
                        "Remote command \(action, privacy: .public) rejected: \(result.error ?? "unknown", privacy: .public)"
                    )
                }
                if !requestId.isEmpty {
                    let response = Message.remoteControlResult(
                        requestId: requestId,
                        accepted: result.accepted,
                        error: result.error
                    )
                    if let connection {
                        await send(response, via: connection)
                    } else {
                        sendControl(response)
                    }
                }
            case let .remoteControlResult(requestID, accepted, error):
                if !universalControlManager.applyRemoteControlResult(
                    requestID: requestID,
                    accepted: accepted,
                    error: error
                ) {
                    screenMirrorSession.applyRemoteControlResult(accepted: accepted, error: error)
                }
            case let .contactList(requestID, contacts, error):
                personalDataStore.applyContacts(requestID: requestID, contacts, error: error)
            case let .smsThreads(_, threads, error):
                personalDataStore.applyThreads(threads, error: error)
            case let .smsThread(_, threadID, address, _, messages, error):
                personalDataStore.applyThread(threadID: threadID, address: address, messages: messages, error: error)
            case let .sendSmsResult(requestID, accepted, error):
                personalDataStore.applySendResult(requestID: requestID, accepted: accepted, error: error)
                if accepted {
                    requestSmsThreads()
                    if let thread = personalDataStore.selectedThread { requestSmsThread(thread) }
                }
            case .smsChanged:
                requestSmsThreads()
                if let thread = personalDataStore.selectedThread { requestSmsThread(thread) }
            case let .callState(state, phoneNumber, displayName, startedAt, isDoNotDisturbActive):
                personalDataStore.applyCall(
                    state: state, phoneNumber: phoneNumber,
                    displayName: displayName, startedAt: startedAt,
                    isDoNotDisturbActive: isDoNotDisturbActive
                )
            case let .callActionResult(_, accepted, error):
                if !accepted { personalDataStore.fail(error ?? "Call action was rejected") }
            case let .contactSaveResult(requestID, contactId, accepted, contact, error):
                personalDataStore.applyContactSaveResult(
                    requestID: requestID, contactId: contactId, accepted: accepted,
                    contact: contact, error: error
                )
                if accepted {
                    requestContacts()
                }
            case let .contactDeleteResult(_, contactId, accepted, error):
                personalDataStore.applyContactDelete(
                    contactId: contactId, accepted: accepted, error: error
                )
                if accepted { requestContacts() }
            case let .smsDeleteResult(_, messageId, accepted, error):
                personalDataStore.applySmsDelete(messageId: messageId, accepted: accepted, error: error)
                if accepted {
                    requestSmsThreads()
                    if let thread = personalDataStore.selectedThread { requestSmsThread(thread) }
                }
            case .contactListRequest, .smsThreadsRequest, .smsThreadRequest, .sendSms, .sendMms,
                 .contactSave, .contactDelete, .smsDelete, .placeCall, .callAction:
                break
            case .fileOffer:
                break
            case .unpair:
                await forgetAndroid(notifyPeer: false)
            case let .peerStatus(batteryLevel, _, isCharging, isDoNotDisturbActive,
                                 hasNotificationPolicyAccess, ringerMode, _):
                peerBatteryLevel = batteryLevel.flatMap { (0...100).contains($0) ? $0 : nil }
                peerBatteryCharging = peerBatteryLevel == nil ? nil : isCharging
                androidDoNotDisturbActive = isDoNotDisturbActive
                androidNotificationPolicyAccess = hasNotificationPolicyAccess
                androidRingerMode = ["normal", "vibrate", "silent"].contains(ringerMode ?? "") ? ringerMode : nil
                if let connection {
                    let pong = Message.peerStatus(
                        batteryLevel: currentMacBatteryLevel(),
                        timestamp: Int64(Date().timeIntervalSince1970 * 1_000),
                        isCharging: currentMacBatteryCharging(),
                        peerPlatform: "mac"
                    )
                    await send(pong, via: connection)
                }
            case let .findPhoneState(requestId, sessionId, active, error):
                let acknowledgesLatest = requestId == latestFindPhoneRequestId
                let stopsActiveSession = !active && !sessionId.isEmpty && sessionId == activeFindPhoneSessionId
                guard acknowledgesLatest || stopsActiveSession else { break }
                if acknowledgesLatest { latestFindPhoneRequestId = nil }
                activeFindPhoneSessionId = active ? sessionId : nil
                isFindingPhone = active
                if active {
                    scheduleFindPhoneUiDeadline(requestId: sessionId, action: "start")
                } else {
                    findPhoneResetTask?.cancel()
                    findPhoneResetTask = nil
                }
                if let error, !error.isEmpty {
                    lastError = String(localized: "Android could not change the search signal")
                }
            case .findPhoneCommand:
                break
            case let .remoteScanResult(requestId, kind, format, value, error):
                if documentScanStore.acceptResult(requestId: requestId, kind: kind, format: format, value: value, error: error) {
                    break
                }
                remoteScanCoordinator.acceptResult(
                    requestId: requestId, kind: kind, format: format, value: value, error: error
                )
            case .remoteScanRequest:
                break
            case let .linkHandoff(requestId, value, createdAt):
                let now = Int64(Date().timeIntervalSince1970 * 1_000)
                guard createdAt >= now - 120_000, createdAt <= now + 10_000,
                      let url = Self.validHandoffURL(value),
                      !seenLinkHandoffIds.contains(requestId) else { break }
                if recentLinkHandoffIds.count >= 128 {
                    seenLinkHandoffIds.remove(recentLinkHandoffIds.removeFirst())
                }
                recentLinkHandoffIds.append(requestId)
                seenLinkHandoffIds.insert(requestId)
                NSWorkspace.shared.open(url)
            }
        } catch {
            lastError = "Dropping frame that failed to decode: \(error)"
        }
    }

    private func applyCalendarMutation(
        requestId: String,
        localKey: String,
        eventId: String,
        calendarId: String,
        reminder: Bool,
        deleted: Bool,
        title: String,
        notes: String,
        location: String,
        startAt: Int64,
        endAt: Int64,
        allDay: Bool,
        timeZoneId: String,
        replyOn connection: PeerLink?
    ) async {
        var assignedId = ""
        var failure: String?
        do {
            if reminder {
                assignedId = try await reminderSync.apply(
                    localKey: localKey, reminderId: eventId, listId: calendarId, deleted: deleted,
                    title: title, notes: notes, dueAt: startAt,
                    hasTime: !allDay, timeZoneId: timeZoneId
                )
            } else {
                throw CalendarSyncCoordinator.MutationError.legacyEdit
            }
        } catch {
            failure = error.localizedDescription
            lastError = "Could not apply Android's calendar edit: \(error.localizedDescription)"
        }
        let result = Message.calendarMutationResult(
            requestId: requestId,
            localKey: localKey,
            eventId: assignedId,
            accepted: failure == nil,
            error: failure
        )
        if let connection {
            await send(result, via: connection)
        } else if let preferred = preferredControlLink {
            await send(result, via: preferred.link)
        } else {
            await sendCalendarMessageOverBle(result)
        }
        if failure == nil { await resetCalendarSyncSchedule() }
        calendarSyncLogger.info(
            "calendar mutation key=\(localKey, privacy: .public) deleted=\(deleted) accepted=\(failure == nil)"
        )
    }

    private func startPeriodicCalendarSync() {
        periodicCalendarSyncTask?.cancel()
        guard calendarSync.isEnabled || reminderSync.isEnabled else {
            nextCalendarSyncDate = nil
            Task { @MainActor [weak self] in await self?.sendCurrentCalendarSyncSchedule() }
            return
        }
        periodicCalendarSyncTask = Task { @MainActor [weak self] in
            while !Task.isCancelled {
                guard let self else { return }
                let seconds = Double(self.calendarSyncIntervalMinutes * 60)
                self.nextCalendarSyncDate = Date().addingTimeInterval(seconds)
                await self.sendCurrentCalendarSyncSchedule()
                try? await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
                guard !Task.isCancelled else { return }
                guard self.resolveActiveTransportId() != nil else { continue }
                if self.calendarSync.isEnabled { await self.sendCalendarSnapshot() }
                if self.reminderSync.isEnabled { await self.sendReminderSnapshot() }
            }
        }
    }

    private func resetCalendarSyncSchedule() async {
        startPeriodicCalendarSync()
        await sendCurrentCalendarSyncSchedule()
    }

    private func sendCurrentCalendarSyncSchedule() async {
        let next = nextCalendarSyncDate.map { Int64($0.timeIntervalSince1970 * 1_000) } ?? 0
        calendarSyncLogger.info("publishing next sync deadline \(next)")
        let message = Message.calendarSyncSchedule(nextSyncAt: next)
        if let preferred = preferredControlLink {
            await send(message, via: preferred.link)
        } else {
            sendOverBleIfConnected(message)
        }
    }

    private func sendCalendarSnapshot(replyOn connection: PeerLink? = nil) async {
        let pages = await calendarSync.snapshotPages()
        for page in pages {
            if let connection {
                await send(page, via: connection)
            } else if let preferred = preferredControlLink {
                await send(page, via: preferred.link)
            } else {
                await sendCalendarMessageOverBle(page)
            }
        }
    }

    private func sendReminderSnapshot(replyOn connection: PeerLink? = nil) async {
        let pages = await reminderSync.snapshotPages()
        for page in pages {
            if let connection {
                await send(page, via: connection)
            } else if let preferred = preferredControlLink {
                await send(page, via: preferred.link)
            } else {
                await sendCalendarMessageOverBle(page)
            }
        }
    }

    private func sendCalendarMessageOverBle(_ message: Message) async {
        guard preferredControlLink == nil,
              bleConnectionState == .connected,
              !bleStartupSyncGate.isWaitingForCatalog,
              let bleCentral else { return }
        do {
            try await bleCentral.sendAwaitingDelivery(MessageCodec.encode(message))
        } catch {
            lastError = "Failed to send calendar data over BLE: \(error)"
        }
    }

    private func allowsSendingDuringFocus(_ message: Message) -> Bool {
        switch message {
        case let .clipboard(_, timestamp, _, _), let .clipboardImage(_, _, timestamp, _, _):
            focusMode.refresh()
            return focusMode.allowsClipboardSnapshot && focusMode.acceptsRemoteEvent(timestamp: timestamp)
        default:
            return true
        }
    }

    private func applyFocusMode() {
        clipboardWatcher.setFocusPaused(focusMode.isActive)
        notificationPresenter.setFocus(active: focusMode.isActive, expiresAt: focusMode.expiresAt)
    }

    private func sendLocalChange(_ content: ClipboardContent, generation: UInt64, changeCount: Int) async {
        guard focusMode.acceptsLocalChange(generation: generation),
              clipboardWatcher.changeCount == changeCount else { return }
        let snapshot = ClipboardSnapshot(
            content: content,
            timestamp: Int64(Date().timeIntervalSince1970 * 1000),
            eventId: UUID().uuidString,
            originDeviceId: MacDeviceIdentity.getOrCreate()
        )
        currentClipboardSnapshot = snapshot
        snapshotStore.save(snapshot)
        switch content {
        case let .text(text):
            clipboardHistoryStore.record(text: text, eventId: snapshot.eventId, timestamp: snapshot.timestamp, source: .local)
        case let .image(data, mimeType):
            clipboardHistoryStore.record(
                imageData: data,
                mimeType: mimeType,
                eventId: snapshot.eventId,
                timestamp: snapshot.timestamp,
                source: .local
            )
        }
        guard clipboardSyncEnabled else { return }
        if let preferred = preferredControlLink {
            await send(snapshot.message, via: preferred.link)
        } else {
            sendOverBleIfConnected(snapshot.message)
        }
    }

    private func snapshotForCurrentClipboard() async -> ClipboardSnapshot? {
        focusMode.refresh()
        guard focusMode.allowsClipboardSnapshot, clipboardSyncEnabled else { return nil }
        let generation = focusMode.generation
        guard let content = await clipboardWatcher.currentContent else { return nil }
        focusMode.refresh()
        guard focusMode.acceptsLocalChange(generation: generation), clipboardSyncEnabled else { return nil }
        if let currentClipboardSnapshot, currentClipboardSnapshot.content == content {
            return currentClipboardSnapshot
        }
        let snapshot = ClipboardSnapshot(
            content: content,
            timestamp: Int64(Date().timeIntervalSince1970 * 1000),
            eventId: UUID().uuidString,
            originDeviceId: MacDeviceIdentity.getOrCreate()
        )
        currentClipboardSnapshot = snapshot
        snapshotStore.save(snapshot)
        return snapshot
    }

    private func send(_ message: Message, via conn: PeerLink) async {
        guard allowsSendingDuringFocus(message) else { return }
        do {
            try await conn.send(MessageCodec.encode(message))
        } catch {
            lastError = "Failed to send message: \(error)"
        }
    }

    private func resendPendingFileOffers(via link: PeerLink) async {
        guard isPaired, !sendingFileOffers, let peerId = fileQueuePeerId else { return }
        sendingFileOffers = true
        defer { sendingFileOffers = false }
        for message in fileTransferServer.pendingOfferMessages(peerId: peerId) {
            guard isPaired, fileQueuePeerId == peerId, preferredBulkControlLink != nil else { return }
            guard fileTransferServer.pendingOfferMessages(peerId: peerId).contains(message) else { continue }
            do { try await link.send(MessageCodec.encode(message)) }
            catch { fileTransferServer.failOffer(message, error: error.localizedDescription) }
        }
    }

    private func refreshFileQueue() {
        guard isPaired, preferredBulkControlLink != nil else {
            fileQueueRetryTask?.cancel()
            fileQueueRetryTask = nil
            fileTransferStore.markOutgoingWaiting()
            return
        }
        Task { [weak self] in
            guard let self, let link = self.preferredBulkControlLink else { return }
            await self.resendPendingFileOffers(via: link)
        }
        guard fileQueueRetryTask == nil else { return }
        fileQueueRetryTask = Task { [weak self] in
            while !Task.isCancelled {
                do { try await Task.sleep(nanoseconds: 15_000_000_000) } catch { return }
                guard let self, self.isPaired, let link = self.preferredBulkControlLink else { return }
                if self.fileTransferServer.pendingOfferMessages(peerId: self.fileQueuePeerId).isEmpty {
                    self.fileQueueRetryTask = nil
                    return
                }
                await self.resendPendingFileOffers(via: link)
            }
        }
    }

    func requestScreenMirror() {
        guard let activeConnection = preferredBulkControlLink else {
            lastError = String(localized: "Screen streaming requires an active data connection")
            return
        }
        Task { [weak self] in
            await self?.send(
                .mirrorRequest(requestId: UUID().uuidString, direction: "android_to_mac"),
                via: activeConnection
            )
        }
    }

    func stopMacScreenMirror() {
        macScreenBroadcastSession.stop()
    }

    private func sendMacMirrorState(_ state: MacScreenBroadcastState, startedAt: Date?) {
        let wireState: String
        let error: String?
        switch state {
        case .idle:
            wireState = "idle"
            error = nil
        case .selecting:
            wireState = "selecting"
            error = nil
        case .streaming:
            wireState = "streaming"
            error = nil
        case let .failed(message):
            wireState = "failed"
            error = message
        }
        remoteControlLogger.info(
            "Announcing mac mirror state \(wireState, privacy: .public)"
        )
        sendControl(
            .mirrorState(
                direction: "mac_to_android",
                state: wireState,
                startedAt: startedAt.map { Int64($0.timeIntervalSince1970 * 1_000) } ?? 0,
                deviceName: Host.current().localizedName ?? "Mac",
                error: error
            )
        )
    }

    func requestContacts() {
        let requestID = UUID().uuidString
        personalDataStore.beginLoadingContacts(requestID: requestID)
        sendPersonalData(.contactListRequest(requestId: requestID, query: ""))
    }

    func requestSmsThreads() {
        personalDataStore.beginLoading()
        sendPersonalData(.smsThreadsRequest(requestId: UUID().uuidString))
    }

    func requestSmsThread(_ thread: SmsConversation) {
        personalDataStore.selectedThreadID = thread.id
        personalDataStore.beginLoading()
        sendPersonalData(.smsThreadRequest(
            requestId: UUID().uuidString, threadId: thread.threadId, address: thread.address
        ))
    }

    func sendSms(to address: String) {
        let text = personalDataStore.draft.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !address.isEmpty, !text.isEmpty else { return }
        let requestID = UUID().uuidString
        personalDataStore.beginSending(requestID: requestID, address: address, text: text)
        sendPersonalData(.sendSms(requestId: requestID, address: address, text: text))
    }

    func sendMms(to address: String, fileURL: URL) {
        let text = personalDataStore.draft.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !address.isEmpty else { return }
        do {
            let staged = try fileTransferServer.stage(fileURL: fileURL)
            personalDataStore.beginLoading()
            sendPersonalData(.sendMms(
                requestId: UUID().uuidString,
                address: address,
                text: text,
                downloadToken: staged.token,
                fileName: staged.fileName,
                mimeType: staged.mimeType,
                sizeBytes: staged.sizeBytes,
                serverPort: skeinLinkFileServerPort
            ))
        } catch {
            personalDataStore.fail(error.localizedDescription)
        }
    }

    func saveContact(contactId: String, displayName: String, phones: [ContactPhone]) {
        let requestID = UUID().uuidString
        personalDataStore.beginSavingContact(
            requestID: requestID, contactId: contactId, displayName: displayName, phones: phones
        )
        sendPersonalData(.contactSave(
            requestId: requestID,
            contactId: contactId,
            displayName: displayName,
            phones: phones
        ))
    }

    func deleteContact(_ contactId: String) {
        guard !contactId.isEmpty else { return }
        personalDataStore.beginLoading()
        sendPersonalData(.contactDelete(requestId: UUID().uuidString, contactId: contactId))
    }

    func deleteConversation(_ threadId: String) {
        guard !threadId.isEmpty else { return }
        personalDataStore.beginLoading()
        sendPersonalData(.smsDelete(requestId: UUID().uuidString, messageId: "thread:\(threadId)"))
    }

    func startSmsThread(with address: String) {
        guard !address.isEmpty else { return }
        personalDataStore.beginNewThread(address: address)
        sendPersonalData(.smsThreadRequest(requestId: UUID().uuidString, threadId: "", address: address))
    }

    func placeCall(to number: String) {
        sendPersonalData(.placeCall(requestId: UUID().uuidString, number: number))
    }

    func performCallAction(_ action: String) {
        sendPersonalData(.callAction(requestId: UUID().uuidString, action: action))
    }

    private func sendPersonalData(_ message: Message) {
        if let preferred = preferredControlLink {
            Task { [weak self] in await self?.send(message, via: preferred.link) }
        } else if bleConnectionState == .connected {
            sendOverBleIfConnected(message)
        } else {
            personalDataStore.fail("Device is disconnected")
        }
    }

    func loadFileBrowserRoot() {
        fileBrowserCoordinator.loadFileBrowserRoot()
    }

    func resetFileBrowserToRoot() {
        fileBrowserCoordinator.resetFileBrowserToRoot()
    }

    func openFileBrowserDirectory(_ entry: StorageEntry) {
        fileBrowserCoordinator.openFileBrowserDirectory(entry)
    }

    func openFileBrowserSidebarEntry(_ entry: StorageEntry) {
        fileBrowserCoordinator.openFileBrowserSidebarEntry(entry)
    }

    func openFileBrowserPhotos() {
        fileBrowserCoordinator.openFileBrowserPhotos()
    }

    func refreshFileBrowserPhotos() {
        fileBrowserCoordinator.refreshFileBrowserPhotos()
    }

    func selectFileBrowserMediaKind(_ kind: MediaKind) {
        fileBrowserCoordinator.selectFileBrowserMediaKind(kind)
    }

    func fileBrowserBack() {
        fileBrowserCoordinator.fileBrowserBack()
    }

    func fileBrowserForward() {
        fileBrowserCoordinator.fileBrowserForward()
    }

    func reloadFileBrowser() {
        fileBrowserCoordinator.reloadFileBrowser()
    }

    func loadMoreFileBrowser() {
        fileBrowserCoordinator.loadMoreFileBrowser()
    }

    func recoverFileBrowser() {
        fileBrowserCoordinator.recoverFileBrowser()
    }

    func openFileBrowserBreadcrumb(_ index: Int) {
        fileBrowserCoordinator.openFileBrowserBreadcrumb(index)
    }

    func requestFileBrowserThumbnail(_ entry: StorageEntry) {
        fileBrowserCoordinator.requestFileBrowserThumbnail(entry)
    }

    func copyFileBrowserSelection() {
        fileBrowserCoordinator.copyFileBrowserSelection()
    }

    func pasteFileBrowserSelection() {
        fileBrowserCoordinator.pasteFileBrowserSelection()
    }

    func duplicateFileBrowserSelection() {
        fileBrowserCoordinator.duplicateFileBrowserSelection()
    }

    func deleteFileBrowserSelection() {
        fileBrowserCoordinator.deleteFileBrowserSelection()
    }

    func renameFileBrowserSelection(to name: String) {
        fileBrowserCoordinator.renameFileBrowserSelection(to: name)
    }

    func downloadFileBrowserEntry(_ entry: StorageEntry) {
        fileBrowserCoordinator.downloadFileBrowserEntry(entry)
    }

    func previewFileBrowserEntry(_ entry: StorageEntry) {
        fileBrowserCoordinator.previewFileBrowserEntry(entry)
    }

    func startHotspotSession() {
        hotspotCoordinator.requestHotspot()
    }

    func sendHotspotRequest(requestId: String) {
        sendControl(.hotspotRequest(requestId: requestId))
    }

    func sendHotspotStop(requestId: String) {
        sendControl(.hotspotStop(requestId: requestId))
    }

    func requestAndroidDataPermissions(
        completion: @escaping (AndroidDataPermissions?) -> Void
    ) {
        let requestID = UUID().uuidString
        pendingDataPermissionRequests[requestID] = completion
        sendControl(.dataPermissionStatusRequest(requestId: requestID))
        Task { [weak self] in
            try? await Task.sleep(nanoseconds: 5_000_000_000)
            guard let callback = self?.pendingDataPermissionRequests.removeValue(forKey: requestID) else { return }
            callback(nil)
        }
    }

    func openAndroidAppSettings() {
        sendControl(.openAppSettings)
    }

    private func sendControl(_ message: Message) {
        if let preferred = preferredControlLink {
            Task { [weak self] in await self?.send(message, via: preferred.link) }
        } else {
            sendOverBleIfConnected(message)
        }
    }

    func stopScreenMirror() {
        screenMirrorServer.stopActiveStream()
    }

    func setRemoteControlEnabled(_ enabled: Bool) {
        screenMirrorSession.setRemoteControlEnabled(enabled)
        guard enabled else { return }
        sendRemoteControlGesture(.probe)
    }

    func sendRemoteControlGesture(_ gesture: RemoteControlGesture) {
        guard screenMirrorSession.remoteControlEnabled, let activeConnection = preferredControlLink?.link else {
            if screenMirrorSession.remoteControlEnabled {
                screenMirrorSession.applyRemoteControlResult(accepted: false, error: "device_disconnected")
            }
            return
        }
        let message = Message.remoteControl(
            requestId: UUID().uuidString,
            action: gesture.action.rawValue,
            startX: gesture.startX,
            startY: gesture.startY,
            endX: gesture.endX,
            endY: gesture.endY,
            durationMs: gesture.durationMs,
            text: gesture.text
        )
        Task { [weak self] in
            await self?.send(message, via: activeConnection)
        }
    }

    private func sendUniversalControlGesture(_ gesture: RemoteControlGesture, requestID: String) {
        guard activeTransportId != nil else {
            universalControlManager.peerConnectionChanged(false)
            return
        }
        let message = Message.remoteControl(
            requestId: requestID,
            action: gesture.action.rawValue,
            startX: gesture.startX,
            startY: gesture.startY,
            endX: gesture.endX,
            endY: gesture.endY,
            durationMs: gesture.durationMs,
            text: gesture.text
        )
        universalControlSendQueue.enqueue(message)
        startUniversalControlSendLoopIfNeeded()
    }

    private func startUniversalControlSendLoopIfNeeded() {
        guard universalControlSendTask == nil else { return }
        universalControlSendTask = Task { [weak self] in
            guard let self else { return }
            defer { self.universalControlSendTask = nil }
            while let next = self.universalControlSendQueue.next() {
                guard self.activeTransportId != nil else {
                    self.universalControlSendQueue.clear()
                    return
                }
                if let preferred = self.preferredControlLink {
                    await self.send(next, via: preferred.link)
                } else {
                    self.sendOverBleIfConnected(next)
                }
            }
        }
    }

    private func openNotificationOnPhone(_ notificationId: String) async {
        guard !notificationId.isEmpty else { return }
        let frame = MessageCodec.encode(.notificationAction(notificationId: notificationId))
        var deliveryError: Error?
        if let preferred = preferredControlLink {
            do {
                try await preferred.link.send(frame)
                return
            } catch {
                deliveryError = error
            }
        }
        if bleConnectionState == .connected, let bleCentral {
            do {
                try await bleCentral.sendAwaitingDelivery(frame)
                return
            } catch {
                deliveryError = error
            }
        }
        lastError = deliveryError.map { "Could not open notification on Android: \($0)" }
            ?? "Could not open notification on Android: device is disconnected"
    }

    func controlAndroidMusic(_ action: String, positionMs: Int64? = nil, volumeLevel: Int? = nil) {
        guard activeTransportId != nil, let state = musicState else { return }
        let allowed: Bool
        switch action {
        case "play", "pause": allowed = state.canPlayPause
        case "previous": allowed = state.canSkipPrevious
        case "next": allowed = state.canSkipNext
        case "like": allowed = state.canLike
        case "dislike": allowed = state.canDislike
        case "seek": allowed = state.canSeekTo && state.durationMs > 0 &&
            positionMs.map { $0 >= 0 && $0 <= state.durationMs } == true
        case "volume": allowed = state.canSetVolume && state.volumeMax > state.volumeMin && volumeLevel.map {
            $0 >= state.volumeMin && $0 <= state.volumeMax
        } == true
        default: return
        }
        guard allowed else { return }
        let command = Message.musicCommand(
            sessionId: state.sessionId,
            requestId: UUID().uuidString,
            createdAt: Int64(Date().timeIntervalSince1970 * 1_000),
            action: action,
            positionMs: positionMs,
            volumeLevel: volumeLevel
        )
        let frame = MessageCodec.encode(command)
        Task { [weak self] in
            guard let self else { return }
            var deliveryError: Error?
            if let preferred = self.preferredControlLink {
                do {
                    try await preferred.link.send(frame)
                    return
                } catch {
                    deliveryError = error
                }
            }
            if self.bleConnectionState == .connected, let bleCentral = self.bleCentral {
                do {
                    try await bleCentral.sendAwaitingDelivery(frame)
                    return
                } catch {
                    deliveryError = error
                }
            }
            self.lastError = deliveryError.map { "\(String(localized: "Could not control Android music")): \($0)" }
                ?? String(localized: "Could not control Android music")
        }
    }

    func setAndroidPhoneMode(_ mode: String, value: String) {
        guard activeTransportId != nil else { return }
        guard (mode == "dnd" && ["on", "off"].contains(value) && androidNotificationPolicyAccess == true)
            || (mode == "ringer" && ["normal", "vibrate", "silent"].contains(value)) else { return }
        let frame = MessageCodec.encode(.phoneModeCommand(
            requestId: UUID().uuidString,
            createdAt: Int64(Date().timeIntervalSince1970 * 1_000),
            mode: mode, value: value
        ))
        Task { [weak self] in
            guard let self else { return }
            var deliveryError: Error?
            if let preferred = self.preferredControlLink {
                do {
                    try await preferred.link.send(frame)
                    return
                } catch { deliveryError = error }
            }
            if self.bleConnectionState == .connected, let bleCentral = self.bleCentral {
                do {
                    try await bleCentral.sendAwaitingDelivery(frame)
                    return
                } catch { deliveryError = error }
            }
            self.lastError = deliveryError.map { "Could not change Android mode: \($0)" }
                ?? "Could not change Android mode: device is disconnected"
        }
    }

    private func replyToNotification(_ notificationId: String, text: String) async {
        guard !notificationId.isEmpty,
              !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              text.utf16.count <= 4_096 else { return }
        let now = Date()
        pendingNotificationReplies = pendingNotificationReplies.filter { $0.value > now }
        if pendingNotificationReplies.count >= 64 {
            pendingNotificationReplies.removeValue(forKey: pendingNotificationReplies.min(by: { $0.value < $1.value })!.key)
        }
        let requestId = UUID().uuidString
        pendingNotificationReplies[requestId] = now.addingTimeInterval(180)
        Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: 30_000_000_000)
            guard let self, self.pendingNotificationReplies.removeValue(forKey: requestId) != nil else { return }
            self.notificationReplyLogger.warning("Android did not confirm a notification reply in time")
            self.lastError = String(localized: "Reply not confirmed")
            self.notificationPresenter.presentReplyUnconfirmed()
        }
        let frame = MessageCodec.encode(.notificationReply(
            notificationId: notificationId,
            requestId: requestId,
            createdAt: Int64(now.timeIntervalSince1970 * 1_000),
            text: text
        ))
        var deliveryError: Error?
        if let preferred = preferredControlLink {
            do {
                try await preferred.link.send(frame)
                return
            } catch {
                deliveryError = error
            }
        }
        if bleConnectionState == .connected, let bleCentral {
            do {
                try await bleCentral.sendAwaitingDelivery(frame)
                return
            } catch {
                deliveryError = error
            }
        }
        guard pendingNotificationReplies.removeValue(forKey: requestId) != nil else { return }
        notificationReplyLogger.warning("Could not send live notification reply: \(String(describing: deliveryError), privacy: .public)")
        reportNotificationReplyFailure()
    }

    private func performNotificationQuickAction(
        _ notificationId: String,
        postTime: Int64,
        action: String,
        deliveredNotificationId: String
    ) async {
        guard !notificationId.isEmpty,
              postTime > 0,
              ["mark_read", "archive", "close"].contains(action)
        else { return }
        let now = Date()
        pendingNotificationQuickActions = pendingNotificationQuickActions.filter { $0.value.expiresAt > now }
        let requestId = UUID().uuidString
        pendingNotificationQuickActions[requestId] = PendingNotificationQuickAction(
            expiresAt: now.addingTimeInterval(180),
            deliveredNotificationId: action == "close" ? deliveredNotificationId : nil
        )
        Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: 30_000_000_000)
            guard let self, self.pendingNotificationQuickActions.removeValue(forKey: requestId) != nil else { return }
            self.lastError = String(localized: "Notification action not confirmed")
        }
        let frame = MessageCodec.encode(.notificationQuickAction(
            notificationId: notificationId,
            requestId: requestId,
            createdAt: Int64(now.timeIntervalSince1970 * 1_000),
            sourcePostTime: postTime,
            action: action
        ))
        if let preferred = preferredControlLink {
            do {
                try await preferred.link.send(frame)
                return
            } catch {
                notificationReplyLogger.warning("Primary notification action send failed: \(error.localizedDescription, privacy: .public)")
            }
        }
        if bleConnectionState == .connected, let bleCentral {
            do {
                try await bleCentral.sendAwaitingDelivery(frame)
                return
            } catch {
                notificationReplyLogger.warning("BLE notification action send failed: \(error.localizedDescription, privacy: .public)")
            }
        }
        pendingNotificationQuickActions.removeValue(forKey: requestId)
        lastError = String(localized: "Could not send notification action")
    }

    private func reportNotificationReplyFailure() {
        lastError = String(localized: "Could not send reply")
        notificationPresenter.presentReplyFailure()
    }

    func requestConnectionWake() {
        usbTransport?.requestReconnect()
        cloudTransport?.requestReconnect()
    }

    private func startCloudIfEligible() {
        guard transportPriorityStore.cloudFallbackEnabled, isPaired, cloudTransport == nil,
              let endpoint = CloudRelayConfiguration.endpoint(transportPriorityStore.relayAddress),
              let remoteStatic = blePeerIdentityStore?.pinnedPublicKey else { return }
        do {
            let transport = try CloudTransport(
                endpoint: endpoint,
                pairId: MacDeviceIdentity.getOrCreate(),
                localStatic: try BleLocalIdentityStore().loadOrCreate(),
                expectedRemoteStaticPublicKey: remoteStatic
            )
            transport.onStateChange = { [weak self, weak transport] state in
                Task { @MainActor in
                    guard let self, self.cloudTransport === transport else { return }
                    self.cloudConnectionState = state
                    self.refreshActiveTransport()
                }
            }
            transport.onPayload = { [weak self, weak transport] payload in
                Task { @MainActor in
                    guard let self, let transport, self.cloudTransport === transport else { return }
                    await self.handleFrame(
                        payload,
                        replyOn: transport,
                        sourceTransportId: TransportPriority.cloud
                    )
                }
            }
            cloudTransport = transport
            transport.start()
        } catch {
            lastError = "Could not start cloud transport: \(error)"
        }
    }

    private func startUsbIfEligible() {
        guard isPaired else { return }
        do {
            if usbTransport == nil {
                let transport = UsbTransport(localStatic: try BleLocalIdentityStore().loadOrCreate())
                transport.onStateChange = { [weak self] state in
                    Task { @MainActor in
                        guard let self else { return }
                        self.usbConnectionState = state
                        self.refreshActiveTransport()
                        guard state == .connected, let link = self.usbTransport else { return }
                        if let snapshot = await self.snapshotForCurrentClipboard(), self.clipboardSyncEnabled {
                            await self.send(snapshot.message, via: link)
                        }
                        await self.sendCurrentSettings()
                    }
                }
                transport.onPayload = { [weak self] payload in
                    Task { @MainActor in
                        guard let self else { return }
                        await self.handleFrame(
                            payload,
                            replyOn: self.usbTransport,
                            sourceTransportId: TransportPriority.usb
                        )
                    }
                }
                transport.onError = { [weak self] message in
                    Task { @MainActor in self?.lastError = message }
                }
                usbTransport = transport
            }
            refreshCableExpectation()
            usbTransport?.start()
        } catch {
            lastError = "Could not start the USB transport: \(error)"
        }
    }

    private var preferredControlLink: (link: PeerLink, transport: String)? {
        switch resolveActiveTransportId() {
        case TransportPriority.lan:
            return activeConnection.map { ($0, TransportPriority.lan) }
        case TransportPriority.usb:
            return usbTransport.map { ($0, TransportPriority.usb) }
        case TransportPriority.cloud:
            return cloudTransport.map { ($0, TransportPriority.cloud) }
        default:
            return nil
        }
    }

    private var preferredBulkControlLink: PeerLink? {
        switch selectedBulkTransportId(order: transportPriorityStore.order, connected: connectedTransportIds()) {
        case TransportPriority.lan:
            return activeConnection
        case TransportPriority.usb:
            return usbTransport
        case TransportPriority.cloud:
            return cloudTransport
        default:
            return nil
        }
    }

    private func refreshCableExpectation() {
        refreshActiveTransport()
    }

    private func connectedTransportIds() -> Set<String> {
        var connected = Set<String>()
        if activeConnection != nil { connected.insert(TransportPriority.lan) }
        if usbConnectionState == .connected, usbTransport != nil { connected.insert(TransportPriority.usb) }
        if bleConnectionState == .connected { connected.insert(TransportPriority.ble) }
        if cloudConnectionState == .connected, cloudTransport != nil, transportPriorityStore.cloudFallbackEnabled {
            connected.insert(TransportPriority.cloud)
        }
        return connected
    }

    private func resolveActiveTransportId() -> String? {
        selectedTransportId(order: transportPriorityStore.order, connected: connectedTransportIds())
    }

    private func refreshFileBrowserSession() {
        fileBrowserCoordinator.dataConnectionChanged(preferredBulkControlLink != nil)
    }

    private func refreshActiveTransport() {
        let selected = resolveActiveTransportId()
        let hasBulkConnection = preferredBulkControlLink != nil
        enrollmentStore?.setFeatureConnectionAvailable(hasBulkConnection)
        if !hasBulkConnection, activeTransportId != nil {
            fileTransferServer.interruptActiveTransfers()
            screenMirrorServer.stopActiveStream()
            androidMediaDeviceServer.stopActiveStreams()
            if macScreenBroadcastSession.state != .idle { stopMacScreenMirror() }
        }
        refreshFileBrowserSession()
        refreshFileQueue()
        let previous = activeTransportId
        if activeTransportId != selected { activeTransportId = selected }
        usbTransport?.expectsTraffic = selected == TransportPriority.usb
        if selected != previous, selected != TransportPriority.lan,
           let link = preferredBulkControlLink {
            Task { [weak self] in await self?.resendPendingFileOffers(via: link) }
        }
        if selected == TransportPriority.cloud, previous != TransportPriority.cloud,
           let cloudTransport {
            Task { [weak self] in
                guard let self else { return }
                if let snapshot = await self.snapshotForCurrentClipboard(), self.clipboardSyncEnabled {
                    await self.send(snapshot.message, via: cloudTransport)
                }
                await self.sendCurrentSettings()
                self.sendMacMirrorState(
                    self.macScreenBroadcastSession.state,
                    startedAt: self.macScreenBroadcastSession.startedAt
                )
            }
        }
        if shouldRevalidateBleSidecar(
            previousTransportId: previous,
            selectedTransportId: selected,
            lastActivity: lastBlePayloadAt,
            now: Date(),
            silenceThreshold: bleSidecarRevalidationThreshold
        ) {
            lastBlePayloadAt = nil
            bleCentral?.requestReconnect("BLE became active after being silent; reconnecting")
        }
        refreshSyncFolderTask()
        refreshMediaImportTask()
    }

    private func tickMediaImport() { mediaImportCoordinator.tickMediaImport() }
    private func resetMediaImportWork() { mediaImportCoordinator.resetMediaImportWork() }
    private func refreshMediaImportTask() { mediaImportCoordinator.refreshMediaImportTask() }

    private func refreshSyncFolderTask() {
        guard connectionWorkEnabled, !syncFolderSelectionInProgress, let directory = fileStorageSettings.syncDirectoryURL,
              let link = preferredBulkControlLink else {
            syncFolderScheduler?.stop()
            syncFolderScheduler = nil
            syncFolderTaskKey = nil
            return
        }
        let key = "\(directory.standardizedFileURL.path)|\(ObjectIdentifier(link))"
        guard syncFolderScheduler == nil || syncFolderTaskKey != key else { return }
        syncFolderScheduler?.stop()
        syncFolderTaskKey = key
        let scheduler = SyncFolderScheduler(directory: directory) { [weak self] in
            guard let self else { return .unchanged }
            return await self.synchronizeFolderOnce(directory)
        }
        syncFolderScheduler = scheduler
        scheduler.start()
    }

    private func synchronizeFolderOnce(_ directory: URL) async -> SyncFolderCheckResult {
        guard !syncFolderManager.hasPendingOutgoing else { return .awaitingTransfer }
        if let retry = syncFolderRetryAfter, retry > Date() {
            return .retry(after: retry.timeIntervalSinceNow)
        }
        guard let link = preferredBulkControlLink else { return .failed }
        do {
            let manager = syncFolderManager
            let origin = MacDeviceIdentity.getOrCreate()
            let generation = manager.currentFolderGeneration
            guard let prepared = try await manager.perform(generation: generation, {
                try manager.preparePackage(directory: directory, originDeviceId: origin, expectedGeneration: generation)
            }) else { return .unchanged }
            defer { manager.discardPreparedPackage(prepared.url) }
            try Task.checkCancellation()
            var offer: Message?
            do {
                let message = try await fileTransferServer.offer(
                    fileURL: prepared.url,
                    peerName: androidDeviceName,
                    mimeTypeOverride: skeinLinkSyncPackageMIME,
                    recordsHistory: false
                )
                offer = message
                try Task.checkCancellation()
                guard case let .fileOffer(transferId, _, _, _, _, _) = message else {
                    throw SyncFolderError.invalidPackage
                }
                try await manager.perform(generation: generation) {
                    try manager.recordOutgoing(transferId: transferId, manifest: prepared.manifest)
                }
                try Task.checkCancellation()
                guard manager.currentFolderGeneration == generation else { throw CancellationError() }
                try await link.send(MessageCodec.encode(message))
                return .awaitingTransfer
            } catch {
                if Task.isCancelled {
                    if case let .fileOffer(id, _, _, _, _, _)? = offer,
                       syncFolderManager.pendingTransferId != id {
                        fileTransferServer.cancel(transferId: id)
                    }
                    return .awaitingTransfer
                }
                if syncFolderManager.hasPendingOutgoing {
                    syncFolderManager.report(error)
                } else if let offer {
                    fileTransferServer.failOffer(offer, error: error.localizedDescription)
                }
                throw error
            }
        } catch is CancellationError {
            return .unchanged
        } catch {
            syncFolderManager.report(error)
            return .failed
        }
    }

    private func startBleIfEligible() {
        guard isPaired else { return }
        do {
            if bleCentral == nil {
                let localIdentity = try BleLocalIdentityStore().loadOrCreate()
                let peerIdentityStore = try BlePeerIdentityStore()
                let central = BleCentralManager(
                    localStaticIdentity: localIdentity,
                    peerIdentityStore: peerIdentityStore,
                    discoveryService: enrollmentStore?.prepared.map { BleGattProfile.discovery(for: $0.nonce) } ?? BleGattProfile.service
                )
                central.onStateChange = { [weak self] state in
                    Task { @MainActor in
                        self?.bleConnectionState = state
                        self?.refreshActiveTransport()
                        if state != .connected {
                            self?.lastBlePayloadAt = nil
                            self?.cancelBleStartupSync()
                        }
                    }
                }
                central.onActivity = { [weak self] in
                    Task { @MainActor in self?.lastBlePayloadAt = Date() }
                }
                central.onPayload = { [weak self] payload in
                    Task { @MainActor in
                        self?.lastBlePayloadAt = Date()
                        await self?.handleFrame(payload, sourceTransportId: TransportPriority.ble)
                    }
                }
                central.onReady = { [weak self] in
                    Task { @MainActor in
                        self?.lastBlePayloadAt = Date()
                        self?.lastError = nil
                        await self?.beginBleStartupSync()
                    }
                }
                macUnlockManager.expediteRSSIRead = { [weak central] delay in
                    central?.expediteRSSIRead(after: delay)
                }
                central.onAuthenticatedConnectionChange = { [weak self] connected in
                    Task { @MainActor in
                        self?.macUnlockManager.authenticatedBleConnectionChanged(connected)
                    }
                }
                central.onRSSI = { [weak self] rssi in
                    let sampledAt = ProcessInfo.processInfo.systemUptime
                    Task { @MainActor in self?.macUnlockManager.bleRSSIChanged(rssi, sampledAt: sampledAt) }
                }
                central.onError = { [weak self] message in
                    Task { @MainActor in self?.handleBleDiagnostic(message) }
                }
                blePeerIdentityStore = peerIdentityStore
                bleCentral = central
            }
            bleCentral?.start()
            startBleHeartbeatIfNeeded()
        } catch {
            bleConnectionState = .unavailable
            lastError = "Could not start BLE: \(error)"
        }
    }

    private func beginBleStartupSync() async {
        bleStartupSyncFallbackTask?.cancel()
        bleStartupSyncFallbackTask = nil
        let lanOwnsStartup = bleStartupSyncGate.begin(hasActiveLanConnection: activeConnection != nil)
        if lanOwnsStartup {
            return
        }
        scheduleBleStartupCatalogFallback()
    }

    private func scheduleBleStartupCatalogFallback() {
        guard bleStartupSyncGate.isWaitingForCatalog else { return }
        bleStartupSyncFallbackTask?.cancel()
        bleStartupSyncFallbackTask = Task { [weak self] in
            do {
                try await Task.sleep(nanoseconds: bleStartupCatalogFallbackNanoseconds)
            } catch {
                return
            }
            await self?.completeBleStartupSyncAfterFallback()
        }
    }

    private func completeBleStartupSyncAfterCatalog() async {
        guard bleStartupSyncGate.catalogCompleted() else { return }
        await flushBleStartupState()
    }

    private func completeBleStartupSyncAfterFallback() async {
        guard bleStartupSyncGate.fallbackExpired() else { return }
        await flushBleStartupState()
    }

    private func flushBleStartupState() async {
        bleStartupSyncFallbackTask?.cancel()
        bleStartupSyncFallbackTask = nil
        sendCurrentSnapshotOverBleIfNeeded()
        await sendCurrentSettings()
    }

    private func cancelBleStartupSync() {
        bleStartupSyncFallbackTask?.cancel()
        bleStartupSyncFallbackTask = nil
        bleStartupSyncGate.reset()
    }

    private func refreshLanHeartbeat() {
        lanHeartbeatTask?.cancel()
        lanHeartbeatTask = nil
        guard connectionWorkEnabled, let connection = activeConnection else { return }
        lanHeartbeatTask = Task { [weak self] in
            while !Task.isCancelled {
                do {
                    try await Task.sleep(nanoseconds: lanHeartbeatIntervalNanoseconds)
                } catch {
                    return
                }
                guard let self else { return }
                guard self.activeConnection === connection else { return }
                let heartbeat = Message.peerStatus(
                    batteryLevel: self.currentMacBatteryLevel(),
                    timestamp: Int64(Date().timeIntervalSince1970 * 1_000),
                    isCharging: self.currentMacBatteryCharging(),
                    peerPlatform: "mac"
                )
                do {
                    try await connection.send(MessageCodec.encode(heartbeat))
                } catch {
                    self.pairingLogger.debug(
                        "LAN heartbeat failed: \(String(describing: error), privacy: .public)"
                    )
                }
            }
        }
    }

    private func startBleHeartbeatIfNeeded() {
        guard bleHeartbeatTask == nil else { return }
        bleHeartbeatTask = Task { [weak self] in
            while !Task.isCancelled {
                do {
                    try await Task.sleep(nanoseconds: bleHeartbeatIntervalNanoseconds)
                } catch {
                    return
                }
                guard let self else { return }
                guard self.bleConnectionState == .connected else { continue }
                guard self.resolveActiveTransportId() == TransportPriority.ble else { continue }
                guard !self.bleStartupSyncGate.isWaitingForCatalog else { continue }
                let now = Date()
                if self.preferredControlLink == nil,
                   let lastBlePayloadAt = self.lastBlePayloadAt,
                   now.timeIntervalSince(lastBlePayloadAt) >= blePeerSilenceTimeout {
                    self.lastBlePayloadAt = nil
                    self.bleCentral?.requestReconnect("BLE peer stopped sending heartbeats; reconnecting")
                    continue
                }
                do {
                    let heartbeat = Message.peerStatus(
                        batteryLevel: self.currentMacBatteryLevel(),
                        timestamp: Int64(Date().timeIntervalSince1970 * 1_000),
                        isCharging: self.currentMacBatteryCharging(),
                        peerPlatform: "mac"
                    )
                    try self.bleCentral?.sendHeartbeat(MessageCodec.encode(heartbeat))
                } catch {
                    self.lastError = "Could not send BLE heartbeat: \(error)"
                }
            }
        }
    }

    private func handleBleDiagnostic(_ message: String) {
        let isExpectedRecovery =
            message.contains("Android did not expose the SkeinLink BLE service")
                || message.contains("Android BLE service changed; reconnecting")
        if isExpectedRecovery {
            if lastError == message { lastError = nil }
            return
        }
        lastError = message
    }

    private func currentMacBatteryLevel() -> Int? {
        let info = IOPSCopyPowerSourcesInfo().takeRetainedValue()
        let sources = IOPSCopyPowerSourcesList(info).takeRetainedValue() as [CFTypeRef]
        for source in sources {
            guard
                let description = IOPSGetPowerSourceDescription(info, source)?.takeUnretainedValue()
                    as? [String: Any],
                let capacity = description[kIOPSCurrentCapacityKey] as? Int,
                (0...100).contains(capacity)
            else { continue }
            return capacity
        }
        return nil
    }

    private func currentMacBatteryCharging() -> Bool? {
        let info = IOPSCopyPowerSourcesInfo().takeRetainedValue()
        let sources = IOPSCopyPowerSourcesList(info).takeRetainedValue() as [CFTypeRef]
        for source in sources {
            guard let description = IOPSGetPowerSourceDescription(info, source)?.takeUnretainedValue()
                as? [String: Any],
                let powerSource = description[kIOPSPowerSourceStateKey] as? String else { continue }
            return powerSource == (kIOPSACPowerValue as String)
        }
        return nil
    }

    private func sendOverBleIfConnected(_ message: Message) {
        guard allowsSendingDuringFocus(message) else { return }
        guard preferredControlLink == nil,
              bleConnectionState == .connected,
              !bleStartupSyncGate.isWaitingForCatalog else { return }
        do {
            try bleCentral?.send(MessageCodec.encode(message))
        } catch {
            lastError = "Failed to send message over BLE: \(error)"
        }
    }

    private func sendCurrentSnapshotOverBleIfNeeded() {
        Task { [weak self] in
            guard let self, let snapshot = await self.snapshotForCurrentClipboard() else { return }
            self.sendOverBleIfConnected(snapshot.message)
        }
    }

    private var currentSettingsSnapshot: PeerSettingsSnapshot {
        PeerSettingsSnapshot(
            historyLimit: clipboardHistoryStore.limit,
            clipboardSyncEnabled: clipboardSyncEnabled,
            notificationsEnabled: notificationsEnabled,
            disabledNotificationAppIds: notificationMirrorStore.disabledAppIds,
            transportPriority: transportPriorityStore.order,
            autoHotspotWhenNoLan: transportPriorityStore.autoHotspotWhenNoLan,
            cloudFallbackEnabled: transportPriorityStore.cloudFallbackEnabled,
            calendarSyncEnabled: calendarSync.isEnabled,
            reminderSyncEnabled: reminderSync.isEnabled,
            calendarSyncIntervalMinutes: calendarSyncIntervalMinutes,
            androidMicrophoneEnabled: androidMicrophoneEnabled,
            mediaImportEnabled: mediaImportSettings.enabled,
            mediaImportMode: mediaImportSettings.mode.rawValue,
            mediaImportSince: mediaImportSettings.sinceMillis,
            oneTimeCodeEnabled: oneTimeCodeEnabled
        )
    }

    private func settingsDidChange() {
        guard !applyingRemoteSettings else { return }
        Task { await sendCurrentSettings() }
    }

    private func transportSettingsDidChange() {
        let shouldPublish = !applyingRemoteSettings
        refreshActiveTransport()
        if shouldPublish {
            Task { [weak self] in
                guard let self else { return }
                await self.sendCurrentSettings()
                self.reconcileCloudTransport()
            }
        }
    }

    private func reconcileCloudTransport() {
        let endpoint = transportPriorityStore.cloudFallbackEnabled
            ? CloudRelayConfiguration.endpoint(transportPriorityStore.relayAddress) : nil
        if let transport = cloudTransport, endpoint == transport.endpoint { return }
        let transport = cloudTransport
        cloudTransport = nil
        cloudConnectionState = .stopped
        transport?.stop()
        refreshActiveTransport()
        startCloudIfEligible()
    }

    private func syncFeaturesDidChange() {
        startPeriodicCalendarSync()
        settingsDidChange()
    }

    private func sendCurrentSettings() async {
        let message = peerSettingsVersionStore.outgoingMessage(
            snapshot: currentSettingsSnapshot,
            localOriginDeviceId: MacDeviceIdentity.getOrCreate(),
            relay: transportPriorityStore.relaySetting
        )
        let frame = MessageCodec.encode(message)
        if let preferred = preferredControlLink {
            do {
                try await preferred.link.send(frame)
            } catch {
                lastError = "Failed to send settings over \(preferred.transport): \(error)"
            }
        } else if bleConnectionState == .connected, let bleCentral {
            guard !bleStartupSyncGate.isWaitingForCatalog else { return }
            do {
                try await bleCentral.sendAwaitingDelivery(frame)
            } catch {
                lastError = "Failed to send settings over BLE: \(error)"
            }
        }
        await sendCurrentCalendarSyncSchedule()
    }

    private func applyRemoteSettings(
        historyLimit: Int,
        clipboardSyncEnabled: Bool,
        notificationsEnabled: Bool,
        disabledIds: Set<String>,
        updatedAt: Int64,
        originDeviceId: String,
        transportPriority: [String],
        autoHotspotWhenNoLan: Bool,
        cloudFallbackEnabled: Bool?,
        relayAddress: String?,
        relayUpdatedAt: Int64?,
        calendarSyncEnabled: Bool?,
        reminderSyncEnabled: Bool?,
        calendarSyncIntervalMinutes: Int?,
        androidMicrophoneEnabled: Bool?,
        androidMicrophoneError: String?,
        mediaImportEnabled: Bool?,
        mediaImportMode: String?,
        mediaImportSince: Int64?,
        oneTimeCodeEnabled: Bool?,
        initialProfile: Bool
    ) {
        guard ClipboardHistoryStore.allowedLimits.contains(historyLimit), !originDeviceId.isEmpty else { return }
        let relayChanged = transportPriorityStore.applyRemoteRelay(address: relayAddress, updatedAt: relayUpdatedAt)
        guard initialProfile || peerSettingsVersionStore.shouldApply(updatedAt: updatedAt, originDeviceId: originDeviceId) else {
            if relayChanged { reconcileCloudTransport() }
            return
        }
        let resolvedOrder = transportPriority.isEmpty ? transportPriorityStore.order : transportPriority
        let resolvedCloudFallback = cloudFallbackEnabled ?? transportPriorityStore.cloudFallbackEnabled
        let resolvedCalendarSync = calendarSyncEnabled ?? calendarSync.isEnabled
        let resolvedReminderSync = reminderSyncEnabled ?? reminderSync.isEnabled
        let resolvedInterval = calendarSyncIntervalMinutes.map(CalendarSyncInterval.sanitize) ?? self.calendarSyncIntervalMinutes
        let resolvedAndroidMicrophone = androidMicrophoneEnabled ?? self.androidMicrophoneEnabled
        let resolvedMediaImportEnabled = mediaImportEnabled ?? mediaImportSettings.enabled
        let resolvedMediaImportMode = MediaImportMode(rawValue: mediaImportMode ?? "") ?? mediaImportSettings.mode
        let resolvedMediaImportSince = mediaImportSince.flatMap { $0 >= 0 ? $0 : nil } ?? mediaImportSettings.sinceMillis
        self.androidMicrophoneError = androidMicrophoneError?.isEmpty == false ? androidMicrophoneError : nil
        let snapshot = PeerSettingsSnapshot(
            historyLimit: historyLimit,
            clipboardSyncEnabled: clipboardSyncEnabled,
            notificationsEnabled: notificationsEnabled,
            disabledNotificationAppIds: disabledIds,
            transportPriority: resolvedOrder,
            autoHotspotWhenNoLan: autoHotspotWhenNoLan,
            cloudFallbackEnabled: resolvedCloudFallback,
            calendarSyncEnabled: resolvedCalendarSync,
            reminderSyncEnabled: resolvedReminderSync,
            calendarSyncIntervalMinutes: resolvedInterval,
            androidMicrophoneEnabled: resolvedAndroidMicrophone,
            mediaImportEnabled: resolvedMediaImportEnabled,
            mediaImportMode: resolvedMediaImportMode.rawValue,
            mediaImportSince: resolvedMediaImportSince,
            oneTimeCodeEnabled: oneTimeCodeEnabled ?? (initialProfile ? false : self.oneTimeCodeEnabled)
        )
        applyingRemoteSettings = true
        clipboardHistoryStore.limit = historyLimit
        self.clipboardSyncEnabled = clipboardSyncEnabled
        self.oneTimeCodeEnabled = snapshot.oneTimeCodeEnabled
        self.notificationsEnabled = notificationsEnabled
        notificationMirrorStore.replaceDisabledAppIds(disabledIds)
        transportPriorityStore.setOrder(resolvedOrder)
        transportPriorityStore.setAutoHotspot(autoHotspotWhenNoLan && transportPriorityStore.asksAboutAutoHotspot)
        transportPriorityStore.setCloudFallbackEnabled(resolvedCloudFallback)
        calendarSync.isEnabled = resolvedCalendarSync
        reminderSync.isEnabled = resolvedReminderSync
        self.calendarSyncIntervalMinutes = resolvedInterval
        self.androidMicrophoneEnabled = resolvedAndroidMicrophone
        if mediaImportSettings.enabled != resolvedMediaImportEnabled ||
            mediaImportSettings.mode != resolvedMediaImportMode ||
            mediaImportSettings.sinceMillis != resolvedMediaImportSince {
            resetMediaImportWork()
        }
        mediaImportSettings.applyRemote(
            enabled: resolvedMediaImportEnabled,
            mode: resolvedMediaImportMode,
            sinceMillis: resolvedMediaImportSince
        )
        peerSettingsVersionStore.recordRemote(
            snapshot: snapshot,
            updatedAt: updatedAt,
            originDeviceId: originDeviceId
        )
        applyingRemoteSettings = false
        reconcileCloudTransport()
        refreshMediaImportTask()
    }

    private func applyCatalogPage(
        catalogId: String,
        deviceName: String,
        pageIndex: Int,
        pageCount: Int,
        apps: [NotificationAppInfo]
    ) async {
        guard !catalogId.isEmpty, !deviceName.isEmpty, pageCount > 0, pageCount <= 256,
              pageIndex >= 0, pageIndex < pageCount else { return }
        if pendingCatalogId != catalogId {
            pendingCatalogId = catalogId
            pendingCatalogPageCount = pageCount
            pendingCatalogPages.removeAll()
        }
        guard pendingCatalogPageCount == pageCount else { return }
        pendingCatalogPages[pageIndex] = apps
        if bleStartupSyncGate.isWaitingForCatalog {
            scheduleBleStartupCatalogFallback()
        }
        androidDeviceName = deviceName
        UserDefaults.standard.set(deviceName, forKey: "skeinlink.androidDeviceName")
        guard pendingCatalogPages.count == pageCount else { return }
        let catalog = (0..<pageCount).flatMap { pendingCatalogPages[$0] ?? [] }
        notificationMirrorStore.replaceCatalog(catalog)
        pendingCatalogId = nil
        pendingCatalogPageCount = 0
        pendingCatalogPages.removeAll()
        await completeBleStartupSyncAfterCatalog()
    }
}

struct UnpairNoticeTimedOut: LocalizedError {
    var errorDescription: String? { "Android did not confirm the unpair notice in time" }
}

@MainActor
final class DeliverySlot {
    private var finished = false

    func finish(_ continuation: CheckedContinuation<Void, Error>, _ result: Result<Void, Error>) {
        guard !finished else { return }
        finished = true
        continuation.resume(with: result)
    }
}

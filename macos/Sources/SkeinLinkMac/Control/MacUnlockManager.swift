import ApplicationServices
import AppKit
import Combine
import CryptoKit
import Foundation
import OpenDirectory
import OSLog
import Security

struct MacUnlockPresenceGate {
    private(set) var isScreenLocked = false
    private(set) var isPeerConnected = false
    private(set) var attemptedForCurrentLock = false
    private(set) var isUnlockSuppressedUntilNearby = false

    mutating func screenDidLock() {
        if !isScreenLocked {
            attemptedForCurrentLock = false
        }
        isScreenLocked = true
    }

    mutating func screenDidUnlock() {
        isScreenLocked = false
        attemptedForCurrentLock = false
        isUnlockSuppressedUntilNearby = false
    }

    mutating func peerConnectionChanged(_ connected: Bool) {
        isPeerConnected = connected
    }

    mutating func suppressUnlockUntilNearby() {
        isUnlockSuppressedUntilNearby = true
    }

    mutating func nearbyPresenceConfirmed() {
        isUnlockSuppressedUntilNearby = false
    }

    mutating func prepareExplicitUnlock() {
        isUnlockSuppressedUntilNearby = false
        attemptedForCurrentLock = false
    }

    func allowsAutomaticLock(proximityShouldLock: Bool) -> Bool {
        isPeerConnected && proximityShouldLock
    }

    mutating func claimAttempt(
        enabled: Bool,
        credentialConfigured: Bool,
        accessibilityGranted: Bool,
        displayAwake: Bool,
        requirePeerConnection: Bool = true
    ) -> Bool {
        guard enabled,
              credentialConfigured,
              accessibilityGranted,
              displayAwake,
              isScreenLocked,
              (!requirePeerConnection || isPeerConnected),
              !isUnlockSuppressedUntilNearby,
              !attemptedForCurrentLock
        else { return false }
        attemptedForCurrentLock = true
        return true
    }
}

enum MacAutoLockProximityAction: Equatable {
    case none
    case cancelPendingLock
    case scheduleLock

    var logDescription: String {
        switch self {
        case .none: "none"
        case .cancelPendingLock: "cancel_pending_lock"
        case .scheduleLock: "schedule_lock"
        }
    }
}

enum MacAutoLockDistance: Int, CaseIterable, Identifiable {
    case veryClose
    case close
    case far
    case veryFar

    var id: Int { rawValue }

    var farRSSIThreshold: Int {
        switch self {
        case .veryClose: -55
        case .close: -65
        case .far: -75
        case .veryFar: -85
        }
    }

    var nearRSSIThreshold: Int { farRSSIThreshold + 5 }

    func limitedForUnlock(by lock: Self?) -> Self {
        guard let lock, rawValue > lock.rawValue else { return self }
        return lock
    }
}

struct MacUnlockProximityGate {
    private static let freshness: TimeInterval = 3
    private var lastSample: TimeInterval?
    private var farCount = 0
    private var nearCount = 0
    private var awaitingDeparture: Bool
    private var lastDisplayWake: TimeInterval?

    init(awaitingDeparture: Bool = false) {
        self.awaitingDeparture = awaitingDeparture
    }

    var expeditedReadDelay: TimeInterval? {
        guard !awaitingDeparture else { return nil }
        if lastSample == nil { return 0 }
        return nearCount == 1 ? 0.35 : nil
    }

    mutating func displayDidWake(at time: TimeInterval) {
        clearSamples()
        lastDisplayWake = time
        awaitingDeparture = false
    }

    mutating func clearSamples() {
        lastSample = nil
        nearCount = 0
        farCount = 0
    }

    @discardableResult
    mutating func observe(rssi: Int, threshold: Int, at time: TimeInterval) -> Bool {
        if let lastDisplayWake, time <= lastDisplayWake { return false }
        if let lastSample {
            guard time > lastSample else { return false }
            if time - lastSample > Self.freshness { clearSamples() }
        }
        lastSample = time
        if awaitingDeparture {
            farCount = rssi <= threshold - 5 ? farCount + 1 : 0
            if farCount >= 5 { awaitingDeparture = false }
            return false
        }
        let wasNearby = nearCount == 2
        nearCount = rssi >= threshold ? min(2, nearCount + 1) : 0
        return !wasNearby && nearCount == 2
    }

    func isNearby(at time: TimeInterval) -> Bool {
        guard let lastSample else { return false }
        return nearCount == 2 && (0 ... Self.freshness).contains(time - lastSample)
    }
}

struct MacAutoLockProximityGate {
    private(set) var isScreenLocked = false
    private(set) var isBleAuthenticated = false
    private(set) var hasSeenNearbyWhileUnlocked = false
    private(set) var isAway = false

    private(set) var farRSSIThreshold: Int
    private(set) var nearRSSIThreshold: Int
    let requiredFarSamples: Int
    let requiredNearSamples: Int
    private(set) var consecutiveFarSamples = 0
    private(set) var consecutiveNearSamples = 0

    init(
        farRSSIThreshold: Int = -65,
        nearRSSIThreshold: Int = -60,
        requiredFarSamples: Int = 5,
        requiredNearSamples: Int = 2
    ) {
        precondition(farRSSIThreshold < nearRSSIThreshold)
        precondition(requiredFarSamples > 0 && requiredNearSamples > 0)
        self.farRSSIThreshold = farRSSIThreshold
        self.nearRSSIThreshold = nearRSSIThreshold
        self.requiredFarSamples = requiredFarSamples
        self.requiredNearSamples = requiredNearSamples
    }

    var shouldLock: Bool {
        !isScreenLocked && hasSeenNearbyWhileUnlocked && isAway
    }

    mutating func updateThresholds(far: Int, near: Int) -> MacAutoLockProximityAction {
        precondition(far < near)
        farRSSIThreshold = far
        nearRSSIThreshold = near
        resetSamples()

        guard isBleAuthenticated else { return .none }
        let wasAway = isAway
        isAway = false
        return wasAway ? .cancelPendingLock : .none
    }

    mutating func screenDidLock() {
        isScreenLocked = true
        hasSeenNearbyWhileUnlocked = false
        resetSamples()
    }

    mutating func screenDidUnlock() {
        isScreenLocked = false
        hasSeenNearbyWhileUnlocked = isBleAuthenticated && !isAway
        resetSamples()
    }

    mutating func authenticatedBleConnectionChanged(_ connected: Bool) -> MacAutoLockProximityAction {
        guard connected != isBleAuthenticated else { return .none }
        isBleAuthenticated = connected
        resetSamples()

        if connected {
            isAway = false
            if !isScreenLocked {
                hasSeenNearbyWhileUnlocked = true
            }
            return .cancelPendingLock
        }

        let wasAway = isAway
        isAway = true
        return !wasAway && shouldLock ? .scheduleLock : .none
    }

    mutating func observe(rssi: Int) -> MacAutoLockProximityAction {
        guard isBleAuthenticated else { return .none }

        if rssi <= farRSSIThreshold {
            consecutiveFarSamples += 1
            consecutiveNearSamples = 0
            guard consecutiveFarSamples >= requiredFarSamples, !isAway else { return .none }
            isAway = true
            return !isScreenLocked && shouldLock ? .scheduleLock : .none
        }

        if rssi >= nearRSSIThreshold {
            consecutiveNearSamples += 1
            consecutiveFarSamples = 0
            guard consecutiveNearSamples >= requiredNearSamples else { return .none }
            let wasAway = isAway
            isAway = false
            if !isScreenLocked {
                hasSeenNearbyWhileUnlocked = true
            }
            return wasAway ? .cancelPendingLock : .none
        }

        consecutiveFarSamples = 0
        consecutiveNearSamples = 0
        return .none
    }

    mutating func reset() {
        isBleAuthenticated = false
        hasSeenNearbyWhileUnlocked = false
        isAway = false
        resetSamples()
    }

    private mutating func resetSamples() {
        consecutiveFarSamples = 0
        consecutiveNearSamples = 0
    }
}

enum MacUnlockCredentialError: Error {
    case keychain(OSStatus)
    case storage
    case invalidCredential
}

final class MacUnlockCredentialStore {
    private let keychainService = "com.skeinlink.mac.unlock"
    private let keychainAccount = "login-password-encryption-key-v1"
    private let passwordFileURL: URL
    private var cachedKey: SymmetricKey?

    init(fileManager: FileManager = .default) {
        let base = fileManager.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        let directory = base.appendingPathComponent("com.skeinlink.mac", isDirectory: true)
        try? fileManager.createDirectory(
            at: directory,
            withIntermediateDirectories: true,
            attributes: [.posixPermissions: 0o700]
        )
        passwordFileURL = directory.appendingPathComponent("login_password.encrypted")
        cachedKey = try? Self.readKey(service: keychainService, account: keychainAccount)
    }

    var hasCredential: Bool {
        cachedKey != nil && FileManager.default.fileExists(atPath: passwordFileURL.path)
    }

    func save(_ password: String) throws {
        guard !password.isEmpty else { throw MacUnlockCredentialError.invalidCredential }
        let key: SymmetricKey
        if let cachedKey {
            key = cachedKey
        } else {
            key = SymmetricKey(size: .bits256)
            try Self.writeKey(key, service: keychainService, account: keychainAccount)
            cachedKey = key
        }
        let encrypted = try ChaChaPoly.seal(Data(password.utf8), using: key).combined
        do {
            try encrypted.write(to: passwordFileURL, options: [.atomic])
            try FileManager.default.setAttributes(
                [.posixPermissions: 0o600],
                ofItemAtPath: passwordFileURL.path
            )
        } catch {
            throw MacUnlockCredentialError.storage
        }
    }

    func password() -> String? {
        guard
            let key = cachedKey,
            let encrypted = try? Data(contentsOf: passwordFileURL),
            let box = try? ChaChaPoly.SealedBox(combined: encrypted),
            let cleartext = try? ChaChaPoly.open(box, using: key)
        else { return nil }
        return String(data: cleartext, encoding: .utf8)
    }

    func remove() throws {
        var storageError: Error?
        if FileManager.default.fileExists(atPath: passwordFileURL.path) {
            do {
                try FileManager.default.removeItem(at: passwordFileURL)
            } catch {
                storageError = MacUnlockCredentialError.storage
            }
        }
        let query = Self.keyQuery(service: keychainService, account: keychainAccount)
        let status = SecItemDelete(query as CFDictionary)
        cachedKey = nil
        if let storageError { throw storageError }
        guard status == errSecSuccess || status == errSecItemNotFound else {
            throw MacUnlockCredentialError.keychain(status)
        }
    }

    private static func readKey(service: String, account: String) throws -> SymmetricKey? {
        var query = keyQuery(service: service, account: account)
        query[kSecReturnData as String] = true
        query[kSecMatchLimit as String] = kSecMatchLimitOne
        var result: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &result)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let data = result as? Data, data.count == 32 else {
            throw MacUnlockCredentialError.keychain(status)
        }
        return SymmetricKey(data: data)
    }

    private static func writeKey(_ key: SymmetricKey, service: String, account: String) throws {
        let data = key.withUnsafeBytes { Data($0) }
        var item = keyQuery(service: service, account: account)
        item[kSecValueData as String] = data
        item[kSecAttrLabel as String] = "Skein Link Mac unlock encryption key"
        item[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        let status = SecItemAdd(item as CFDictionary, nil)
        guard status == errSecSuccess else { throw MacUnlockCredentialError.keychain(status) }
    }

    private static func keyQuery(service: String, account: String) -> [String: Any] {
        [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecAttrSynchronizable as String: false,
        ]
    }
}

@MainActor
final class MacUnlockManager: ObservableObject {
    @Published private(set) var isPasswordSet: Bool
    @Published private(set) var hasAccessibilityPermission = AXIsProcessTrusted()
    @Published private(set) var isScreenLocked = false
    @Published private(set) var status: String?
    @Published private(set) var isEnabled: Bool
    @Published private(set) var isAutoLockEnabled: Bool
    @Published private(set) var autoLockDelaySeconds: Int
    @Published private(set) var autoLockDistance: MacAutoLockDistance

    @Published private(set) var autoUnlockDistance: MacAutoLockDistance
    private var unlockProximity = MacUnlockProximityGate()
    var expediteRSSIRead: ((TimeInterval) -> Void)?

    private func requestUnlockSampleIfNeeded() {
        guard isEnabled, isPasswordSet, hasAccessibilityPermission,
              presenceGate.isScreenLocked, !presenceGate.attemptedForCurrentLock,
              autoLockGate.isBleAuthenticated, let delay = unlockProximity.expeditedReadDelay
        else { return }
        expediteRSSIRead?(delay)
    }

    var effectiveUnlockDistance: MacAutoLockDistance {
        autoUnlockDistance.limitedForUnlock(by: isAutoLockEnabled ? autoLockDistance : nil)
    }

    private var canAutoUnlock: Bool {
        autoLockGate.isBleAuthenticated && unlockProximity.isNearby(at: ProcessInfo.processInfo.systemUptime)
    }

    private let credentialStore: MacUnlockCredentialStore
    private let logger = Logger(subsystem: "com.skeinlink.mac", category: "MacUnlock")
    private var presenceGate = MacUnlockPresenceGate()
    private var lockObservers: [NSObjectProtocol] = []
    private var wakeObserver: NSObjectProtocol?
    private var pendingAttempt: DispatchWorkItem?
    private var pendingAttemptRequiresPeerConnection = true
    private var autoLockGate: MacAutoLockProximityGate
    private var pendingAutoLock: DispatchWorkItem?
    private var pendingDisplaySleep: DispatchWorkItem?
    private var lockRequestedOnDeparture = false
    private var automaticLockRequestExpiresAt: Date?

    private static let autoLockDelayOptions = [15, 30, 60]

    init(credentialStore: MacUnlockCredentialStore = MacUnlockCredentialStore()) {
        self.credentialStore = credentialStore
        isPasswordSet = credentialStore.hasCredential
        isEnabled = UserDefaults.standard.bool(forKey: "skeinlink.macUnlockEnabled")
        isAutoLockEnabled = UserDefaults.standard.bool(forKey: "skeinlink.macAutoLockEnabled")
        let storedDelay = UserDefaults.standard.integer(forKey: "skeinlink.macAutoLockDelaySeconds")
        autoLockDelaySeconds = Self.autoLockDelayOptions.contains(storedDelay) ? storedDelay : 30
        let storedDistance = UserDefaults.standard.object(forKey: "skeinlink.macAutoLockDistance") as? Int
        let distance = storedDistance.flatMap(MacAutoLockDistance.init(rawValue:)) ?? .close
        autoLockDistance = distance
        let savedUnlock = UserDefaults.standard.object(forKey: "skeinlink.macAutoUnlockDistance") as? Int
        autoUnlockDistance = savedUnlock.flatMap(MacAutoLockDistance.init(rawValue:)) ?? distance
        if savedUnlock == nil {
            UserDefaults.standard.set(distance.rawValue, forKey: "skeinlink.macAutoUnlockDistance")
        }
        autoLockGate = MacAutoLockProximityGate(
            farRSSIThreshold: distance.farRSSIThreshold,
            nearRSSIThreshold: distance.nearRSSIThreshold
        )
    }

    func start() {
        guard lockObservers.isEmpty else { return }
        let center = DistributedNotificationCenter.default()
        lockObservers.append(center.addObserver(
            forName: Notification.Name("com.apple.screenIsLocked"),
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in self?.screenDidLock() }
        })
        lockObservers.append(center.addObserver(
            forName: Notification.Name("com.apple.screenIsUnlocked"),
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in self?.screenDidUnlock() }
        })
        wakeObserver = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.screensDidWakeNotification,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            let wakeTime = ProcessInfo.processInfo.systemUptime
            Task { @MainActor in
                guard let self, self.presenceGate.isScreenLocked else { return }
                self.unlockProximity.displayDidWake(at: wakeTime)
                self.requestUnlockSampleIfNeeded()
                self.logger.info("Display woke while locked, waiting for fresh BLE proximity")
            }
        }
        refreshAccessibilityPermission()
        logger.info(
            "Mac Unlock manager started autoLockEnabled=\(self.isAutoLockEnabled, privacy: .public) delaySeconds=\(self.autoLockDelaySeconds, privacy: .public) distance=\(self.autoLockDistance.rawValue, privacy: .public)"
        )
    }

    func stop() {
        let center = DistributedNotificationCenter.default()
        lockObservers.forEach(center.removeObserver)
        lockObservers.removeAll()
        if let wakeObserver {
            NSWorkspace.shared.notificationCenter.removeObserver(wakeObserver)
            self.wakeObserver = nil
        }
        pendingAttempt?.cancel()
        pendingAttempt = nil
        pendingAttemptRequiresPeerConnection = true
        cancelPendingAutoLock(reason: "manager_stop")
        cancelPendingDisplaySleep()
        automaticLockRequestExpiresAt = nil
        isScreenLocked = false
        unlockProximity.clearSamples()
        presenceGate.screenDidUnlock()
        presenceGate.peerConnectionChanged(false)
        autoLockGate.reset()
    }

    func setEnabled(_ enabled: Bool) {
        unlockProximity.clearSamples()
        isEnabled = enabled
        UserDefaults.standard.set(enabled, forKey: "skeinlink.macUnlockEnabled")
        if !enabled {
            pendingAttempt?.cancel()
            pendingAttempt = nil
            pendingAttemptRequiresPeerConnection = true
        }
    }

    func setAutoLockEnabled(_ enabled: Bool) {
        unlockProximity.clearSamples()
        isAutoLockEnabled = enabled
        UserDefaults.standard.set(enabled, forKey: "skeinlink.macAutoLockEnabled")
        logger.info(
            "Automatic lock setting changed enabled=\(enabled, privacy: .public) accessibility=\(self.hasAccessibilityPermission, privacy: .public) shouldLock=\(self.autoLockGate.shouldLock, privacy: .public)"
        )
        if enabled {
            applyAutoLockAction(autoLockGate.shouldLock ? .scheduleLock : .none)
        } else {
            cancelPendingAutoLock(reason: "setting_disabled")
        }
    }

    func setAutoLockDelaySeconds(_ seconds: Int) {
        guard Self.autoLockDelayOptions.contains(seconds) else { return }
        autoLockDelaySeconds = seconds
        UserDefaults.standard.set(seconds, forKey: "skeinlink.macAutoLockDelaySeconds")
        logger.info("Automatic lock delay changed seconds=\(seconds, privacy: .public)")
        if pendingAutoLock != nil {
            cancelPendingAutoLock(reason: "delay_changed")
            applyAutoLockAction(.scheduleLock)
        }
    }

    func setAutoUnlockDistance(_ distance: MacAutoLockDistance) {
        guard distance != autoUnlockDistance else { return }
        autoUnlockDistance = distance
        UserDefaults.standard.set(distance.rawValue, forKey: "skeinlink.macAutoUnlockDistance")
        unlockProximity.clearSamples()
    }

    func setAutoLockDistance(_ distance: MacAutoLockDistance) {
        guard distance != autoLockDistance else { return }
        unlockProximity.clearSamples()
        autoLockDistance = distance
        UserDefaults.standard.set(distance.rawValue, forKey: "skeinlink.macAutoLockDistance")
        let action = autoLockGate.updateThresholds(
            far: distance.farRSSIThreshold,
            near: distance.nearRSSIThreshold
        )
        logger.info(
            "Automatic lock distance changed level=\(distance.rawValue, privacy: .public) farThreshold=\(distance.farRSSIThreshold, privacy: .public) nearThreshold=\(distance.nearRSSIThreshold, privacy: .public)"
        )
        applyAutoLockAction(action)
    }

    func refreshAccessibilityPermission() {
        hasAccessibilityPermission = AXIsProcessTrusted()
        logger.info(
            "Accessibility permission refreshed granted=\(self.hasAccessibilityPermission, privacy: .public)"
        )
        scheduleAutomaticUnlock()
        if pendingAutoLock == nil, isAutoLockEnabled, autoLockGate.shouldLock {
            scheduleAutomaticLock()
        }
    }

    func requestAccessibilityPermission() {
        let options = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary
        hasAccessibilityPermission = AXIsProcessTrustedWithOptions(options)
        scheduleAutomaticUnlock()
        if pendingAutoLock == nil, isAutoLockEnabled, autoLockGate.shouldLock {
            scheduleAutomaticLock()
        }
    }

    func requestRemoteLock() -> MacRemoteControlResult {
        hasAccessibilityPermission = AXIsProcessTrusted()
        guard hasAccessibilityPermission else {
            return MacRemoteControlResult(accepted: false, error: "accessibility_required")
        }
        guard !isScreenLocked else { return .accepted }
        guard postLockShortcut() else { return .systemEventFailure }
        logger.notice("Remote lock requested by the authenticated paired device")
        return .accepted
    }

    func requestRemoteUnlock() -> MacRemoteControlResult {
        hasAccessibilityPermission = AXIsProcessTrusted()
        guard hasAccessibilityPermission else {
            return MacRemoteControlResult(accepted: false, error: "accessibility_required")
        }
        guard isEnabled else {
            return MacRemoteControlResult(accepted: false, error: "mac_unlock_disabled")
        }
        guard isPasswordSet else {
            return MacRemoteControlResult(accepted: false, error: "mac_unlock_password_missing")
        }
        guard isScreenLocked else { return .accepted }
        presenceGate.prepareExplicitUnlock()
        scheduleAutomaticUnlock(after: 0, requirePeerConnection: false)
        logger.notice("Explicit remote unlock requested by the authenticated paired device")
        return .accepted
    }

    @discardableResult
    func verifyAndSavePassword(_ password: String) -> Bool {
        guard Self.verifyLoginPassword(password) else {
            status = "password_verification_failed"
            return false
        }
        do {
            try credentialStore.save(password)
            isPasswordSet = true
            status = "password_saved"
            scheduleAutomaticUnlock()
            return true
        } catch {
            logger.error("Could not save encrypted login credential: \(String(describing: error), privacy: .public)")
            status = "password_storage_failed"
            return false
        }
    }

    func removePassword() {
        do {
            try credentialStore.remove()
            isPasswordSet = false
            setEnabled(false)
            status = nil
        } catch {
            logger.error("Could not remove encrypted login credential: \(String(describing: error), privacy: .public)")
            isPasswordSet = credentialStore.hasCredential
            if !isPasswordSet { setEnabled(false) }
            status = "password_storage_failed"
        }
    }

    func peerConnectionChanged(_ connected: Bool) {
        presenceGate.peerConnectionChanged(connected)
        if connected {
            scheduleAutomaticUnlock()
            if pendingAutoLock == nil,
               isAutoLockEnabled,
               presenceGate.allowsAutomaticLock(proximityShouldLock: autoLockGate.shouldLock) {
                scheduleAutomaticLock()
            }
        } else {
            if pendingAttemptRequiresPeerConnection {
                pendingAttempt?.cancel()
                pendingAttempt = nil
                pendingAttemptRequiresPeerConnection = true
            }
            cancelPendingAutoLock(reason: "peer_disconnected")
        }
    }

    func authenticatedBleConnectionChanged(_ connected: Bool) {
        if connected != autoLockGate.isBleAuthenticated { unlockProximity.clearSamples() }
        let action = autoLockGate.authenticatedBleConnectionChanged(connected)
        let state = autoLockDiagnosticState(action: action)
        logger.info("BLE proximity authentication connected=\(connected, privacy: .public) \(state, privacy: .public)")
        applyAutoLockAction(action)
        if connected { requestUnlockSampleIfNeeded() }
    }

    func bleRSSIChanged(_ rssi: Int, sampledAt: TimeInterval) {
        let action = autoLockGate.observe(rssi: rssi)
        let state = autoLockDiagnosticState(action: action)
        logger.info(
            "BLE proximity sample rssi=\(rssi, privacy: .public) farThreshold=\(self.autoLockGate.farRSSIThreshold, privacy: .public) nearThreshold=\(self.autoLockGate.nearRSSIThreshold, privacy: .public) \(state, privacy: .public)"
        )
        applyAutoLockAction(action)
        guard autoLockGate.isBleAuthenticated, presenceGate.isScreenLocked, isEnabled else { return }
        let arrived = unlockProximity.observe(
            rssi: rssi, threshold: effectiveUnlockDistance.nearRSSIThreshold, at: sampledAt
        )
        requestUnlockSampleIfNeeded()
        guard arrived, canAutoUnlock, pendingAttempt == nil else { return }
        presenceGate.nearbyPresenceConfirmed()
        scheduleAutomaticUnlock(after: 0)
    }

    func suspendAutoLockMonitoring() {
        logger.info("Automatic lock proximity monitoring suspended without treating it as departure")
        cancelPendingAutoLock(reason: "monitoring_suspended")
        unlockProximity.clearSamples()
        autoLockGate.reset()
    }

    private func scheduleAutomaticUnlock(
        after delay: TimeInterval = 0.75,
        displayRetries: Int = 20,
        loginScreenPrepared: Bool = false,
        requirePeerConnection: Bool = true
    ) {
        if requirePeerConnection && (!canAutoUnlock || !pendingAttemptRequiresPeerConnection) { return }
        pendingAttempt?.cancel()
        pendingAttemptRequiresPeerConnection = requirePeerConnection
        guard isEnabled,
              isPasswordSet,
              hasAccessibilityPermission,
              presenceGate.isScreenLocked,
              (!requirePeerConnection || presenceGate.isPeerConnected),
              !presenceGate.isUnlockSuppressedUntilNearby,
              !presenceGate.attemptedForCurrentLock
        else {
            pendingAttempt = nil
            pendingAttemptRequiresPeerConnection = true
            return
        }
        let workItem = DispatchWorkItem { [weak self] in
            self?.performAutomaticUnlock(
                displayRetries: displayRetries,
                loginScreenPrepared: loginScreenPrepared,
                requirePeerConnection: requirePeerConnection
            )
        }
        pendingAttempt = workItem
        DispatchQueue.main.asyncAfter(deadline: .now() + delay, execute: workItem)
    }

    private func performAutomaticUnlock(
        displayRetries: Int,
        loginScreenPrepared: Bool,
        requirePeerConnection: Bool
    ) {
        pendingAttempt = nil
        hasAccessibilityPermission = AXIsProcessTrusted()
        guard !requirePeerConnection || canAutoUnlock else { return }
        let displayAwake = CGDisplayIsAsleep(CGMainDisplayID()) == 0
        if !displayAwake, displayRetries > 0 {
            _ = revealLoginScreen()
            scheduleAutomaticUnlock(
                after: 0.25,
                displayRetries: displayRetries - 1,
                loginScreenPrepared: false,
                requirePeerConnection: requirePeerConnection
            )
            return
        }
        guard displayAwake else { return }
        if !loginScreenPrepared {
            guard revealLoginScreen() else {
                logger.error("Could not create keyboard events to reveal the login screen")
                return
            }
            logger.info("Login screen wake event posted; waiting for the password field")
            scheduleAutomaticUnlock(
                after: 0.45,
                displayRetries: displayRetries,
                loginScreenPrepared: true,
                requirePeerConnection: requirePeerConnection
            )
            return
        }
        guard presenceGate.claimAttempt(
            enabled: isEnabled,
            credentialConfigured: isPasswordSet,
            accessibilityGranted: hasAccessibilityPermission,
            displayAwake: displayAwake,
            requirePeerConnection: requirePeerConnection
        ) else { return }
        guard let password = credentialStore.password() else {
            isPasswordSet = false
            setEnabled(false)
            logger.error("Encrypted login credential is unavailable")
            return
        }
        guard typePassword(password) else {
            logger.error("Could not create a keyboard event source for automatic unlock")
            return
        }
        logger.notice("Automatic unlock attempted for the current authenticated peer connection")
    }

    private func screenDidLock() {
        cancelPendingAutoLock(reason: "screen_locked")
        guard !presenceGate.isScreenLocked else { return }
        let automaticLockRequested = automaticLockRequestExpiresAt.map { $0 >= Date() } ?? false
        let confirmedAway = (autoLockGate.isAway && autoLockGate.isBleAuthenticated)
            || (automaticLockRequested && lockRequestedOnDeparture)
        unlockProximity = MacUnlockProximityGate(awaitingDeparture: !confirmedAway)
        lockRequestedOnDeparture = false
        autoLockGate.screenDidLock()
        presenceGate.screenDidLock()
        automaticLockRequestExpiresAt = nil
        if automaticLockRequested {
            presenceGate.suppressUnlockUntilNearby()
            logger.notice("Automatic unlock suppressed until authenticated BLE proximity returns")
            scheduleAutomaticDisplaySleep()
        }
        isScreenLocked = true
        logger.info("Screen lock detected")
    }

    private func screenDidUnlock() {
        pendingAttempt?.cancel()
        pendingAttempt = nil
        pendingAttemptRequiresPeerConnection = true
        cancelPendingDisplaySleep()
        unlockProximity.clearSamples()
        presenceGate.screenDidUnlock()
        autoLockGate.screenDidUnlock()
        automaticLockRequestExpiresAt = nil
        isScreenLocked = false
        logger.info("Screen unlock detected")
    }

    private func applyAutoLockAction(_ action: MacAutoLockProximityAction) {
        switch action {
        case .none:
            return
        case .cancelPendingLock:
            cancelPendingAutoLock(reason: "proximity_gate")
        case .scheduleLock:
            scheduleAutomaticLock()
        }
    }

    private func autoLockDiagnosticState(action: MacAutoLockProximityAction) -> String {
        "farSamples=\(autoLockGate.consecutiveFarSamples)/\(autoLockGate.requiredFarSamples) " +
            "nearSamples=\(autoLockGate.consecutiveNearSamples)/\(autoLockGate.requiredNearSamples) " +
            "authenticated=\(autoLockGate.isBleAuthenticated) " +
            "screenLocked=\(autoLockGate.isScreenLocked) " +
            "seenNearby=\(autoLockGate.hasSeenNearbyWhileUnlocked) " +
            "away=\(autoLockGate.isAway) shouldLock=\(autoLockGate.shouldLock) " +
            "action=\(action.logDescription)"
    }

    private func scheduleAutomaticLock() {
        cancelPendingAutoLock(reason: "reschedule")
        guard isAutoLockEnabled,
              hasAccessibilityPermission,
              presenceGate.allowsAutomaticLock(proximityShouldLock: autoLockGate.shouldLock)
        else {
            let state = autoLockDiagnosticState(action: .scheduleLock)
            logger.notice("Automatic lock not scheduled enabled=\(self.isAutoLockEnabled, privacy: .public) accessibility=\(self.hasAccessibilityPermission, privacy: .public) \(state, privacy: .public)")
            return
        }

        let workItem = DispatchWorkItem { [weak self] in
            self?.performAutomaticLock()
        }
        pendingAutoLock = workItem
        DispatchQueue.main.asyncAfter(
            deadline: .now() + TimeInterval(autoLockDelaySeconds),
            execute: workItem
        )
        logger.info("Automatic lock scheduled in \(self.autoLockDelaySeconds, privacy: .public) seconds")
    }

    private func cancelPendingAutoLock(reason: String) {
        guard pendingAutoLock != nil else { return }
        pendingAutoLock?.cancel()
        pendingAutoLock = nil
        logger.info("Automatic lock timer cancelled reason=\(reason, privacy: .public)")
    }

    private func scheduleAutomaticDisplaySleep() {
        cancelPendingDisplaySleep()
        let workItem = DispatchWorkItem { [weak self] in
            self?.pendingDisplaySleep = nil
            self?.requestDisplaySleep()
        }
        pendingDisplaySleep = workItem
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.35, execute: workItem)
    }

    private func cancelPendingDisplaySleep() {
        pendingDisplaySleep?.cancel()
        pendingDisplaySleep = nil
    }

    private func requestDisplaySleep() {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/pmset")
        process.arguments = ["displaysleepnow"]
        process.terminationHandler = { [logger] process in
            if process.terminationStatus == 0 {
                logger.notice("Display sleep requested after automatic lock")
            } else {
                logger.error(
                    "Display sleep request failed status=\(process.terminationStatus, privacy: .public)"
                )
            }
        }
        do {
            try process.run()
        } catch {
            logger.error(
                "Could not launch display sleep request: \(String(describing: error), privacy: .public)"
            )
        }
    }

    private func performAutomaticLock() {
        pendingAutoLock = nil
        hasAccessibilityPermission = AXIsProcessTrusted()
        guard isAutoLockEnabled,
              hasAccessibilityPermission,
              presenceGate.allowsAutomaticLock(proximityShouldLock: autoLockGate.shouldLock)
        else {
            let state = autoLockDiagnosticState(action: .scheduleLock)
            logger.notice("Automatic lock skipped at deadline enabled=\(self.isAutoLockEnabled, privacy: .public) accessibility=\(self.hasAccessibilityPermission, privacy: .public) \(state, privacy: .public)")
            return
        }
        if postLockShortcut(onDeparture: true) {
            logger.notice("Automatic lock requested after authenticated BLE proximity was lost")
        } else {
            logger.error("Could not create Control-Command-Q keyboard events for automatic lock")
        }
    }

    private func postLockShortcut(onDeparture: Bool = false) -> Bool {
        guard let source = CGEventSource(stateID: .hidSystemState) else { return false }
        let flags: CGEventFlags = [.maskControl, .maskCommand]
        guard
            let keyDown = CGEvent(keyboardEventSource: source, virtualKey: 12, keyDown: true),
            let keyUp = CGEvent(keyboardEventSource: source, virtualKey: 12, keyDown: false)
        else { return false }
        keyDown.flags = flags
        keyUp.flags = flags
        lockRequestedOnDeparture = onDeparture
        automaticLockRequestExpiresAt = Date().addingTimeInterval(2)
        keyDown.post(tap: .cghidEventTap)
        keyUp.post(tap: .cghidEventTap)
        return true
    }

    private func typePassword(_ password: String) -> Bool {
        guard let source = CGEventSource(stateID: .hidSystemState) else { return false }
        var characters = Array(password.utf16)
        if let keyDown = CGEvent(keyboardEventSource: source, virtualKey: 0, keyDown: true) {
            keyDown.keyboardSetUnicodeString(
                stringLength: characters.count,
                unicodeString: &characters
            )
            keyDown.post(tap: .cghidEventTap)
        }
        CGEvent(keyboardEventSource: source, virtualKey: 0, keyDown: false)?.post(tap: .cghidEventTap)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.05) {
            CGEvent(keyboardEventSource: source, virtualKey: 36, keyDown: true)?.post(tap: .cghidEventTap)
            CGEvent(keyboardEventSource: source, virtualKey: 36, keyDown: false)?.post(tap: .cghidEventTap)
        }
        return true
    }

    private func revealLoginScreen() -> Bool {
        guard let source = CGEventSource(stateID: .hidSystemState),
              let keyDown = CGEvent(keyboardEventSource: source, virtualKey: 56, keyDown: true),
              let keyUp = CGEvent(keyboardEventSource: source, virtualKey: 56, keyDown: false)
        else { return false }
        keyDown.post(tap: .cghidEventTap)
        keyUp.post(tap: .cghidEventTap)
        return true
    }

    private static func verifyLoginPassword(_ password: String) -> Bool {
        guard !password.isEmpty else { return false }
        let userName: String
        if let passwd = getpwuid(getuid()) {
            userName = String(cString: passwd.pointee.pw_name)
        } else {
            userName = NSUserName()
        }
        guard !userName.isEmpty else { return false }
        do {
            let node = try ODNode(
                session: ODSession.default(),
                type: ODNodeType(kODNodeTypeAuthentication)
            )
            let record = try node.record(
                withRecordType: kODRecordTypeUsers,
                name: userName,
                attributes: nil
            )
            try record.verifyPassword(password)
            return true
        } catch {
            return false
        }
    }
}

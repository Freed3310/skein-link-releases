import AppKit
import ApplicationServices
import CoreBluetooth
import CoreLocation
import EventKit
import Photos
import SwiftUI
import UserNotifications

enum MacPermissionKind: String, CaseIterable, Identifiable {
    case notifications
    case localNetwork
    case bluetooth
    case accessibility
    case photos
    case calendar
    case reminders
    case location

    var id: String { rawValue }

    var title: String {
        switch self {
        case .notifications: "Notifications"
        case .localNetwork: "Local Network"
        case .bluetooth: "Bluetooth"
        case .accessibility: "Accessibility"
        case .photos: "Photos"
        case .calendar: "Calendar"
        case .reminders: "Reminders"
        case .location: "Location"
        }
    }

    var detail: String {
        switch self {
        case .notifications: "Show Android notifications on this Mac"
        case .localNetwork: "Discover your paired Android and sync over Wi-Fi"
        case .bluetooth: "Connect without shared Wi-Fi and auto-lock Mac"
        case .accessibility: "Remote control, Mac unlock and Universal Control"
        case .photos: "Automatically import Android photos and videos"
        case .calendar: "Sync Mac calendars with your Android"
        case .reminders: "Sync Mac reminders with your Android"
        case .location: "Read current Wi-Fi name when sharing Wi-Fi"
        }
    }

    var settingsURL: URL? {
        let string =
            switch self {
            case .notifications:
                "x-apple.systempreferences:com.apple.Notifications-Settings.extension"
            case .localNetwork:
                "x-apple.systempreferences:com.apple.preference.security?Privacy_LocalNetwork"
            case .bluetooth:
                "x-apple.systempreferences:com.apple.preference.security?Privacy_Bluetooth"
            case .accessibility:
                "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility"
            case .photos:
                "x-apple.systempreferences:com.apple.preference.security?Privacy_Photos"
            case .calendar:
                "x-apple.systempreferences:com.apple.preference.security?Privacy_Calendars"
            case .reminders:
                "x-apple.systempreferences:com.apple.preference.security?Privacy_Reminders"
            case .location:
                "x-apple.systempreferences:com.apple.preference.security?Privacy_LocationServices"
            }
        return URL(string: string)
    }
}

enum MacPermissionStatus: Equatable {
    case granted
    case notDetermined
    case denied

    static func status(notificationStatus: UNAuthorizationStatus) -> MacPermissionStatus {
        switch notificationStatus {
        case .authorized, .provisional, .ephemeral: .granted
        case .notDetermined: .notDetermined
        case .denied: .denied
        @unknown default: .denied
        }
    }

    static func status(localNetworkListening: Bool, startupIssue: ServerStartupIssue?) -> MacPermissionStatus {
        if startupIssue == .localNetworkUnavailable { return .denied }
        return localNetworkListening ? .granted : .denied
    }

    static func status(bluetoothAuthorization: CBManagerAuthorization) -> MacPermissionStatus {
        switch bluetoothAuthorization {
        case .allowedAlways: .granted
        case .notDetermined: .notDetermined
        case .denied, .restricted: .denied
        @unknown default: .denied
        }
    }

    static func status(accessibilityTrusted: Bool) -> MacPermissionStatus {
        accessibilityTrusted ? .granted : .notDetermined
    }

    static func status(photoStatus: PHAuthorizationStatus) -> MacPermissionStatus {
        switch photoStatus {
        case .authorized: .granted
        case .notDetermined: .notDetermined
        case .denied, .restricted, .limited: .denied
        @unknown default: .denied
        }
    }

    static func status(eventKitStatus: EKAuthorizationStatus) -> MacPermissionStatus {
        if #available(macOS 14.0, *) {
            switch eventKitStatus {
            case .fullAccess: return .granted
            case .notDetermined: return .notDetermined
            case .denied, .restricted, .writeOnly, .authorized: return .denied
            @unknown default: return .denied
            }
        } else {
            switch eventKitStatus {
            case .authorized: return .granted
            case .notDetermined: return .notDetermined
            case .denied, .restricted, .writeOnly, .fullAccess: return .denied
            @unknown default: return .denied
            }
        }
    }

    static func status(locationStatus: CLAuthorizationStatus) -> MacPermissionStatus {
        switch locationStatus {
        case .authorized, .authorizedAlways: .granted
        case .notDetermined: .notDetermined
        case .denied, .restricted: .denied
        @unknown default: .denied
        }
    }
}

@MainActor
protocol MacPermissionSystemProvider {
    func readSyncStatuses(localNetworkListening: Bool, startupIssue: ServerStartupIssue?) -> [MacPermissionKind: MacPermissionStatus]
    func readNotificationStatus() async -> MacPermissionStatus
    func requestNotifications() async -> Bool
    func requestBluetooth(onChange: @escaping @MainActor () -> Void)
    func requestAccessibility() -> Bool
    func requestPhotos() async
    func requestCalendar() async
    func requestReminders() async
    func requestLocation(onChange: @escaping @MainActor () -> Void)
    func openSystemSettings(for kind: MacPermissionKind)
}

@MainActor
final class LiveMacPermissionSystemProvider: NSObject, MacPermissionSystemProvider, CBCentralManagerDelegate, CLLocationManagerDelegate {
    private let locationManager = CLLocationManager()
    private var locationChangeHandler: (@MainActor () -> Void)?
    private var bluetoothCentral: CBCentralManager?
    private var bluetoothChangeHandler: (@MainActor () -> Void)?

    override init() {
        super.init()
        locationManager.delegate = self
    }

    func readSyncStatuses(localNetworkListening: Bool, startupIssue: ServerStartupIssue?) -> [MacPermissionKind: MacPermissionStatus] {
        [
            .localNetwork: MacPermissionStatus.status(
                localNetworkListening: localNetworkListening,
                startupIssue: startupIssue
            ),
            .bluetooth: MacPermissionStatus.status(bluetoothAuthorization: CBManager.authorization),
            .accessibility: MacPermissionStatus.status(accessibilityTrusted: AXIsProcessTrusted()),
            .photos: MacPermissionStatus.status(photoStatus: PHPhotoLibrary.authorizationStatus(for: .addOnly)),
            .calendar: MacPermissionStatus.status(eventKitStatus: EKEventStore.authorizationStatus(for: .event)),
            .reminders: MacPermissionStatus.status(eventKitStatus: EKEventStore.authorizationStatus(for: .reminder)),
            .location: MacPermissionStatus.status(locationStatus: locationManager.authorizationStatus),
        ]
    }

    func readNotificationStatus() async -> MacPermissionStatus {
        guard Bundle.main.bundleURL.pathExtension == "app" else { return .denied }
        let center = UNUserNotificationCenter.current()
        return await withCheckedContinuation { continuation in
            center.getNotificationSettings { settings in
                continuation.resume(returning: MacPermissionStatus.status(notificationStatus: settings.authorizationStatus))
            }
        }
    }

    func requestNotifications() async -> Bool {
        guard Bundle.main.bundleURL.pathExtension == "app" else { return false }
        let center = UNUserNotificationCenter.current()
        return await withCheckedContinuation { continuation in
            center.requestAuthorization(options: [.alert, .sound]) { granted, _ in
                continuation.resume(returning: granted)
            }
        }
    }

    func requestBluetooth(onChange: @escaping @MainActor () -> Void) {
        bluetoothChangeHandler = onChange
        bluetoothCentral = CBCentralManager(
            delegate: self,
            queue: .main,
            options: [CBCentralManagerOptionShowPowerAlertKey: false]
        )
    }

    func requestAccessibility() -> Bool {
        MacRemoteControlDispatcher.isAccessibilityTrusted(prompt: true)
    }

    func requestPhotos() async {
        _ = await PHPhotoLibrary.requestAuthorization(for: .addOnly)
    }

    func requestCalendar() async {
        let store = EKEventStore()
        if #available(macOS 14.0, *) {
            _ = try? await store.requestFullAccessToEvents()
        } else {
            _ = try? await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Bool, Error>) in
                store.requestAccess(to: .event) { allowed, error in
                    if let error { continuation.resume(throwing: error) }
                    else { continuation.resume(returning: allowed) }
                }
            }
        }
    }

    func requestReminders() async {
        let store = EKEventStore()
        if #available(macOS 14.0, *) {
            _ = try? await store.requestFullAccessToReminders()
        } else {
            _ = try? await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Bool, Error>) in
                store.requestAccess(to: .reminder) { allowed, error in
                    if let error { continuation.resume(throwing: error) }
                    else { continuation.resume(returning: allowed) }
                }
            }
        }
    }

    func requestLocation(onChange: @escaping @MainActor () -> Void) {
        locationChangeHandler = onChange
        locationManager.requestWhenInUseAuthorization()
    }

    func openSystemSettings(for kind: MacPermissionKind) {
        if let url = kind.settingsURL, NSWorkspace.shared.open(url) {
            return
        }
        if let settingsURL = NSWorkspace.shared.urlForApplication(withBundleIdentifier: "com.apple.systempreferences") {
            NSWorkspace.shared.open(settingsURL)
        }
    }

    nonisolated func centralManagerDidUpdateState(_ central: CBCentralManager) {
        Task { @MainActor in
            bluetoothChangeHandler?()
            if CBManager.authorization != .notDetermined {
                bluetoothCentral = nil
                bluetoothChangeHandler = nil
            }
        }
    }

    nonisolated func locationManagerDidChangeAuthorization(_ manager: CLLocationManager) {
        Task { @MainActor in
            locationChangeHandler?()
            if manager.authorizationStatus != .notDetermined {
                locationChangeHandler = nil
            }
        }
    }
}

@MainActor
final class MacPermissionsStore: ObservableObject {
    @Published private(set) var statuses: [MacPermissionKind: MacPermissionStatus] = [:]
    private let provider: MacPermissionSystemProvider
    private var notificationRefreshTask: Task<Void, Never>?

    init(provider: MacPermissionSystemProvider? = nil) {
        self.provider = provider ?? LiveMacPermissionSystemProvider()
    }

    deinit {
        notificationRefreshTask?.cancel()
    }

    func isGranted(_ kind: MacPermissionKind) -> Bool {
        statuses[kind] == .granted
    }

    func refresh(localNetworkListening: Bool, startupIssue: ServerStartupIssue?) {
        let syncStatuses = provider.readSyncStatuses(
            localNetworkListening: localNetworkListening,
            startupIssue: startupIssue
        )
        var merged = statuses
        for (kind, status) in syncStatuses {
            merged[kind] = status
        }
        statuses = merged

        notificationRefreshTask?.cancel()
        notificationRefreshTask = Task { [weak self] in
            guard let self else { return }
            let status = await self.provider.readNotificationStatus()
            guard !Task.isCancelled else { return }
            self.statuses[.notifications] = status
        }
    }

    func handleTap(
        kind: MacPermissionKind,
        localNetworkListening: Bool,
        startupIssue: ServerStartupIssue?,
        onSyncServer: ((MacPermissionKind, Bool) -> Void)? = nil
    ) {
        if kind == .localNetwork {
            provider.openSystemSettings(for: .localNetwork)
            return
        }

        let currentStatus = statuses[kind] ?? .notDetermined
        guard currentStatus == .notDetermined else {
            provider.openSystemSettings(for: kind)
            return
        }

        switch kind {
        case .notifications:
            Task { [weak self] in
                guard let self else { return }
                let granted = await self.provider.requestNotifications()
                let updated = await self.provider.readNotificationStatus()
                self.statuses[.notifications] = updated
                if !granted {
                    self.provider.openSystemSettings(for: .notifications)
                }
                onSyncServer?(.notifications, self.isGranted(.notifications))
            }
        case .bluetooth:
            provider.requestBluetooth { [weak self] in
                guard let self else { return }
                self.refresh(localNetworkListening: localNetworkListening, startupIssue: startupIssue)
                onSyncServer?(.bluetooth, self.isGranted(.bluetooth))
            }
        case .accessibility:
            let trusted = provider.requestAccessibility()
            statuses[.accessibility] = MacPermissionStatus.status(accessibilityTrusted: trusted)
            onSyncServer?(.accessibility, isGranted(.accessibility))
        case .photos:
            Task { [weak self] in
                guard let self else { return }
                await self.provider.requestPhotos()
                self.refresh(localNetworkListening: localNetworkListening, startupIssue: startupIssue)
                onSyncServer?(.photos, self.isGranted(.photos))
            }
        case .calendar:
            Task { [weak self] in
                guard let self else { return }
                await self.provider.requestCalendar()
                self.refresh(localNetworkListening: localNetworkListening, startupIssue: startupIssue)
                onSyncServer?(.calendar, self.isGranted(.calendar))
            }
        case .reminders:
            Task { [weak self] in
                guard let self else { return }
                await self.provider.requestReminders()
                self.refresh(localNetworkListening: localNetworkListening, startupIssue: startupIssue)
                onSyncServer?(.reminders, self.isGranted(.reminders))
            }
        case .location:
            provider.requestLocation { [weak self] in
                guard let self else { return }
                self.refresh(localNetworkListening: localNetworkListening, startupIssue: startupIssue)
                onSyncServer?(.location, self.isGranted(.location))
            }
        case .localNetwork:
            provider.openSystemSettings(for: .localNetwork)
        }
    }
}

struct PermissionsSettingsView: View {
    @ObservedObject var server: SkeinLinkServer
    @StateObject private var store = MacPermissionsStore()

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            VStack(alignment: .leading, spacing: 4) {
                Text("Permissions")
                    .font(.system(size: 19, weight: .semibold))
                Text("System permissions used by Skein Link on this Mac")
                    .font(.system(size: 12))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                    .fixedSize(horizontal: false, vertical: true)
            }
            .skeinLinkHeadingInset()

            SettingsCard {
                ForEach(Array(MacPermissionKind.allCases.enumerated()), id: \.element.id) { index, kind in
                    if index > 0 { SettingsDivider() }
                    permissionRow(for: kind)
                }
            }
        }
        .onAppear { refresh() }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            refresh()
            syncServerAccessState()
        }
        .onChange(of: server.isListening) { _ in refresh() }
        .onChange(of: server.startupIssue) { _ in refresh() }
        .task {
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 1_000_000_000)
                guard !Task.isCancelled else { break }
                refresh()
            }
        }
    }

    private func permissionRow(for kind: MacPermissionKind) -> some View {
        let granted = store.isGranted(kind)
        return Button {
            handleTap(for: kind)
        } label: {
            HStack(spacing: 12) {
                Image(systemName: granted ? "checkmark.circle.fill" : "exclamationmark.circle.fill")
                    .font(.system(size: 17))
                    .foregroundStyle(granted ? SkeinLinkPalette.brandInk : SkeinLinkPalette.dangerInk)
                    .frame(width: 22, height: 22)
                VStack(alignment: .leading, spacing: 4) {
                    Text(LocalizedStringKey(kind.title))
                        .font(.system(size: 12, weight: .semibold))
                        .fixedSize(horizontal: false, vertical: true)
                    Text(LocalizedStringKey(kind.detail))
                        .font(.system(size: 11))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                        .fixedSize(horizontal: false, vertical: true)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                Image(systemName: "chevron.right")
                    .font(.system(size: 11))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.45))
            }
            .padding(13)
            .frame(maxWidth: .infinity, minHeight: 58, alignment: .leading)
            .contentShape(Rectangle())
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 0))
        .accessibilityValue(Text(LocalizedStringKey(granted ? "Granted" : "Not granted")))
    }

    private func refresh() {
        store.refresh(localNetworkListening: server.isListening, startupIssue: server.startupIssue)
    }

    private func handleTap(for kind: MacPermissionKind) {
        store.handleTap(
            kind: kind,
            localNetworkListening: server.isListening,
            startupIssue: server.startupIssue
        ) { syncedKind, granted in
            switch syncedKind {
            case .accessibility:
                server.macUnlockManager.refreshAccessibilityPermission()
                server.universalControlManager.refreshAccessibilityPermission()
            case .photos:
                server.refreshPhotoLibraryAccess()
            case .notifications:
                if granted { server.refreshNotificationPermission() }
            case .localNetwork, .bluetooth, .calendar, .reminders, .location:
                break
            }
        }
    }

    private func syncServerAccessState() {
        server.macUnlockManager.refreshAccessibilityPermission()
        server.universalControlManager.refreshAccessibilityPermission()
        server.refreshPhotoLibraryAccess()
        if store.isGranted(.notifications) {
            server.refreshNotificationPermission()
        }
    }
}

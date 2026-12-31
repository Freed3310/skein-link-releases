import AppKit
import Foundation

struct NotificationMirrorApp: Codable, Identifiable, Equatable {
    var id: String { appId }
    let appId: String
    let appName: String
    let iconPng: Data
}

struct InstalledMacApplication: Codable, Equatable {
    let bundleIdentifier: String
    let name: String
    let bundleURL: URL
}

@MainActor
final class NotificationMirrorSettingsStore: ObservableObject {
    @Published private(set) var knownApps: [NotificationMirrorApp] = []
    @Published private(set) var disabledAppIds: Set<String> = []
    @Published private(set) var installedMacApps: [InstalledMacApplication] = []
    @Published private(set) var runningMacBundleIds: Set<String> = []
    @Published var showsSourceAppIcon: Bool {
        didSet { defaults.set(showsSourceAppIcon, forKey: sourceAppIconKey) }
    }
    @Published var playsNotificationSound: Bool {
        didSet { defaults.set(playsNotificationSound, forKey: notificationSoundKey) }
    }
    var onSettingsChanged: (() -> Void)?

    private static let appsKey = "skeinlink.notificationApps.v1"
    private static let disabledKey = "skeinlink.notificationDisabledAppIds.v1"
    private static let installedMacAppsKey = "skeinlink.installedMacNotificationApps.v1"
    private static let installedMacAppsScanDateKey = "skeinlink.installedMacNotificationAppsScanDate.v1"
    private static let sourceAppIconKey = "skeinlink.notificationSourceAppIcon.v1"
    private static let notificationSoundKey = "skeinlink.notificationSound.v1"
    private static let dedupDisabledAppIdsKey = "skeinlink.notificationDedupDisabledAppIds.v1"
    private static let catalogMaxAge: TimeInterval = 24 * 60 * 60

    private let defaults: UserDefaults
    private let appsKey = NotificationMirrorSettingsStore.appsKey
    private let disabledKey = NotificationMirrorSettingsStore.disabledKey
    private let sourceAppIconKey = NotificationMirrorSettingsStore.sourceAppIconKey
    private let notificationSoundKey = NotificationMirrorSettingsStore.notificationSoundKey
    private var dedupDisabledAppIds: Set<String>
    private var workspaceObservers: [NSObjectProtocol] = []
    private var scanInProgress = false

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        knownApps = Self.loadApps(defaults: defaults)
        disabledAppIds = Self.loadDisabled(defaults: defaults)
        installedMacApps = Self.loadInstalledMacApps(defaults: defaults)
        showsSourceAppIcon = defaults.object(forKey: Self.sourceAppIconKey) as? Bool ?? true
        playsNotificationSound = defaults.object(forKey: Self.notificationSoundKey) as? Bool ?? true
        dedupDisabledAppIds = Set(defaults.stringArray(forKey: Self.dedupDisabledAppIdsKey) ?? [])
        observeRunningApplications()
        refreshRunningApplications()
        refreshInstalledMacAppsIfNeeded()
    }

    deinit {
        workspaceObservers.forEach(NSWorkspace.shared.notificationCenter.removeObserver)
    }

    func recordSeen(appId: String, appName: String) {
        if let index = knownApps.firstIndex(where: { $0.appId == appId }) {
            guard knownApps[index].appName != appName else { return }
            knownApps[index] = NotificationMirrorApp(
                appId: appId,
                appName: appName,
                iconPng: knownApps[index].iconPng
            )
        } else {
            knownApps.append(NotificationMirrorApp(appId: appId, appName: appName, iconPng: Data()))
        }
        persistApps()
    }

    func replaceCatalog(_ apps: [NotificationAppInfo]) {
        knownApps = apps
            .map { NotificationMirrorApp(appId: $0.appId, appName: $0.appName, iconPng: $0.iconPng) }
            .sorted { $0.appName.localizedCaseInsensitiveCompare($1.appName) == .orderedAscending }
        persistApps()
    }

    func isEnabled(appId: String) -> Bool {
        !disabledAppIds.contains(appId)
    }

    func setEnabled(appId: String, _ enabled: Bool) {
        let wasEnabled = isEnabled(appId: appId)
        guard wasEnabled != enabled else { return }
        if enabled {
            disabledAppIds.remove(appId)
        } else {
            disabledAppIds.insert(appId)
        }
        persistDisabled()
        onSettingsChanged?()
    }

    var allAppsEnabled: Bool {
        !knownApps.isEmpty && knownApps.allSatisfy { isEnabled(appId: $0.appId) }
    }

    func setAllAppsEnabled(_ enabled: Bool) {
        let ids = knownApps.map(\.appId)
        replaceDisabledAppIds(enabled ? disabledAppIds.subtracting(ids) : disabledAppIds.union(ids))
    }

    func replaceDisabledAppIds(_ appIds: Set<String>) {
        guard disabledAppIds != appIds else { return }
        disabledAppIds = appIds
        persistDisabled()
        onSettingsChanged?()
    }

    func refreshInstalledMacAppsForSettings() {
        refreshInstalledMacAppsIfNeeded(force: true)
    }

    func matchedMacApp(for app: NotificationMirrorApp) -> InstalledMacApplication? {
        Self.matchAndroidApp(appId: app.appId, appName: app.appName, in: installedMacApps)
    }

    func isMatchedMacAppRunning(for app: NotificationMirrorApp) -> Bool {
        guard let match = matchedMacApp(for: app) else { return false }
        return runningMacBundleIds.contains(match.bundleIdentifier)
    }

    func isDeduplicationEnabled(appId: String) -> Bool {
        !dedupDisabledAppIds.contains(appId)
    }

    func setDeduplicationEnabled(appId: String, _ enabled: Bool) {
        if enabled {
            dedupDisabledAppIds.remove(appId)
        } else {
            dedupDisabledAppIds.insert(appId)
        }
        defaults.set(Array(dedupDisabledAppIds), forKey: Self.dedupDisabledAppIdsKey)
        objectWillChange.send()
    }

    func shouldSuppressMirroredNotification(appId: String, appName: String) -> Bool {
        guard isDeduplicationEnabled(appId: appId) else { return false }
        let app = NotificationMirrorApp(appId: appId, appName: appName, iconPng: Data())
        return isMatchedMacAppRunning(for: app)
    }

    private func observeRunningApplications() {
        let center = NSWorkspace.shared.notificationCenter
        for name in [NSWorkspace.didLaunchApplicationNotification, NSWorkspace.didTerminateApplicationNotification] {
            workspaceObservers.append(center.addObserver(forName: name, object: nil, queue: .main) { [weak self] note in
                Task { @MainActor in
                    self?.refreshRunningApplications()
                    guard name == NSWorkspace.didLaunchApplicationNotification,
                          let app = note.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication,
                          let url = app.bundleURL,
                          let installed = Self.application(at: url) else { return }
                    self?.mergeInstalledMacApplication(installed)
                }
            })
        }
    }

    private func refreshRunningApplications() {
        runningMacBundleIds = Set(NSWorkspace.shared.runningApplications.compactMap(\.bundleIdentifier))
    }

    private func refreshInstalledMacAppsIfNeeded(force: Bool = false) {
        guard !scanInProgress else { return }
        let lastScan = defaults.object(forKey: Self.installedMacAppsScanDateKey) as? Date ?? .distantPast
        guard force || Date().timeIntervalSince(lastScan) >= Self.catalogMaxAge else { return }
        scanInProgress = true
        Task.detached(priority: .utility) {
            let apps = Self.scanInstalledMacApplications()
            await MainActor.run { [weak self] in
                guard let self else { return }
                self.scanInProgress = false
                self.installedMacApps = apps
                if let data = try? JSONEncoder().encode(apps) {
                    self.defaults.set(data, forKey: Self.installedMacAppsKey)
                    self.defaults.set(Date(), forKey: Self.installedMacAppsScanDateKey)
                }
            }
        }
    }

    private func mergeInstalledMacApplication(_ app: InstalledMacApplication) {
        installedMacApps.removeAll { $0.bundleIdentifier == app.bundleIdentifier }
        installedMacApps.append(app)
        installedMacApps.sort { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }
        if let data = try? JSONEncoder().encode(installedMacApps) {
            defaults.set(data, forKey: Self.installedMacAppsKey)
        }
    }

    private func persistApps() {
        guard let data = try? JSONEncoder().encode(knownApps) else { return }
        defaults.set(data, forKey: appsKey)
    }

    private func persistDisabled() {
        defaults.set(Array(disabledAppIds), forKey: disabledKey)
    }

    private static func loadApps(defaults: UserDefaults) -> [NotificationMirrorApp] {
        guard
            let data = defaults.data(forKey: appsKey),
            let decoded = try? JSONDecoder().decode([NotificationMirrorApp].self, from: data)
        else { return [] }
        return decoded
    }

    private static func loadDisabled(defaults: UserDefaults) -> Set<String> {
        guard let array = defaults.array(forKey: disabledKey) as? [String] else { return [] }
        return Set(array)
    }

    private static func loadInstalledMacApps(defaults: UserDefaults) -> [InstalledMacApplication] {
        guard let data = defaults.data(forKey: installedMacAppsKey),
              let apps = try? JSONDecoder().decode([InstalledMacApplication].self, from: data) else { return [] }
        return apps
    }

    nonisolated private static func scanInstalledMacApplications() -> [InstalledMacApplication] {
        let roots = [
            URL(fileURLWithPath: "/Applications", isDirectory: true),
            URL(fileURLWithPath: "/System/Applications", isDirectory: true),
            FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Applications", isDirectory: true),
        ]
        var byBundleId: [String: InstalledMacApplication] = [:]
        for root in roots where FileManager.default.fileExists(atPath: root.path) {
            let keys: [URLResourceKey] = [.isDirectoryKey, .isPackageKey]
            let options: FileManager.DirectoryEnumerationOptions = [.skipsHiddenFiles, .skipsPackageDescendants]
            guard let enumerator = FileManager.default.enumerator(
                at: root,
                includingPropertiesForKeys: keys,
                options: options
            ) else { continue }
            for case let url as URL in enumerator where url.pathExtension.caseInsensitiveCompare("app") == .orderedSame {
                if let app = application(at: url) { byBundleId[app.bundleIdentifier] = app }
            }
        }
        return byBundleId.values.sorted { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }
    }

    nonisolated private static func application(at url: URL) -> InstalledMacApplication? {
        guard let bundle = Bundle(url: url), let bundleIdentifier = bundle.bundleIdentifier else { return nil }
        let name = (bundle.object(forInfoDictionaryKey: "CFBundleDisplayName") as? String)
            ?? (bundle.object(forInfoDictionaryKey: "CFBundleName") as? String)
            ?? url.deletingPathExtension().lastPathComponent
        return InstalledMacApplication(bundleIdentifier: bundleIdentifier, name: name, bundleURL: url)
    }

    static func matchAndroidApp(
        appId: String,
        appName: String,
        in installedApps: [InstalledMacApplication]
    ) -> InstalledMacApplication? {
        let knownBundleIds = knownBundleMappings[appId] ?? []
        if let exact = installedApps.first(where: { knownBundleIds.contains($0.bundleIdentifier) }) { return exact }
        let androidName = normalizedName(appName)
        guard !androidName.isEmpty else { return nil }
        return installedApps.first { normalizedName($0.name) == androidName }
    }

    private static func normalizedName(_ value: String) -> String {
        value.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: .current)
            .unicodeScalars
            .filter(CharacterSet.alphanumerics.contains)
            .map(String.init)
            .joined()
    }

    private static let knownBundleMappings: [String: Set<String>] = [
        "com.discord": ["com.hnc.Discord", "com.discord.Discord"],
        "com.facebook.orca": ["com.facebook.archon"],
        "com.google.android.gm": ["com.google.Gmail"],
        "com.microsoft.office.outlook": ["com.microsoft.Outlook"],
        "com.Slack": ["com.tinyspeck.slackmacgap"],
        "com.telegram.messenger": ["org.telegram.desktop", "ru.keepcoder.Telegram"],
        "org.telegram.messenger": ["org.telegram.desktop", "ru.keepcoder.Telegram"],
        "com.whatsapp": ["net.whatsapp.WhatsApp"],
        "org.thoughtcrime.securesms": ["org.whispersystems.signal-desktop"],
    ]
}

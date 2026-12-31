import Foundation

enum CalendarSyncInterval {
    static let defaultMinutes = 5
    static let allowedMinutes = [1, 5, 15, 30, 60]

    static func sanitize(_ minutes: Int?) -> Int {
        guard let minutes, allowedMinutes.contains(minutes) else { return defaultMinutes }
        return minutes
    }
}

struct PeerSettingsSnapshot: Codable, Equatable {
    let historyLimit: Int
    let clipboardSyncEnabled: Bool
    let notificationsEnabled: Bool
    let disabledNotificationAppIds: Set<String>
    let transportPriority: [String]
    let autoHotspotWhenNoLan: Bool
    let cloudFallbackEnabled: Bool
    let calendarSyncEnabled: Bool
    let reminderSyncEnabled: Bool
    let calendarSyncIntervalMinutes: Int
    let androidMicrophoneEnabled: Bool
    let mediaImportEnabled: Bool
    let mediaImportMode: String
    let mediaImportSince: Int64
    let oneTimeCodeEnabled: Bool

    init(
        historyLimit: Int,
        clipboardSyncEnabled: Bool,
        notificationsEnabled: Bool,
        disabledNotificationAppIds: Set<String>,
        transportPriority: [String] = TransportPriority.default,
        autoHotspotWhenNoLan: Bool = false,
        cloudFallbackEnabled: Bool = true,
        calendarSyncEnabled: Bool = false,
        reminderSyncEnabled: Bool = false,
        calendarSyncIntervalMinutes: Int = CalendarSyncInterval.defaultMinutes,
        androidMicrophoneEnabled: Bool = false,
        mediaImportEnabled: Bool = false,
        mediaImportMode: String = "new",
        mediaImportSince: Int64 = 0,
        oneTimeCodeEnabled: Bool = false
    ) {
        self.historyLimit = historyLimit
        self.clipboardSyncEnabled = clipboardSyncEnabled
        self.notificationsEnabled = notificationsEnabled
        self.disabledNotificationAppIds = disabledNotificationAppIds
        self.transportPriority = TransportPriority.normalize(transportPriority)
        self.autoHotspotWhenNoLan = autoHotspotWhenNoLan
        self.cloudFallbackEnabled = cloudFallbackEnabled
        self.calendarSyncEnabled = calendarSyncEnabled
        self.reminderSyncEnabled = reminderSyncEnabled
        self.calendarSyncIntervalMinutes = CalendarSyncInterval.sanitize(calendarSyncIntervalMinutes)
        self.androidMicrophoneEnabled = androidMicrophoneEnabled
        self.mediaImportEnabled = mediaImportEnabled
        self.mediaImportMode = mediaImportMode == "all" ? "all" : "new"
        self.mediaImportSince = max(0, mediaImportSince)
        self.oneTimeCodeEnabled = oneTimeCodeEnabled
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        historyLimit = try container.decode(Int.self, forKey: .historyLimit)
        clipboardSyncEnabled = try container.decode(Bool.self, forKey: .clipboardSyncEnabled)
        notificationsEnabled = try container.decode(Bool.self, forKey: .notificationsEnabled)
        disabledNotificationAppIds = try container.decode(Set<String>.self, forKey: .disabledNotificationAppIds)
        let storedOrder = try container.decodeIfPresent([String].self, forKey: .transportPriority)
        transportPriority = TransportPriority.normalize(storedOrder ?? TransportPriority.default)
        autoHotspotWhenNoLan = try container.decodeIfPresent(Bool.self, forKey: .autoHotspotWhenNoLan) ?? false
        cloudFallbackEnabled = try container.decodeIfPresent(Bool.self, forKey: .cloudFallbackEnabled) ?? true
        calendarSyncEnabled = try container.decodeIfPresent(Bool.self, forKey: .calendarSyncEnabled) ?? false
        reminderSyncEnabled = try container.decodeIfPresent(Bool.self, forKey: .reminderSyncEnabled) ?? false
        calendarSyncIntervalMinutes = CalendarSyncInterval.sanitize(
            try container.decodeIfPresent(Int.self, forKey: .calendarSyncIntervalMinutes)
        )
        androidMicrophoneEnabled =
            try container.decodeIfPresent(Bool.self, forKey: .androidMicrophoneEnabled) ?? false
        mediaImportEnabled = try container.decodeIfPresent(Bool.self, forKey: .mediaImportEnabled) ?? false
        mediaImportMode = try container.decodeIfPresent(String.self, forKey: .mediaImportMode) == "all" ? "all" : "new"
        mediaImportSince = max(0, try container.decodeIfPresent(Int64.self, forKey: .mediaImportSince) ?? 0)
        oneTimeCodeEnabled = try container.decodeIfPresent(Bool.self, forKey: .oneTimeCodeEnabled) ?? false
    }
}

private struct VersionedPeerSettings: Codable {
    let snapshot: PeerSettingsSnapshot
    let updatedAt: Int64
    let originDeviceId: String
}

final class PeerSettingsVersionStore {
    private static let key = "skeinlink.peerSettings.versioned.v1"
    private let defaults: UserDefaults

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
    }

    func outgoingMessage(snapshot: PeerSettingsSnapshot, localOriginDeviceId: String, relay: RelaySetting? = nil) -> Message {
        var record = load()
        if record?.snapshot != snapshot {
            let previous = record?.updatedAt ?? 0
            let now = Int64(Date().timeIntervalSince1970 * 1_000)
            record = VersionedPeerSettings(
                snapshot: snapshot,
                updatedAt: max(now, previous + 1),
                originDeviceId: localOriginDeviceId
            )
            save(record!)
        }
        let current = record ?? VersionedPeerSettings(
            snapshot: snapshot,
            updatedAt: Int64(Date().timeIntervalSince1970 * 1_000),
            originDeviceId: localOriginDeviceId
        )
        if record == nil { save(current) }
        return .syncSettings(
            historyLimit: current.snapshot.historyLimit,
            clipboardSyncEnabled: current.snapshot.clipboardSyncEnabled,
            notificationsEnabled: current.snapshot.notificationsEnabled,
            disabledNotificationAppIds: current.snapshot.disabledNotificationAppIds.sorted(),
            updatedAt: current.updatedAt,
            originDeviceId: current.originDeviceId,
            transportPriority: current.snapshot.transportPriority,
            autoHotspotWhenNoLan: current.snapshot.autoHotspotWhenNoLan,
            cloudFallbackEnabled: current.snapshot.cloudFallbackEnabled,
            calendarSyncEnabled: current.snapshot.calendarSyncEnabled,
            reminderSyncEnabled: current.snapshot.reminderSyncEnabled,
            calendarSyncIntervalMinutes: current.snapshot.calendarSyncIntervalMinutes,
            androidMicrophoneEnabled: current.snapshot.androidMicrophoneEnabled,
            androidMicrophoneError: nil,
            mediaImportEnabled: current.snapshot.mediaImportEnabled,
            mediaImportMode: current.snapshot.mediaImportMode,
            mediaImportSince: current.snapshot.mediaImportSince,
            oneTimeCodeEnabled: current.snapshot.oneTimeCodeEnabled,
            relayAddress: relay?.address,
            relayUpdatedAt: relay?.updatedAt
        )
    }

    func shouldApply(updatedAt: Int64, originDeviceId: String) -> Bool {
        guard let current = load() else { return true }
        return updatedAt > current.updatedAt
            || (updatedAt == current.updatedAt && originDeviceId > current.originDeviceId)
    }

    func recordRemote(snapshot: PeerSettingsSnapshot, updatedAt: Int64, originDeviceId: String) {
        save(VersionedPeerSettings(snapshot: snapshot, updatedAt: updatedAt, originDeviceId: originDeviceId))
    }

    private func load() -> VersionedPeerSettings? {
        guard let data = defaults.data(forKey: Self.key) else { return nil }
        return try? JSONDecoder().decode(VersionedPeerSettings.self, from: data)
    }

    private func save(_ settings: VersionedPeerSettings) {
        guard let data = try? JSONEncoder().encode(settings) else { return }
        defaults.set(data, forKey: Self.key)
    }
}

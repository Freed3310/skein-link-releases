import Foundation

enum TransportPriority {
    static let lan = "lan"
    static let hotspot = "hotspot"
    static let usb = "usb"
    static let ble = "ble"
    static let cloud = "cloud"

    static func displayName(for id: String) -> String {
        switch id {
        case lan, cloud: "INTERNET"
        default: id.uppercased()
        }
    }

    static let `default`: [String] = [usb, lan, cloud, ble]

    static let legacyDefault: [String] = [lan, usb, ble, hotspot]

    static func migrateDefault(_ stored: [String]) -> [String] {
        stored == legacyDefault ? `default` : normalize(stored)
    }
    static let all: Set<String> = Set(`default` + [hotspot])

    static func normalize(_ order: [String]) -> [String] {
        var visible: [String] = []
        for id in order where all.contains(id) {
            let displayId = id == cloud ? lan : id
            guard displayId != hotspot, !visible.contains(displayId) else { continue }
            visible.append(displayId)
        }
        for id in [usb, lan, ble] where !visible.contains(id) {
            visible.append(id)
        }
        return visible.flatMap { $0 == lan ? [lan, cloud] : [$0] }
    }

    static func visibleOrder(_ order: [String]) -> [String] {
        normalize(order).filter { $0 != cloud }
    }

    static func asksAboutAutoHotspot(_: [String]) -> Bool { false }

    static func fromLegacyPreference(_ raw: String?) -> [String] {
        raw == "bluetoothOnly" ? normalize([ble, lan, usb]) : `default`
    }
}

func selectedTransportId(order: [String], connected: Set<String>) -> String? {
    TransportPriority.normalize(order).first(where: connected.contains)
}

func selectedBulkTransportId(order: [String], connected: Set<String>) -> String? {
    guard let selected = selectedTransportId(order: order, connected: connected),
          selected != TransportPriority.ble
    else { return nil }
    return selected
}

func fallbackTrafficCanSupersedeLan(
    _ sourceTransportId: String?,
    lastLanActivity: Date?,
    now: Date,
    lanSilenceThreshold: TimeInterval
) -> Bool {
    guard let sourceTransportId,
          [TransportPriority.cloud, TransportPriority.ble, TransportPriority.usb].contains(sourceTransportId)
    else { return false }
    guard let lastLanActivity else { return sourceTransportId == TransportPriority.cloud }
    return now.timeIntervalSince(lastLanActivity) >= lanSilenceThreshold
}

func shouldRevalidateBleSidecar(
    previousTransportId: String?,
    selectedTransportId: String?,
    lastActivity: Date?,
    now: Date,
    silenceThreshold: TimeInterval
) -> Bool {
    guard
        previousTransportId != TransportPriority.ble,
        selectedTransportId == TransportPriority.ble,
        let lastActivity
    else { return false }
    return now.timeIntervalSince(lastActivity) >= silenceThreshold
}

@MainActor
final class TransportPriorityStore: ObservableObject {
    private static let orderKey = "skeinlink.transportPriority.v1"
    private static let autoHotspotKey = "skeinlink.autoHotspotWhenNoLan.v1"
    private static let cloudFallbackKey = "skeinlink.cloudFallbackEnabled.v1"
    private static let relaySettingKey = "skeinlink.relaySetting.v1"
    private static let legacyKey = "skeinlink.transportPreference.v1"

    private static let migratedKey = "skeinlink.transportPriority.migratedUsbFirst.v1"

    @Published private(set) var order: [String]
    @Published private(set) var autoHotspotWhenNoLan: Bool
    @Published private(set) var cloudFallbackEnabled: Bool
    @Published private(set) var relaySetting: RelaySetting?
    var relayAddress: String? { relaySetting?.address }

    private let defaults: UserDefaults
    var onSettingsChanged: (() -> Void)?

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        let resolved: [String]
        let needsPersist: Bool
        if let stored = defaults.stringArray(forKey: Self.orderKey) {
            if defaults.bool(forKey: Self.migratedKey) {
                resolved = TransportPriority.normalize(stored)
                needsPersist = false
            } else {
                resolved = TransportPriority.migrateDefault(stored)
                needsPersist = true
                defaults.set(true, forKey: Self.migratedKey)
            }
        } else {
            resolved = TransportPriority.fromLegacyPreference(defaults.string(forKey: Self.legacyKey))
            needsPersist = true
            defaults.set(true, forKey: Self.migratedKey)
        }
        order = resolved
        cloudFallbackEnabled = defaults.object(forKey: Self.cloudFallbackKey) as? Bool ?? true
        relaySetting = defaults.data(forKey: Self.relaySettingKey).flatMap {
            try? JSONDecoder().decode(RelaySetting.self, from: $0)
        }
        autoHotspotWhenNoLan = false
        if defaults.bool(forKey: Self.autoHotspotKey) {
            defaults.set(false, forKey: Self.autoHotspotKey)
        }
        if needsPersist { defaults.set(resolved, forKey: Self.orderKey) }
    }

    @Published private(set) var hotspotHintDismissed = false

    func dismissHotspotHint() {
        hotspotHintDismissed = true
    }

    var asksAboutAutoHotspot: Bool { TransportPriority.asksAboutAutoHotspot(order) }

    func setOrder(_ newOrder: [String]) {
        let normalized = TransportPriority.normalize(newOrder)
        guard normalized != order else { return }
        order = normalized
        defaults.set(order, forKey: Self.orderKey)
        if !asksAboutAutoHotspot, autoHotspotWhenNoLan {
            autoHotspotWhenNoLan = false
            defaults.set(false, forKey: Self.autoHotspotKey)
        }
        onSettingsChanged?()
    }

    func setAutoHotspot(_: Bool) {
        let supportedValue = false
        guard supportedValue != autoHotspotWhenNoLan else { return }
        autoHotspotWhenNoLan = supportedValue
        defaults.set(supportedValue, forKey: Self.autoHotspotKey)
        onSettingsChanged?()
    }

    func setRelayAddress(_ address: String?, enableFallback: Bool = false) {
        guard let address, let normalized = CloudRelayConfiguration.normalizedAddress(address),
              normalized != relayAddress else { return }
        let now = Int64(Date().timeIntervalSince1970 * 1_000)
        saveRelay(RelaySetting(address: normalized, updatedAt: max(now, (relaySetting?.updatedAt ?? 0) + 1)))
        if enableFallback && !normalized.isEmpty {
            cloudFallbackEnabled = true
            defaults.set(true, forKey: Self.cloudFallbackKey)
        }
        onSettingsChanged?()
    }

    func applyRemoteRelay(address: String?, updatedAt: Int64?) -> Bool {
        guard let incoming = RelaySetting.receive(address: address, updatedAt: updatedAt, current: relaySetting)
        else { return false }
        let changed = incoming.address != relayAddress
        saveRelay(incoming)
        return changed
    }

    private func saveRelay(_ setting: RelaySetting) {
        guard let encoded = try? JSONEncoder().encode(setting) else { return }
        defaults.set(encoded, forKey: Self.relaySettingKey)
        relaySetting = setting
    }

    func setCloudFallbackEnabled(_ enabled: Bool) {
        guard enabled != cloudFallbackEnabled else { return }
        cloudFallbackEnabled = enabled
        defaults.set(enabled, forKey: Self.cloudFallbackKey)
        onSettingsChanged?()
    }

    func prefers(_ first: String, over second: String) -> Bool {
        let normalized = TransportPriority.normalize(order)
        guard
            let a = normalized.firstIndex(of: first),
            let b = normalized.firstIndex(of: second)
        else { return true }
        return a < b
    }

    func move(fromOffsets source: IndexSet, toOffset destination: Int) {
        var updated = order
        updated.move(fromOffsets: source, toOffset: destination)
        setOrder(updated)
    }
}

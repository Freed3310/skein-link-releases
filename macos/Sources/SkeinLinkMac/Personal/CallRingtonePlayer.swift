import AppKit

@MainActor
final class CallRingtoneSettings: ObservableObject {
    static let key = "skeinlink.call.playRingtone.v1"
    private static let customPathKey = "skeinlink.call.customRingtonePath.v1"
    private static let showWidgetKey = "skeinlink.call.showActiveWidget.v1"
    private static let respectDoNotDisturbKey = "skeinlink.call.respectDoNotDisturb.v1"
    @Published var isEnabled: Bool {
        didSet { defaults.set(isEnabled, forKey: Self.key) }
    }
    @Published private(set) var customRingtonePath: String?
    @Published var showsActiveCallWidget: Bool {
        didSet { defaults.set(showsActiveCallWidget, forKey: Self.showWidgetKey) }
    }
    @Published var respectsDoNotDisturb: Bool {
        didSet { defaults.set(respectsDoNotDisturb, forKey: Self.respectDoNotDisturbKey) }
    }
    private let defaults: UserDefaults

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        isEnabled = defaults.object(forKey: Self.key) as? Bool ?? true
        customRingtonePath = defaults.string(forKey: Self.customPathKey)
        showsActiveCallWidget = defaults.object(forKey: Self.showWidgetKey) as? Bool ?? true
        respectsDoNotDisturb = defaults.object(forKey: Self.respectDoNotDisturbKey) as? Bool ?? false
    }

    var customRingtoneURL: URL? {
        customRingtonePath.map { URL(fileURLWithPath: $0) }
    }

    var customRingtoneName: String? { customRingtoneURL?.lastPathComponent }

    func selectCustomRingtone(_ url: URL) {
        customRingtonePath = url.path
        defaults.set(url.path, forKey: Self.customPathKey)
    }

    func clearCustomRingtone() {
        customRingtonePath = nil
        defaults.removeObject(forKey: Self.customPathKey)
    }
}

@MainActor
final class CallRingtonePlayer {
    private var sound: NSSound?
    private var currentURL: URL?

    func start(customURL: URL?) {
        if sound?.isPlaying == true, currentURL == customURL { return }
        let desiredSound = customURL.flatMap { NSSound(contentsOf: $0, byReference: true) }
            ?? NSSound(named: "Submarine")
        sound?.stop()
        sound = desiredSound
        currentURL = customURL
        sound?.loops = true
        sound?.play()
    }

    func stop() {
        sound?.stop()
        sound = nil
        currentURL = nil
    }
}

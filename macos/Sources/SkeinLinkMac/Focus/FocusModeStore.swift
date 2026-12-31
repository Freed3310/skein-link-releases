import Combine
import Foundation

enum FocusDuration: String, CaseIterable, Codable {
    case fifteenMinutes, thirtyMinutes, oneHour, twoHours, untilTurnedOff

    var minutes: Int? {
        switch self {
        case .fifteenMinutes: 15
        case .thirtyMinutes: 30
        case .oneHour: 60
        case .twoHours: 120
        case .untilTurnedOff: nil
        }
    }

    var titleKey: String {
        switch self {
        case .fifteenMinutes: "15 minutes"
        case .thirtyMinutes: "30 minutes"
        case .oneHour: "60 minutes"
        case .twoHours: "120 minutes"
        case .untilTurnedOff: "Until turned off"
        }
    }
}

@MainActor
final class FocusModeStore: ObservableObject {
    private struct SavedState: Codable {
        var active: Bool
        var expiresAt: Date?
        var duration: FocusDuration
        var lastEndedAt: Int64?
        var requiresFreshClipboard: Bool
    }

    @Published private(set) var isActive = false
    @Published private(set) var expiresAt: Date?
    @Published private(set) var selectedDuration: FocusDuration = .thirtyMinutes
    @Published private(set) var currentDate: Date
    private(set) var generation: UInt64 = 0
    private(set) var lastEndedAt: Int64?
    private var requiresFreshClipboard = false
    private let defaults: UserDefaults
    private let clock: () -> Date
    private let runsTimer: Bool
    private let key = "skeinlink.focus.v1"
    private var timer: Timer?
    var onStateChange: (() -> Void)?

    init(defaults: UserDefaults = .standard, clock: @escaping () -> Date = Date.init, runsTimer: Bool = true) {
        self.defaults = defaults
        self.clock = clock
        self.runsTimer = runsTimer
        currentDate = clock()
        if let data = defaults.data(forKey: key), let saved = try? JSONDecoder().decode(SavedState.self, from: data) {
            isActive = saved.active
            expiresAt = saved.expiresAt
            selectedDuration = saved.duration
            lastEndedAt = saved.lastEndedAt
            requiresFreshClipboard = saved.requiresFreshClipboard
        }
        refresh()
        updateTimer()
    }

    deinit { timer?.invalidate() }

    var allowsClipboardSnapshot: Bool { !isActive && !requiresFreshClipboard }

    var remainingText: String {
        guard let expiresAt else { return "" }
        let seconds = max(0, Int(ceil(expiresAt.timeIntervalSince(currentDate))))
        return String(format: "%02d:%02d", seconds / 60, seconds % 60)
    }

    func start(_ duration: FocusDuration? = nil) {
        let chosen = duration ?? selectedDuration
        currentDate = clock()
        selectedDuration = chosen
        expiresAt = chosen.minutes.map { currentDate.addingTimeInterval(TimeInterval($0 * 60)) }
        isActive = true
        requiresFreshClipboard = true
        generation &+= 1
        save()
        updateTimer()
        onStateChange?()
    }

    func stop() {
        guard isActive else { return }
        finish(at: clock())
    }

    func refresh() {
        let now = clock()
        if currentDate != now { currentDate = now }
        if isActive, let expiresAt, expiresAt <= now { finish(at: expiresAt) }
    }

    func acceptsRemoteEvent(timestamp: Int64) -> Bool {
        refresh()
        return !isActive && (timestamp <= 0 || lastEndedAt == nil || timestamp > lastEndedAt!)
    }

    func acceptsLocalChange(generation token: UInt64) -> Bool {
        refresh()
        guard !isActive, token == generation else { return false }
        if requiresFreshClipboard {
            requiresFreshClipboard = false
            save()
        }
        return true
    }

    private func finish(at date: Date) {
        lastEndedAt = max(lastEndedAt ?? 0, Int64(date.timeIntervalSince1970 * 1_000))
        expiresAt = nil
        isActive = false
        generation &+= 1
        save()
        updateTimer()
        onStateChange?()
    }

    private func updateTimer() {
        timer?.invalidate()
        timer = nil
        guard runsTimer, isActive, expiresAt != nil else { return }
        let timer = Timer(timeInterval: 1, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.refresh() }
        }
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
    }

    private func save() {
        let state = SavedState(
            active: isActive, expiresAt: expiresAt, duration: selectedDuration,
            lastEndedAt: lastEndedAt, requiresFreshClipboard: requiresFreshClipboard
        )
        if let data = try? JSONEncoder().encode(state) { defaults.set(data, forKey: key) }
    }
}

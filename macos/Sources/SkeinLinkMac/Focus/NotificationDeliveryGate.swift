import Foundation

final class NotificationDeliveryGate: @unchecked Sendable {
    struct Token: Equatable { let generation: UInt64 }
    private let lock = NSRecursiveLock()
    private var generation: UInt64 = 0
    private var paused = false
    private var expiresAt: Date?

    func setFocus(active: Bool, expiresAt: Date?) {
        lock.lock()
        defer { lock.unlock() }
        generation &+= 1
        paused = active
        self.expiresAt = expiresAt
    }

    func token(now: Date = Date()) -> Token? {
        lock.lock()
        defer { lock.unlock() }
        return isPaused(now: now) ? nil : Token(generation: generation)
    }

    func allows(_ token: Token, now: Date = Date()) -> Bool {
        lock.lock()
        defer { lock.unlock() }
        return token.generation == generation && !isPaused(now: now)
    }

    func performIfAllowed(_ token: Token, _ action: () -> Void) {
        lock.lock()
        defer { lock.unlock() }
        guard token.generation == generation, !isPaused(now: Date()) else { return }
        action()
    }

    private func isPaused(now: Date) -> Bool {
        paused && (expiresAt == nil || expiresAt! > now)
    }
}

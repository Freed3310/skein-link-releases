import Foundation

final class ConnectionRetryWait: @unchecked Sendable {
    struct Ticket: Equatable {
        let session: UInt64
        let revision: UInt64
    }

    enum Outcome: Equatable { case elapsed, signalled, stopped }

    private let condition = NSCondition()
    private var session: UInt64 = 0
    private var revision: UInt64 = 0
    private var running = false

    func start() -> UInt64? {
        condition.lock()
        defer { condition.unlock() }
        guard !running else { return nil }
        session &+= 1
        running = true
        condition.broadcast()
        return session
    }

    func stop() {
        condition.lock()
        running = false
        condition.broadcast()
        condition.unlock()
    }

    func wake() {
        condition.lock()
        revision &+= 1
        condition.broadcast()
        condition.unlock()
    }

    func ticket(for session: UInt64) -> Ticket? {
        condition.lock()
        defer { condition.unlock() }
        return running && self.session == session ? Ticket(session: session, revision: revision) : nil
    }

    func wait(after ticket: Ticket, seconds: TimeInterval) -> Outcome {
        condition.lock()
        defer { condition.unlock() }
        let deadline = Date().addingTimeInterval(seconds)
        while running, session == ticket.session, revision == ticket.revision {
            if !condition.wait(until: deadline) { break }
        }
        guard running, session == ticket.session else { return .stopped }
        return revision != ticket.revision ? .signalled : .elapsed
    }
}

struct ConnectionRetryBackoff {
    let initial: TimeInterval
    let maximum: TimeInterval
    private var next: TimeInterval

    init(initial: TimeInterval, maximum: TimeInterval) {
        self.initial = initial
        self.maximum = maximum
        next = initial
    }

    mutating func delay() -> TimeInterval {
        let delay = next
        next = min(maximum, next * 2)
        return delay
    }

    mutating func reset() { next = initial }
}

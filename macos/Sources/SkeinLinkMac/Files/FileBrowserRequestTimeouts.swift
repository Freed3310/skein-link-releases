import Foundation
import OSLog

@MainActor
final class FileBrowserRequestTimeouts {
    struct Ticket: Equatable {
        let requestID: String
        fileprivate let token: UUID
        fileprivate let generation: UInt64
    }

    private struct Pending {
        let ticket: Ticket
        var timer: Task<Void, Never>?
    }

    private var pending: [String: Pending] = [:]
    private(set) var generation: UInt64 = 0
    private let sleep: (UInt64) async throws -> Void
    private let logger = Logger(subsystem: "com.skeinlink.mac", category: "FileBrowserRequests")

    init(sleep: @escaping (UInt64) async throws -> Void = { try await Task.sleep(nanoseconds: $0) }) {
        self.sleep = sleep
    }

    deinit {
        for entry in pending.values { entry.timer?.cancel() }
    }

    var pendingCount: Int { pending.count }
    var timerCount: Int { pending.values.filter { $0.timer != nil }.count }

    @discardableResult
    func send(
        requestID: String,
        timeoutNanoseconds: UInt64,
        operation: @escaping () async throws -> Void,
        onTimeout: @escaping () -> Void,
        onFailure: @escaping (Error) -> Void
    ) -> Ticket {
        let ticket = register(requestID: requestID)
        Task { [weak self] in
            guard self?.contains(ticket) == true else { return }
            do {
                try await operation()
                self?.arm(ticket, timeoutNanoseconds: timeoutNanoseconds, onTimeout: onTimeout)
            } catch {
                guard self?.finish(ticket) == true, !(error is CancellationError) else { return }
                onFailure(error)
            }
        }
        return ticket
    }

    func register(requestID: String) -> Ticket {
        finish(requestID: requestID)
        let ticket = Ticket(requestID: requestID, token: UUID(), generation: generation)
        pending[requestID] = Pending(ticket: ticket)
        trace("registered", requestID: requestID)
        return ticket
    }

    func contains(_ ticket: Ticket) -> Bool {
        ticket.generation == generation && pending[ticket.requestID]?.ticket == ticket
    }

    func arm(_ ticket: Ticket, timeoutNanoseconds: UInt64, onTimeout: @escaping () -> Void) {
        guard contains(ticket), pending[ticket.requestID]?.timer == nil else { return }
        let sleep = sleep
        pending[ticket.requestID]?.timer = Task { [weak self] in
            do { try await sleep(timeoutNanoseconds) } catch { return }
            guard self?.finish(ticket) == true else { return }
            onTimeout()
        }
        trace("armed", requestID: ticket.requestID)
    }

    @discardableResult
    func finish(requestID: String) -> Bool {
        guard let ticket = pending[requestID]?.ticket else { return false }
        return finish(ticket)
    }

    @discardableResult
    func finish(_ ticket: Ticket) -> Bool {
        guard contains(ticket), let entry = pending.removeValue(forKey: ticket.requestID) else { return false }
        entry.timer?.cancel()
        trace("finished", requestID: ticket.requestID)
        return true
    }

    func invalidate() {
        generation &+= 1
        let entries = pending.values
        pending.removeAll()
        for entry in entries { entry.timer?.cancel() }
        trace("invalidated", requestID: "")
    }

    private func trace(_ event: String, requestID: String) {
        logger.debug("\(event, privacy: .public) request=\(requestID, privacy: .public) pending=\(self.pendingCount) timers=\(self.timerCount) generation=\(self.generation)")
    }
}

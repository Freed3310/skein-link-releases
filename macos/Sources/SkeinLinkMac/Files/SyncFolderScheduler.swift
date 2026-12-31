import Foundation
import OSLog

enum SyncFolderCheckResult {
    case unchanged
    case awaitingTransfer
    case retry(after: TimeInterval)
    case failed
}

@MainActor
final class SyncFolderScheduler {
    struct Timing {
        var coalesce: TimeInterval = 0.4
        var safetyInitial: TimeInterval = 60
        var safetyMaximum: TimeInterval = 300
        var repairInitial: TimeInterval = 15
        var repairMaximum: TimeInterval = 60
    }

    typealias ObserverFactory = (URL, @escaping (SyncFolderEvent) -> Void) -> SyncFolderObserving?

    private let directory: URL
    private let timing: Timing
    private let observe: ObserverFactory
    private let check: () async -> SyncFolderCheckResult
    private var observer: SyncFolderObserving?
    private var work: Task<Void, Never>?
    private var scheduled: Task<Void, Never>?
    private var scheduledAt: Date?
    private var stopped = false
    private var dirty = false
    private var observationRevision = 0
    private var idleDelay: ConnectionRetryBackoff
    private var repairDelay: ConnectionRetryBackoff
    private let logger = Logger(subsystem: "com.skeinlink.mac", category: "SyncFolder")

    init(
        directory: URL,
        timing: Timing = Timing(),
        observe: @escaping ObserverFactory = { SyncFolderWatcher(directory: $0, onEvent: $1) },
        check: @escaping () async -> SyncFolderCheckResult
    ) {
        self.directory = directory
        self.timing = timing
        self.observe = observe
        self.check = check
        idleDelay = ConnectionRetryBackoff(initial: timing.safetyInitial, maximum: timing.safetyMaximum)
        repairDelay = ConnectionRetryBackoff(initial: timing.repairInitial, maximum: timing.repairMaximum)
    }

    func start() { schedule(after: 0) }

    func requestCheck() {
        guard !stopped else { return }
        dirty = true
        idleDelay.reset()
        repairDelay.reset()
        if work == nil { schedule(after: timing.coalesce) }
    }

    func stop() {
        stopped = true
        scheduled?.cancel()
        scheduled = nil
        scheduledAt = nil
        work?.cancel()
        work = nil
        observationRevision += 1
        observer?.stop()
        observer = nil
    }

    private func ensureObservation() {
        guard observer == nil else { return }
        observationRevision += 1
        let revision = observationRevision
        observer = observe(directory) { [weak self] event in
            Task { @MainActor [weak self] in
                guard let self, !self.stopped, self.observationRevision == revision else { return }
                if case .invalidated = event {
                    self.observer?.stop()
                    self.observer = nil
                    self.observationRevision += 1
                }
                self.requestCheck()
            }
        }
        if observer == nil {
            logger.debug("Folder observation unavailable; scheduled repair and safety scan")
        }
    }

    private func schedule(after seconds: TimeInterval) {
        guard !stopped else { return }
        let deadline = Date().addingTimeInterval(seconds)
        if let scheduledAt, scheduledAt <= deadline { return }
        scheduled?.cancel()
        scheduledAt = deadline
        scheduled = Task { [weak self] in
            do { try await Task.sleep(for: .seconds(seconds)) } catch { return }
            guard let self, !self.stopped else { return }
            self.scheduled = nil
            self.scheduledAt = nil
            self.beginCheck()
        }
    }

    private func beginCheck() {
        guard !stopped, work == nil else { return }
        ensureObservation()
        dirty = false
        work = Task { [weak self] in
            guard let self else { return }
            let result = await self.check()
            guard !self.stopped else { return }
            self.work = nil
            if self.dirty { self.schedule(after: self.timing.coalesce); return }
            switch result {
            case .unchanged, .awaitingTransfer:
                self.schedule(after: self.observer == nil ? self.repairDelay.delay() : self.idleDelay.delay())
            case let .retry(after: delay): self.schedule(after: delay)
            case .failed: self.schedule(after: self.repairDelay.delay())
            }
        }
    }
}

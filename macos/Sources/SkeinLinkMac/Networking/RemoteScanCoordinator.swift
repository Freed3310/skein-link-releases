import Foundation
import OSLog

@MainActor
final class RemoteScanCoordinator {
    private let remoteScanLogger = Logger(subsystem: "com.skeinlink.mac", category: "RemoteScan")
    private var pendingRemoteScanRequestId: String?
    private var pendingRemoteScanExpiresAt: Int64 = 0
    private var remoteScanTimeoutTask: Task<Void, Never>?
    private var isRemoteScanPending = false { didSet { onPending(isRemoteScanPending) } }
    private let sendControl: (Message) -> Void
    private let onPending: (Bool) -> Void
    private let onCard: (RemoteScanCard?) -> Void
    private let onError: (String) -> Void
    private let now: () -> Date
    private let sleep: (UInt64) async throws -> Void

    init(sendControl: @escaping (Message) -> Void, onPending: @escaping (Bool) -> Void,
         onCard: @escaping (RemoteScanCard?) -> Void, onError: @escaping (String) -> Void,
         now: @escaping () -> Date = Date.init,
         sleep: @escaping (UInt64) async throws -> Void = { try await Task.sleep(nanoseconds: $0) }) {
        self.sendControl = sendControl
        self.onPending = onPending
        self.onCard = onCard
        self.onError = onError
        self.now = now
        self.sleep = sleep
    }

    func reset() {
        pendingRemoteScanRequestId = nil
        pendingRemoteScanExpiresAt = 0
        isRemoteScanPending = false
        onCard(nil)
        remoteScanTimeoutTask?.cancel()
        remoteScanTimeoutTask = nil
    }

    func requestRemoteScan() {
        let requestId = UUID().uuidString
        let expiresAt = Int64(now().addingTimeInterval(60).timeIntervalSince1970 * 1_000)
        pendingRemoteScanRequestId = requestId
        pendingRemoteScanExpiresAt = expiresAt
        isRemoteScanPending = true
        onCard(nil)
        remoteScanLogger.info("Sending live remote scan request")
        sendControl(.remoteScanRequest(requestId: requestId, expiresAt: expiresAt))
        remoteScanTimeoutTask?.cancel()
        let sleep = self.sleep
        remoteScanTimeoutTask = Task { [weak self] in
            try? await sleep(60_000_000_000)
            guard let self, self.pendingRemoteScanRequestId == requestId else { return }
            self.pendingRemoteScanRequestId = nil
            self.pendingRemoteScanExpiresAt = 0
            self.isRemoteScanPending = false
            self.onError(String(localized: "Android scanner request expired"))
        }
    }

    func cancelRemoteScan() {
        guard isRemoteScanPending else { return }
        pendingRemoteScanRequestId = nil
        pendingRemoteScanExpiresAt = 0
        remoteScanTimeoutTask?.cancel()
        remoteScanTimeoutTask = nil
        isRemoteScanPending = false
    }

    func acceptResult(requestId: String, kind: String, format: String, value: String, error: String?) {
        let now = Int64(self.now().timeIntervalSince1970 * 1_000)
        guard requestId == pendingRemoteScanRequestId, now <= pendingRemoteScanExpiresAt else { return }
        pendingRemoteScanRequestId = nil
        pendingRemoteScanExpiresAt = 0
        isRemoteScanPending = false
        remoteScanTimeoutTask?.cancel()
        remoteScanTimeoutTask = nil
        if let error, !error.isEmpty {
            remoteScanLogger.error("Remote scan failed: \(error, privacy: .public)")
            switch error {
            case "card_number_unavailable":
                onError(String(localized: "No payment card number was available over NFC"))
            case "nfc_read_failed":
                onError(String(localized: "The NFC card could not be read"))
            default:
                onError(String(localized: "Android could not scan the code"))
            }
        } else if kind == "card_pan" &&
                    (!(12...19).contains(value.count) || !value.utf8.allSatisfy({ (48...57).contains($0) })) {
            onError(String(localized: "Android returned an invalid scan result"))
        } else if !value.isEmpty, value.count <= 16 * 1_024 {
            onCard(RemoteScanCard(
                requestId: requestId,
                kind: kind,
                format: format,
                value: value
            ))
        } else {
            onError(String(localized: "Android returned an invalid scan result"))
        }
    }
}

import Combine
import Foundation
import PDFKit

@MainActor
final class DocumentScanStore: ObservableObject {
    enum Phase: Equatable { case idle, waiting, receiving, ready, failed }
    static let requestTTL: Int64 = 600_000
    @Published private(set) var phase: Phase = .idle { didSet { onStateChange?() } }
    var onStateChange: (() -> Void)?
    @Published private(set) var fileURL: URL?
    @Published private(set) var error: String?
    @Published private(set) var progress: Double = 0
    private(set) var requestID: String?
    private var deadline: Int64 = 0
    private var timeout: Task<Void, Never>?
    private var observation: AnyCancellable?
    private let transfers: FileTransferStore
    private let validatePDF: (URL) -> Bool

    init(transfers: FileTransferStore, validatePDF: @escaping (URL) -> Bool = { url in
        guard let pdf = PDFDocument(url: url) else { return false }
        return (1...50).contains(pdf.pageCount) && !pdf.isLocked
    }) {
        self.transfers = transfers
        self.validatePDF = validatePDF
        observation = transfers.$items.sink { [weak self] items in self?.receive(items) }
    }

    var isActive: Bool { phase == .waiting || phase == .receiving }

    func begin(now: Int64 = Int64(Date().timeIntervalSince1970 * 1_000)) -> Message? {
        guard !isActive else { return nil }
        timeout?.cancel()
        let id = UUID().uuidString.lowercased()
        requestID = id
        deadline = now + Self.requestTTL
        fileURL = nil
        error = nil
        progress = 0
        phase = .waiting
        timeout = Task { [weak self] in
            try? await Task.sleep(nanoseconds: UInt64(Self.requestTTL) * 1_000_000)
            guard !Task.isCancelled, self?.requestID == id else { return }
            self?.fail(String(localized: "The document request expired. Start scanning again."))
        }
        return .remoteScanRequest(requestId: id, expiresAt: deadline, mode: "document")
    }

    @discardableResult
    func acceptResult(requestId: String, kind: String, format: String, value: String, error: String?,
                      now: Int64 = Int64(Date().timeIntervalSince1970 * 1_000)) -> Bool {
        guard requestId == requestID, isActive else { return false }
        guard now <= deadline else {
            fail(String(localized: "The document request expired. Start scanning again."))
            return true
        }
        if let error, !error.isEmpty {
            switch error {
            case "cancelled": reset()
            case "expired": fail(String(localized: "The document request expired. Start scanning again."))
            case "peer_changed": fail(String(localized: "The paired device changed. Start scanning again."))
            default: fail(String(localized: "Android could not scan the document. Update Skein Link on Android and try again."))
            }
        } else if kind == "document", format == "PDF", value == requestId {
            phase = .receiving
            receive(transfers.items)
        } else {
            fail(String(localized: "Android could not scan the document. Update Skein Link on Android and try again."))
        }
        return true
    }

    func showConnectionRequired() {
        guard !isActive else { return }
        fail(String(localized: "Connect over Wi-Fi or USB to receive a scanned PDF."))
    }

    func reset() {
        timeout?.cancel()
        requestID = nil
        fileURL = nil
        error = nil
        progress = 0
        phase = .idle
    }

    private func receive(_ items: [FileTransferItem]) {
        guard isActive, let id = requestID,
              let item = items.first(where: { $0.id == id && $0.direction == .received }) else { return }
        guard item.mimeType == "application/pdf" else {
            fail(String(localized: "Android returned an invalid PDF."))
            return
        }
        if phase == .waiting, Int64(Date().timeIntervalSince1970 * 1_000) > deadline {
            fail(String(localized: "The document request expired. Start scanning again."))
            return
        }
        phase = .receiving
        progress = item.progress
        switch item.state {
        case .completed:
            guard let path = item.localPath, validatePDF(URL(fileURLWithPath: path)) else {
                fail(String(localized: "Android returned an invalid PDF."))
                return
            }
            fileURL = URL(fileURLWithPath: path)
            finish(.ready)
        case .cancelled:
            reset()
        case .failed:
            fail(String(localized: "The PDF transfer failed. Open Files to retry or check the connection."))
        default: break // Waiting/paused transfers remain owned by the durable queue.
        }
    }

    @discardableResult
    func cancel() -> String? {
        guard isActive, let id = requestID else { return nil }
        reset()
        return id
    }

    private func fail(_ text: String) {
        error = text
        finish(.failed)
    }

    private func finish(_ phase: Phase) {
        timeout?.cancel()
        requestID = nil
        self.phase = phase
    }
}

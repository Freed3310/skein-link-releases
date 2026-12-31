import Combine
import Foundation

enum FileTransferDirection: String, Codable {
    case sent
    case received
}

enum FileTransferState: String, Codable {
    case preparing
    case waiting
    case queued
    case inProgress
    case paused
    case completed
    case failed
    case cancelled

    var isUnfinished: Bool { self != .completed && self != .failed && self != .cancelled }
}

struct FileTransferItem: Identifiable, Codable, Equatable {
    let id: String
    let fileName: String
    let mimeType: String
    let sizeBytes: Int64
    let direction: FileTransferDirection
    let peerName: String
    var progress: Double
    var state: FileTransferState
    let timestamp: Date
    var error: String?
    var localPath: String?
    var retainedBytes: Int64? = nil
}

@MainActor
final class FileTransferStore: ObservableObject {
    @Published private(set) var items: [FileTransferItem]

    private let defaults: UserDefaults
    private let key = "skeinlink.fileTransferHistory"
    private let maxItems = 20

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        if let data = defaults.data(forKey: key),
           let decoded = try? JSONDecoder().decode([FileTransferItem].self, from: data) {
            items = decoded.map { item in
                guard item.state.isUnfinished, item.state != .paused else { return item }
                var recoverable = item
                recoverable.state = item.state == .preparing ? .failed : (item.direction == .sent ? .waiting : .paused)
                recoverable.error = nil
                return recoverable
            }
        } else {
            items = []
        }
        persist()
    }

    func clearFinished(ids: Set<String>? = nil) {
        items.removeAll { !$0.state.isUnfinished && (ids?.contains($0.id) ?? true) }
        persist()
    }

    func begin(_ item: FileTransferItem) {
        update(item)
    }

    func activate(id: String) { updateState(id: id, state: .inProgress) }
    func pause(id: String) { updateState(id: id, state: .paused) }
    func resume(id: String) {
        retry(id: id)
        updateState(id: id, state: .inProgress)
    }
    func cancel(id: String) {
        retry(id: id)
        updateState(id: id, state: .cancelled)
    }
    private func retry(id: String) {
        guard let index = items.firstIndex(where: { $0.id == id }),
              items[index].state == .failed, items[index].retainedBytes != nil else { return }
        items[index].state = .waiting
        items[index].error = nil
    }
    func waiting(id: String) {
        guard items.first(where: { $0.id == id })?.state != .paused else { return }
        updateState(id: id, state: .waiting)
    }

    func releaseSource(id: String) {
        guard let index = items.firstIndex(where: { $0.id == id }) else { return }
        items[index].retainedBytes = nil
        persist()
    }

    var queuedBytes: Int64 { items.reduce(0) { $0 + ($1.retainedBytes ?? 0) } }

    func markOutgoingWaiting() {
        for item in items where item.direction == .sent && (item.state == .inProgress || item.state == .queued) {
            waiting(id: item.id)
        }
    }

    func progress(id: String, value: Double) {
        guard let index = items.firstIndex(where: { $0.id == id }) else { return }
        guard items[index].state.isUnfinished else { return }
        var item = items[index]
        item.progress = min(max(value, 0), 1)
        if item.state != .paused {
            item.state = .inProgress
        }
        items[index] = item
    }

    func complete(id: String) {
        guard var item = items.first(where: { $0.id == id }) else { return }
        guard item.state != .cancelled else { return }
        item.progress = 1
        item.state = .completed
        item.error = nil
        update(item)
    }

    func fail(id: String, error: String) {
        guard var item = items.first(where: { $0.id == id }) else { return }
        guard item.state != .cancelled, item.state != .completed else { return }
        item.state = .failed
        item.error = String(error.prefix(160))
        update(item)
    }

    private func update(_ item: FileTransferItem) {
        var terminalCount = 0
        items = ([item] + items.filter { $0.id != item.id }).filter { value in
            if value.state.isUnfinished || value.retainedBytes != nil { return true }
            terminalCount += 1
            return terminalCount <= maxItems
        }
        persist()
    }

    private func updateState(id: String, state: FileTransferState) {
        guard let index = items.firstIndex(where: { $0.id == id }) else { return }
        guard items[index].state != .completed,
              items[index].state != .failed,
              items[index].state != .cancelled else { return }
        items[index].state = state
        if state == .cancelled { items[index].error = "Transfer cancelled" }
        persist()
    }

    private func persist() {
        guard let data = try? JSONEncoder().encode(items) else { return }
        defaults.set(data, forKey: key)
    }
}

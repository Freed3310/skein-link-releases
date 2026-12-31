import Foundation

struct ClipboardSnapshot: Codable, Equatable {
    let text: String?
    let imageData: Data?
    let imageMimeType: String?
    let timestamp: Int64
    let eventId: String
    let originDeviceId: String

    var message: Message {
        if let imageData, let imageMimeType {
            return .clipboardImage(
                data: imageData,
                mimeType: imageMimeType,
                timestamp: timestamp,
                eventId: eventId,
                originDeviceId: originDeviceId
            )
        }
        return .clipboard(
            text: text ?? "",
            timestamp: timestamp,
            eventId: eventId,
            originDeviceId: originDeviceId
        )
    }

    init(text: String, timestamp: Int64, eventId: String, originDeviceId: String) {
        self.text = text
        imageData = nil
        imageMimeType = nil
        self.timestamp = timestamp
        self.eventId = eventId
        self.originDeviceId = originDeviceId
    }

    init(imageData: Data, mimeType: String, timestamp: Int64, eventId: String, originDeviceId: String) {
        text = nil
        self.imageData = imageData
        imageMimeType = mimeType
        self.timestamp = timestamp
        self.eventId = eventId
        self.originDeviceId = originDeviceId
    }

    init(content: ClipboardContent, timestamp: Int64, eventId: String, originDeviceId: String) {
        switch content {
        case let .text(text):
            self.init(text: text, timestamp: timestamp, eventId: eventId, originDeviceId: originDeviceId)
        case let .image(data, mimeType):
            self.init(
                imageData: data,
                mimeType: mimeType,
                timestamp: timestamp,
                eventId: eventId,
                originDeviceId: originDeviceId
            )
        }
    }

    var content: ClipboardContent? {
        if let imageData, let imageMimeType { return .image(data: imageData, mimeType: imageMimeType) }
        if let text { return .text(text) }
        return nil
    }

    init?(message: Message) {
        switch message {
        case let .clipboard(text, timestamp, eventId, originDeviceId):
            self.init(text: text, timestamp: timestamp, eventId: eventId, originDeviceId: originDeviceId)
        case let .clipboardImage(data, mimeType, timestamp, eventId, originDeviceId):
            self.init(
                imageData: data,
                mimeType: mimeType,
                timestamp: timestamp,
                eventId: eventId,
                originDeviceId: originDeviceId
            )
        default:
            return nil
        }
    }
}

final class ClipboardSnapshotStore {
    private struct PersistedSnapshot: Codable {
        let text: String?
        let imageFileName: String?
        let imageMimeType: String?
        let timestamp: Int64
        let eventId: String
        let originDeviceId: String
    }

    private let defaults: UserDefaults
    private let key = "skeinlink.currentClipboardSnapshot.v1"
    private let imageDirectory: URL
    private let worker: ClipboardImageWorker

    init(defaults: UserDefaults = .standard, imageDirectory: URL? = nil, worker: ClipboardImageWorker = .shared) {
        self.worker = worker
        self.defaults = defaults
        self.imageDirectory = imageDirectory ?? Self.defaultImageDirectory
    }

    @MainActor
    func load() async -> ClipboardSnapshot? { await worker.perform { self.loadFromDisk() } }

    private func loadFromDisk() -> ClipboardSnapshot? {
        guard let data = defaults.data(forKey: key) else { return nil }
        if let persisted = try? JSONDecoder().decode(PersistedSnapshot.self, from: data) {
            if let text = persisted.text {
                return ClipboardSnapshot(
                    text: text,
                    timestamp: persisted.timestamp,
                    eventId: persisted.eventId,
                    originDeviceId: persisted.originDeviceId
                )
            }
            if
                let fileName = persisted.imageFileName,
                Self.isSafeImageFileName(fileName),
                let mimeType = persisted.imageMimeType,
                let imageData = try? Data(contentsOf: imageDirectory.appendingPathComponent(fileName)),
                !imageData.isEmpty,
                imageData.count <= maximumClipboardImageBytes
            {
                return ClipboardSnapshot(
                    imageData: imageData,
                    mimeType: mimeType,
                    timestamp: persisted.timestamp,
                    eventId: persisted.eventId,
                    originDeviceId: persisted.originDeviceId
                )
            }
        }
        return try? JSONDecoder().decode(ClipboardSnapshot.self, from: data)
    }

    func save(_ snapshot: ClipboardSnapshot) {
        worker.enqueue { self.saveToDisk(snapshot) }
    }

    private func saveToDisk(_ snapshot: ClipboardSnapshot) {
        let imageFileName: String?
        if let imageData = snapshot.imageData {
            guard !imageData.isEmpty, imageData.count <= maximumClipboardImageBytes else { return }
            do {
                try FileManager.default.createDirectory(
                    at: imageDirectory,
                    withIntermediateDirectories: true
                )
                let fileName = "\(UUID().uuidString).bin"
                try imageData.write(to: imageDirectory.appendingPathComponent(fileName), options: .atomic)
                imageFileName = fileName
            } catch {
                return
            }
        } else {
            imageFileName = nil
        }

        let persisted = PersistedSnapshot(
            text: snapshot.text,
            imageFileName: imageFileName,
            imageMimeType: snapshot.imageMimeType,
            timestamp: snapshot.timestamp,
            eventId: snapshot.eventId,
            originDeviceId: snapshot.originDeviceId
        )
        guard let data = try? JSONEncoder().encode(persisted) else {
            imageFileName.map(deleteImageFile)
            return
        }
        defaults.set(data, forKey: key)
        removeStaleImages(keeping: imageFileName)
    }

    private func removeStaleImages(keeping fileName: String?) {
        guard let files = try? FileManager.default.contentsOfDirectory(
            at: imageDirectory,
            includingPropertiesForKeys: nil
        ) else { return }
        for file in files where file.lastPathComponent != fileName {
            try? FileManager.default.removeItem(at: file)
        }
    }

    private func deleteImageFile(_ fileName: String) {
        try? FileManager.default.removeItem(at: imageDirectory.appendingPathComponent(fileName))
    }

    private static func isSafeImageFileName(_ fileName: String) -> Bool {
        UUID(uuidString: String(fileName.dropLast(4))) != nil && fileName.hasSuffix(".bin")
    }

    private static var defaultImageDirectory: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
        return base.appendingPathComponent("SkeinLink/Clipboard", isDirectory: true)
    }
}

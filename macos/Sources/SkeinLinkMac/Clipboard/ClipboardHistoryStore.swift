import AppKit
import CryptoKit
import Foundation
import ImageIO

enum ClipboardHistorySource: String, Codable {
    case local
    case remote
}

enum ClipboardHistoryContentKind: String {
    case text = "Text"
    case image = "Image"
    case code = "Code"
    case link = "Link"
    case email = "Email"
    case verificationCode = "Verification code"

    static func classify(text: String, isImage: Bool, isOneTimeCode: Bool) -> Self {
        if isImage { return .image }
        if isOneTimeCode { return .verificationCode }
        let value = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if let url = wholeLinkURL(value) {
            if url.scheme?.lowercased() == "mailto", !value.lowercased().hasPrefix("mailto:") { return .email }
            if ["http", "https", "ftp", "mailto"].contains(url.scheme?.lowercased() ?? "") { return .link }
        }
        if isProgramCode(value) { return .code }
        return .text
    }

    private static let linkDetector = try? NSDataDetector(types: NSTextCheckingResult.CheckingType.link.rawValue)

    private static func wholeLinkURL(_ value: String) -> URL? {
        guard !value.isEmpty, value.utf16.count <= 16_384 else { return nil }
        let range = NSRange(value.startIndex..<value.endIndex, in: value)
        guard let match = linkDetector?.firstMatch(in: value, range: range),
              match.range == range else { return nil }
        return match.url
    }

    private static func isProgramCode(_ value: String) -> Bool {
        guard !value.isEmpty else { return false }
        if value.hasPrefix("```"), value.hasSuffix("```"), value.contains("\n") { return true }
        if (value.hasPrefix("{") && value.hasSuffix("}")) || (value.hasPrefix("[") && value.hasSuffix("]")) {
            if value.utf16.count <= 65_536,
               let data = value.data(using: .utf8),
               (try? JSONSerialization.jsonObject(with: data)) != nil { return true }
        }
        let sample = String(value.prefix(8_192))
        return codePatterns.contains { $0.firstMatch(in: sample, range: NSRange(sample.startIndex..<sample.endIndex, in: sample)) != nil }
    }

    private static let codePatterns: [NSRegularExpression] = [
        #"\A#!\s*/(?:usr|bin|opt)/[^\n]+\n"#,
        #"(?m)^\s*(?:(?:public|private|protected|internal|static|export|async|suspend|override)\s+)*(?:func|fun|function|def)\s+[\w$]+\s*\("#,
        #"(?m)^\s*(?:(?:public|private|export|data|sealed|open|final)\s+)*(?:class|struct|enum|interface|object|protocol|extension)\s+\w+[^\n]*[{:](?:\s|$)"#,
        #"(?m)^\s*(?:(?:public|private|export|static)\s+)*(?:const|let|var|val)\s+[\w$]+(?:\s*:\s*[^=\n]+)?\s*="#,
        #"(?m)^\s*(?:from\s+\w+(?:\.\w+)*\s+import\s+[\w*, ]+|import\s+(?:[\w.*]+(?:\s+as\s+\w+)?|[\w{},* ]+\s+from\s+['\"][^'\"]+['\"]|['\"][^'\"]+['\"]))\s*;?\s*$"#,
        #"(?m)^\s*#\s*(?:include\s*[<\"]|define\s+\w+\s+)"#,
        #"(?m)^\s*(?:(?:public|private|static|final)\s+)*(?:void|int|float|double|bool|boolean|string|String)\s+\w+\s*\([^\n]*\)\s*\{"#,
        #"\A(?:[\w$]+\.)*[\w$]+\s*\([^\n]*(?:['\"]|\{|\[)[\s\S]*\)\s*;?\z"#,
        #"(?m)^\s*(?:if|for|while|switch|catch)\s*\([^\n]+\)\s*\{"#,
        #"(?m)^\s*(?:if|for|while|elif|with)\s+[^\n]+:\s*(?:\n|$)"#,
        #"(?s)\A\s*(?:<!DOCTYPE\s+html[^>]*>\s*)?<([A-Za-z][\w:-]*)(?:\s[^>]*)?>.*</\1\s*>\s*\z"#,
        #"(?s)\A\s*<[A-Za-z][\w:-]*(?:\s[^>]*)?/\s*>\s*\z"#,
        #"(?s)\A\s*[.#][\w-]+[^{}]*\{\s*[\w-]+\s*:[^{}]+;\s*\}\s*\z"#,
        #"(?is)\A\s*(?:SELECT\s+(?:\*|[\w., ]+)\s+FROM\s+\w+[^\n]*;|INSERT\s+INTO\s+\w+\s*[\s\S]+\bVALUES\s*\(|UPDATE\s+\w+\s+SET\s+\w+\s*=|DELETE\s+FROM\s+\w+\s+WHERE\s+|CREATE\s+TABLE\s+\w+\s*\()"#,
        #"(?m)^\s*(?:curl\s+(?:-\S+\s+)*(?:https?://|['\"]https?://)|git\s+(?:status|diff|log|clone|checkout|commit|push|pull)\b|(?:npm|pnpm|yarn)\s+(?:run|install|add|test|build)\b)"#,
    ].map { pattern in
        do { return try NSRegularExpression(pattern: pattern) }
        catch { preconditionFailure("Invalid clipboard code pattern: \(error)") }
    }
}

struct ClipboardHistoryEntry: Codable, Identifiable, Equatable {
    var id: String { eventId }
    let eventId: String
    let text: String
    var timestamp: Int64
    var source: ClipboardHistorySource
    let isOneTimeCode: Bool?
    let imagePreview: Data?
    let imageFileName: String?
    let imageMimeType: String?
    let imageDigest: String?
    var imageContentDigest: String?
    var pinnedAt: Int64?

    var isImage: Bool { imageFileName != nil }
    var isPinned: Bool { pinnedAt != nil }
    var contentKind: ClipboardHistoryContentKind {
        .classify(text: text, isImage: isImage, isOneTimeCode: isOneTimeCode == true)
    }

    func displayText(revealed: Bool) -> String {
        isOneTimeCode == true && !revealed ? String(repeating: "•", count: text.count) : text
    }

    init(eventId: String, text: String, timestamp: Int64, source: ClipboardHistorySource, isOneTimeCode: Bool = false) {
        self.eventId = eventId
        self.text = text
        self.timestamp = timestamp
        self.source = source
        self.isOneTimeCode = isOneTimeCode
        imagePreview = nil
        imageFileName = nil
        imageMimeType = nil
        imageDigest = nil
    }

    init(
        eventId: String,
        timestamp: Int64,
        source: ClipboardHistorySource,
        imagePreview: Data,
        imageFileName: String,
        imageMimeType: String,
        imageDigest: String, imageContentDigest: String? = nil
    ) {
        self.eventId = eventId
        text = ""
        self.timestamp = timestamp
        self.source = source
        isOneTimeCode = nil
        self.imagePreview = imagePreview
        self.imageFileName = imageFileName
        self.imageMimeType = imageMimeType
        self.imageDigest = imageDigest
        self.imageContentDigest = imageContentDigest
    }
}

@MainActor
final class ClipboardHistoryStore: ObservableObject {
    static let allowedLimits = [10, 20, 50]
    static let defaultLimit = 20

    @Published private(set) var isLoading = true
    @Published private(set) var entries: [ClipboardHistoryEntry] = []
    @Published var limit: Int {
        didSet {
            guard oldValue != limit else { return }
            defaults.set(limit, forKey: limitKey)
            if !isLoading { trim(); persist() }
            onLimitChanged?()
        }
    }
    var onLimitChanged: (() -> Void)?

    nonisolated private static let entriesKey = "skeinlink.clipboardHistory.v1"
    private static let limitKey = "skeinlink.clipboardHistory.limit.v1"

    private let defaults: UserDefaults
    private let entriesKey = ClipboardHistoryStore.entriesKey
    private let limitKey = ClipboardHistoryStore.limitKey
    private let imageDirectory: URL

    private let worker: ClipboardImageWorker
    private var loadingTask: Task<Void, Never>?
    private var imageTask: Task<Void, Never>?
    private var pendingImages: [ImageRequest] = []
    private var deferredActions: [() -> Void] = []
    private var generation: UInt64 = 0
    private var nextOrder: UInt64 = 0
    private var entryOrders: [String: UInt64] = [:]
    private var previewImages: [String: NSImage] = [:]

    private struct ImageRequest {
        let data: Data
        let mimeType: String
        let eventId: String
        let timestamp: Int64
        let source: ClipboardHistorySource
        let generation: UInt64
        let order: UInt64
    }

    init(defaults: UserDefaults = .standard, imageDirectory: URL? = nil,
         worker: ClipboardImageWorker = .shared) {
        self.defaults = defaults
        self.worker = worker
        let directory = imageDirectory ?? Self.defaultImageDirectory
        self.imageDirectory = directory
        let storedLimit = defaults.object(forKey: limitKey) as? Int ?? Self.defaultLimit
        limit = Self.allowedLimits.contains(storedLimit) ? storedLimit : Self.defaultLimit
        loadingTask = Task { [weak self] in
            let restored = await worker.perform {
                let loaded = Self.mergeEquivalentImages(Self.load(defaults: defaults, imageDirectory: directory), imageDirectory: directory)
                let retained = Set(loaded.compactMap(\.imageFileName))
                if let files = try? FileManager.default.contentsOfDirectory(at: directory, includingPropertiesForKeys: nil) {
                    for file in files where !retained.contains(file.lastPathComponent) {
                        try? FileManager.default.removeItem(at: file)
                    }
                }
                let previews = loaded.compactMap { entry -> (String, CGImage)? in
                    guard let data = entry.imagePreview, let image = Self.decodePreview(data) else { return nil }
                    return (entry.eventId, image)
                }
                return (loaded, previews)
            }
            guard let self else { return }
            self.entries = restored.0
            self.nextOrder = UInt64(self.entries.count)
            for (index, entry) in self.entries.enumerated() {
                self.entryOrders[entry.eventId] = self.nextOrder - UInt64(index)
            }
            self.previewImages = Dictionary(uniqueKeysWithValues: restored.1.map {
                ($0.0, NSImage(cgImage: $0.1, size: NSSize(width: $0.1.width, height: $0.1.height)))
            })
            self.isLoading = false
            self.sortPinsFirst()
            self.trim()
            self.persist()
            let actions = self.deferredActions
            self.deferredActions.removeAll()
            actions.forEach { $0() }
        }
    }

    private func deferUntilLoaded(_ action: @escaping () -> Void) -> Bool {
        guard isLoading else { return false }
        deferredActions.append(action)
        return true
    }

    func waitForPendingOperations() async {
        await loadingTask?.value
        await imageTask?.value
        await worker.flush()
    }

    func preview(for entry: ClipboardHistoryEntry) -> NSImage? { previewImages[entry.eventId] }

    func record(
        text: String, eventId: String, timestamp: Int64,
        source: ClipboardHistorySource, isOneTimeCode: Bool = false
    ) {
        if deferUntilLoaded({ [weak self] in
            self?.record(text: text, eventId: eventId, timestamp: timestamp, source: source, isOneTimeCode: isOneTimeCode)
        }) { return }
        guard !text.isEmpty, !entries.contains(where: { $0.eventId == eventId }) else { return }
        nextOrder &+= 1
        let order = nextOrder
        let pinnedAt = entries.first(where: { !$0.isImage && $0.text == text })?.pinnedAt
        if isOneTimeCode {
            entries.removeAll { !$0.isImage && $0.text == text }
        } else {
            if let index = entries.firstIndex(where: { !$0.isImage && $0.text == text }) {
                refreshCopy(at: index, timestamp: timestamp, source: source, order: order)
                return
            }
        }
        var entry = ClipboardHistoryEntry(
            eventId: eventId, text: text, timestamp: timestamp,
            source: source, isOneTimeCode: isOneTimeCode
        )
        entry.pinnedAt = pinnedAt
        entryOrders[entry.eventId] = order
        entries.insert(entry, at: 0)
        sortPinsFirst()
        trim()
        persist()
    }

    func record(
        imageData: Data,
        mimeType: String,
        eventId: String,
        timestamp: Int64,
        source: ClipboardHistorySource
    ) {
        if deferUntilLoaded({ [weak self] in
            self?.record(imageData: imageData, mimeType: mimeType, eventId: eventId, timestamp: timestamp, source: source)
        }) { return }
        guard !imageData.isEmpty, imageData.count <= maximumClipboardImageBytes,
              !entries.contains(where: { $0.eventId == eventId }),
              !pendingImages.contains(where: { $0.eventId == eventId }) else { return }
        nextOrder &+= 1
        pendingImages.append(ImageRequest(data: imageData, mimeType: mimeType, eventId: eventId,
                                         timestamp: timestamp, source: source, generation: generation, order: nextOrder))
        guard imageTask == nil else { return }
        imageTask = Task { [weak self] in
            guard let self else { return }
            while !self.pendingImages.isEmpty {
                let request = self.pendingImages.removeFirst()
                await self.processImage(request)
            }
            self.imageTask = nil
        }
    }

    private func processImage(_ request: ImageRequest) async {
        guard request.generation == generation else { return }
        let prepared = await worker.perform { () -> (Data, CGImage, String, String?)? in
            guard let preview = Self.makeImagePreview(request.data), let decoded = Self.decodePreview(preview) else { return nil }
            return (preview, decoded, Self.sha256Hex(request.data), ClipboardImageFingerprint.fromData(request.data))
        }
        guard request.generation == generation, let (preview, decoded, digest, contentDigest) = prepared,
              !entries.contains(where: { $0.eventId == request.eventId }) else { return }
        if let index = entries.firstIndex(where: {
            $0.isImage && ($0.imageDigest == digest || (contentDigest != nil && $0.imageContentDigest == contentDigest))
        }) {
            refreshCopy(at: index, timestamp: request.timestamp, source: request.source, order: request.order)
            return
        }
        let fileName = "\(digest).bin"
        let directory = imageDirectory
        let written = await worker.perform { () -> Bool in
            do {
                try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
                let destination = directory.appendingPathComponent(fileName)
                if !FileManager.default.fileExists(atPath: destination.path) {
                    try request.data.write(to: destination, options: .atomic)
                }
                return true
            } catch { return false }
        }
        guard written else { return }
        guard request.generation == generation else {
            if !entries.contains(where: { $0.imageFileName == fileName }) {
                await worker.perform { try? FileManager.default.removeItem(at: directory.appendingPathComponent(fileName)) }
            }
            return
        }
        let entry = ClipboardHistoryEntry(eventId: request.eventId, timestamp: request.timestamp, source: request.source,
                                          imagePreview: preview, imageFileName: fileName, imageMimeType: request.mimeType,
                                          imageDigest: digest, imageContentDigest: contentDigest)
        entryOrders[entry.eventId] = request.order
        previewImages[entry.eventId] = NSImage(cgImage: decoded, size: NSSize(width: decoded.width, height: decoded.height))
        entries.append(entry)
        sortPinsFirst()
        trim()
        persist()
    }

    func promote(_ entry: ClipboardHistoryEntry) {
        guard let index = entries.firstIndex(where: { $0.eventId == entry.eventId }),
              index > 0, !entries[index].isPinned else { return }
        nextOrder &+= 1
        entryOrders[entry.eventId] = nextOrder
        var reordered = entries
        let existing = reordered.remove(at: index)
        let firstRecent = reordered.firstIndex { !$0.isPinned } ?? reordered.endIndex
        reordered.insert(existing, at: firstRecent)
        entries = reordered
        persist()
    }

    private func refreshCopy(at index: Int, timestamp: Int64, source: ClipboardHistorySource, order: UInt64) {
        guard order >= (entryOrders[entries[index].eventId] ?? 0) else { return }
        entryOrders[entries[index].eventId] = order
        var refreshed = entries
        var entry = refreshed.remove(at: index)
        entry.timestamp = timestamp
        entry.source = source
        if entry.isPinned {
            refreshed.insert(entry, at: index)
        } else {
            let firstRecent = refreshed.firstIndex { !$0.isPinned } ?? refreshed.endIndex
            refreshed.insert(entry, at: firstRecent)
        }
        entries = sortedEntries(refreshed)
        persist()
    }

    func togglePin(_ entry: ClipboardHistoryEntry) {
        guard let index = entries.firstIndex(where: { $0.eventId == entry.eventId }) else { return }
        if entries[index].isPinned {
            entries[index].pinnedAt = nil
        } else {
            let now = Int64(Date().timeIntervalSince1970 * 1_000)
            entries[index].pinnedAt = max(now, (entries.compactMap(\.pinnedAt).max() ?? 0) + 1)
        }
        sortPinsFirst()
        trim()
        persist()
    }

    func content(for entry: ClipboardHistoryEntry) async -> ClipboardContent? {
        await loadingTask?.value
        guard entries.contains(where: { $0.eventId == entry.eventId }) else { return nil }
        if !entry.isImage { return entry.text.isEmpty ? nil : .text(entry.text) }
        guard let fileName = entry.imageFileName, Self.isSafeImageFileName(fileName),
              let mimeType = entry.imageMimeType else { return nil }
        let expectedGeneration = generation
        let location = imageDirectory.appendingPathComponent(fileName)
        let data = await worker.perform { try? Data(contentsOf: location) }
        guard !Task.isCancelled, generation == expectedGeneration,
              entries.contains(where: { $0.eventId == entry.eventId }),
              let data, !data.isEmpty, data.count <= maximumClipboardImageBytes else { return nil }
        return .image(data: data, mimeType: mimeType)
    }

    func clear() {
        if deferUntilLoaded({ [weak self] in self?.clear() }) { return }
        generation &+= 1
        pendingImages.removeAll()
        let imageFileNames = entries.filter { !$0.isPinned }.compactMap(\.imageFileName)
        entries.removeAll { !$0.isPinned }
        persist()
        imageFileNames.forEach(deleteImageFile)
        previewImages = previewImages.filter { key, _ in entries.contains { $0.eventId == key } }
        entryOrders = entryOrders.filter { key, _ in entries.contains { $0.eventId == key } }
    }

    private func trim() {
        let retained = Set(entries.filter { !$0.isPinned }.prefix(limit).map(\.eventId))
        let removed = entries.filter { !$0.isPinned && !retained.contains($0.eventId) }.compactMap(\.imageFileName)
        entries.removeAll { !$0.isPinned && !retained.contains($0.eventId) }
        removed.forEach(deleteImageFile)
        let retainedIds = Set(entries.map(\.eventId))
        previewImages = previewImages.filter { retainedIds.contains($0.key) }
        entryOrders = entryOrders.filter { retainedIds.contains($0.key) }
    }

    private func sortPinsFirst() { entries = sortedEntries(entries) }

    private func sortedEntries(_ values: [ClipboardHistoryEntry]) -> [ClipboardHistoryEntry] {
        let pinned = values.filter(\.isPinned).sorted { ($0.pinnedAt ?? 0) > ($1.pinnedAt ?? 0) }
        let recent = values.filter { !$0.isPinned }.sorted {
            (entryOrders[$0.eventId] ?? 0) > (entryOrders[$1.eventId] ?? 0)
        }
        return pinned + recent
    }

    private func persist() {
        let snapshot = entries
        let defaults = defaults
        let key = entriesKey
        worker.enqueue {
            guard let data = try? JSONEncoder().encode(snapshot) else { return }
            defaults.set(data, forKey: key)
        }
    }

    nonisolated private static func load(defaults: UserDefaults, imageDirectory: URL) -> [ClipboardHistoryEntry] {
        guard
            let data = defaults.data(forKey: entriesKey),
            let decoded = try? JSONDecoder().decode([ClipboardHistoryEntry].self, from: data)
        else { return [] }

        var seenEventIds = Set<String>()
        var seenContent = Set<String>()
        return decoded.filter { entry in
            guard seenEventIds.insert(entry.eventId).inserted else { return false }
            if entry.isImage {
                guard
                    let fileName = entry.imageFileName,
                    isSafeImageFileName(fileName),
                    let digest = entry.imageDigest,
                    FileManager.default.fileExists(
                        atPath: imageDirectory.appendingPathComponent(fileName).path
                    )
                else { return false }
                return seenContent.insert("image:\(digest)").inserted
            }
            return !entry.text.isEmpty && seenContent.insert("text:\(entry.text)").inserted
        }
    }

    nonisolated private static func mergeEquivalentImages(
        _ loaded: [ClipboardHistoryEntry], imageDirectory: URL
    ) -> [ClipboardHistoryEntry] {
        var result: [ClipboardHistoryEntry] = []
        var indexByContent: [String: Int] = [:]
        var identityByContent: [String: (eventId: String, timestamp: Int64)] = [:]
        for var entry in loaded {
            guard entry.isImage else { result.append(entry); continue }
            if entry.imageContentDigest == nil, let fileName = entry.imageFileName,
               let original = try? Data(contentsOf: imageDirectory.appendingPathComponent(fileName)) {
                entry.imageContentDigest = ClipboardImageFingerprint.fromData(original)
            }
            let key = entry.imageContentDigest.map { "pixels:\($0)" } ?? "bytes:\(entry.imageDigest ?? entry.eventId)"
            if let index = indexByContent[key] {
                let previous = result[index]
                let newest = entry.timestamp > previous.timestamp ||
                    (entry.timestamp == previous.timestamp && entry.source == .remote) ? entry : previous
                let identity = identityByContent[key]!
                let oldest = entry.timestamp < identity.timestamp
                    ? (eventId: entry.eventId, timestamp: entry.timestamp) : identity
                identityByContent[key] = oldest
                var merged = ClipboardHistoryEntry(
                    eventId: oldest.eventId, timestamp: newest.timestamp, source: newest.source,
                    imagePreview: newest.imagePreview ?? Data(), imageFileName: newest.imageFileName ?? "",
                    imageMimeType: newest.imageMimeType ?? "image/png", imageDigest: newest.imageDigest ?? "",
                    imageContentDigest: newest.imageContentDigest
                )
                merged.pinnedAt = [entry.pinnedAt, previous.pinnedAt].compactMap { $0 }.max()
                result[index] = merged
            } else {
                indexByContent[key] = result.count
                identityByContent[key] = (eventId: entry.eventId, timestamp: entry.timestamp)
                result.append(entry)
            }
        }
        return result
    }

    private func deleteImageFile(_ fileName: String) {
        guard Self.isSafeImageFileName(fileName) else { return }
        let location = imageDirectory.appendingPathComponent(fileName)
        worker.enqueue { try? FileManager.default.removeItem(at: location) }
    }

    nonisolated private static func decodePreview(_ data: Data) -> CGImage? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil) else { return nil }
        return CGImageSourceCreateImageAtIndex(source, 0, [kCGImageSourceShouldCacheImmediately: true] as CFDictionary)
    }

    nonisolated private static func makeImagePreview(_ data: Data) -> Data? {
        guard let image = NSImage(data: data) else { return nil }
        let sourceSize = image.size
        guard sourceSize.width > 0, sourceSize.height > 0 else { return nil }
        let scale = min(112 / sourceSize.width, 72 / sourceSize.height, 1)
        let width = max(1, Int((sourceSize.width * scale).rounded()))
        let height = max(1, Int((sourceSize.height * scale).rounded()))
        guard let bitmap = NSBitmapImageRep(
            bitmapDataPlanes: nil,
            pixelsWide: width,
            pixelsHigh: height,
            bitsPerSample: 8,
            samplesPerPixel: 4,
            hasAlpha: true,
            isPlanar: false,
            colorSpaceName: .deviceRGB,
            bytesPerRow: 0,
            bitsPerPixel: 0
        ), let context = NSGraphicsContext(bitmapImageRep: bitmap) else { return nil }

        context.imageInterpolation = .high
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = context
        image.draw(
            in: NSRect(x: 0, y: 0, width: width, height: height),
            from: .zero,
            operation: .copy,
            fraction: 1
        )
        context.flushGraphics()
        NSGraphicsContext.restoreGraphicsState()
        return bitmap.representation(using: .png, properties: [:])
    }

    nonisolated private static func sha256Hex(_ data: Data) -> String {
        SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
    }

    nonisolated private static func isSafeImageFileName(_ fileName: String) -> Bool {
        guard fileName.hasSuffix(".bin") else { return false }
        let digest = fileName.dropLast(4)
        return digest.count == 64 && digest.allSatisfy { $0.isHexDigit }
    }

    private static var defaultImageDirectory: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
        return base.appendingPathComponent("SkeinLink/ClipboardHistory", isDirectory: true)
    }
}

import AppKit
import UniformTypeIdentifiers

let maximumClipboardImageBytes = 5 * 1024 * 1024

private let targetClipboardImageLongestSides = [2_048, 1_600, 1_280, 1_024]
private let clipboardJPEGQualities: [CGFloat] = [0.86, 0.74, 0.62, 0.50, 0.40]
private let sensitivePasteboardType = NSPasteboard.PasteboardType("com.skeinlink.sensitive-card-number")

enum ClipboardContent: Equatable, Sendable {
    case text(String)
    case image(data: Data, mimeType: String)
}

enum ClipboardImageNormalizer {
    static func normalize(
        _ data: Data,
        maximumBytes: Int = maximumClipboardImageBytes
    ) -> ClipboardContent? {
        guard
            !data.isEmpty,
            let image = NSImage(data: data),
            let source = bitmap(for: image),
            source.pixelsWide > 0,
            source.pixelsHigh > 0
        else { return nil }

        if let png = source.representation(using: .png, properties: [:]), isAllowed(png, maximumBytes) {
            return .image(data: png, mimeType: "image/png")
        }

        let sourceLongestSide = max(source.pixelsWide, source.pixelsHigh)
        for targetLongestSide in targetClipboardImageLongestSides {
            let scale = min(1, CGFloat(targetLongestSide) / CGFloat(sourceLongestSide))
            let width = max(1, Int(CGFloat(source.pixelsWide) * scale))
            let height = max(1, Int(CGFloat(source.pixelsHigh) * scale))
            guard let candidate = bitmap(for: image, width: width, height: height) else { continue }
            for quality in clipboardJPEGQualities {
                guard let jpeg = candidate.representation(
                    using: .jpeg,
                    properties: [.compressionFactor: quality]
                ) else { continue }
                if isAllowed(jpeg, maximumBytes) {
                    return .image(data: jpeg, mimeType: "image/jpeg")
                }
            }
        }
        return nil
    }

    private static func bitmap(for image: NSImage) -> NSBitmapImageRep? {
        let pixelSize = image.representations.reduce(into: NSSize.zero) { result, representation in
            result.width = max(result.width, CGFloat(representation.pixelsWide))
            result.height = max(result.height, CGFloat(representation.pixelsHigh))
        }
        let width = max(1, Int(pixelSize.width == 0 ? image.size.width : pixelSize.width))
        let height = max(1, Int(pixelSize.height == 0 ? image.size.height : pixelSize.height))
        return bitmap(for: image, width: width, height: height)
    }

    private static func bitmap(for image: NSImage, width: Int, height: Int) -> NSBitmapImageRep? {
        guard let result = NSBitmapImageRep(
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
        ) else { return nil }
        guard let context = NSGraphicsContext(bitmapImageRep: result) else { return nil }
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
        return result
    }

    private static func isAllowed(_ data: Data, _ maximumBytes: Int) -> Bool {
        !data.isEmpty && data.count <= maximumBytes
    }
}

@MainActor
final class ClipboardWatcher {
    private let pasteboard: NSPasteboard
    private var lastSeenChangeCount: Int
    private var suppressChangeCount: Int?
    private var suppressedRemoteContent: ClipboardContent?
    private var remoteSuppressionDeadline = Date.distantPast
    private var timer: Timer?
    private let worker: ClipboardImageWorker
    private var processingTask: Task<Void, Never>?
    private var generation: UInt64 = 0
    private var cachedContent: (changeCount: Int, content: ClipboardContent?)?

    var changeCount: Int { pasteboard.changeCount }

    private func invalidateProcessing() {
        generation &+= 1
        processingTask?.cancel()
        processingTask = nil
        cachedContent = nil
    }

    private(set) var isFocusPaused = false
    var onLocalChange: ((ClipboardContent) -> Void)?

    func setFocusPaused(_ paused: Bool) {
        guard paused != isFocusPaused else { return }
        invalidateProcessing()
        isFocusPaused = paused
        lastSeenChangeCount = pasteboard.changeCount
    }

    init(pasteboard: NSPasteboard = .general, worker: ClipboardImageWorker = .shared) {
        self.worker = worker
        self.pasteboard = pasteboard
        lastSeenChangeCount = pasteboard.changeCount
    }

    func start(pollInterval: TimeInterval = 0.5) {
        timer?.invalidate()
        timer = Timer.scheduledTimer(withTimeInterval: pollInterval, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.poll() }
        }
    }

    func stop() {
        timer?.invalidate()
        timer = nil
        invalidateProcessing()
    }

    func poll() {
        let current = pasteboard.changeCount
        guard current != lastSeenChangeCount else { return }
        lastSeenChangeCount = current
        guard !isFocusPaused else { return }

        if let suppressed = suppressChangeCount, suppressed == current {
            suppressChangeCount = nil
            return
        }

        invalidateProcessing()
        let expectedGeneration = generation
        processingTask = Task { [weak self] in
            guard let self, self.generation == expectedGeneration,
                  self.pasteboard.changeCount == current,
                  let content = await self.currentContent,
                  !Task.isCancelled, self.pasteboard.changeCount == current,
                  self.generation == expectedGeneration,
                  !self.isFocusPaused else { return }
            if content == self.suppressedRemoteContent, Date() <= self.remoteSuppressionDeadline {
                self.suppressedRemoteContent = nil
                return
            }
            self.onLocalChange?(content)
        }
    }

    func applyRemoteText(_ text: String) {
        guard !text.isEmpty else { return }
        pasteboard.clearContents()
        pasteboard.setString(text, forType: .string)
        suppressCurrentChange(.text(text))
    }

    func applyRemoteImage(_ data: Data, mimeType: String) {
        guard
            !data.isEmpty,
            data.count <= maximumClipboardImageBytes,
            let type = UTType(mimeType: mimeType),
            type.conforms(to: .image)
        else { return }
        pasteboard.clearContents()
        pasteboard.setData(data, forType: NSPasteboard.PasteboardType(type.identifier))
        suppressCurrentChange(.image(data: data, mimeType: mimeType))
    }

    func copyToClipboard(_ content: ClipboardContent) {
        switch content {
        case let .text(text):
            guard !text.isEmpty else { return }
            pasteboard.clearContents()
            pasteboard.setString(text, forType: .string)
        case let .image(data, mimeType):
            guard
                !data.isEmpty,
                data.count <= maximumClipboardImageBytes,
                let type = UTType(mimeType: mimeType),
                type.conforms(to: .image)
            else { return }
            pasteboard.clearContents()
            pasteboard.setData(data, forType: NSPasteboard.PasteboardType(type.identifier))
        }
        invalidateProcessing()
        lastSeenChangeCount = pasteboard.changeCount
        cachedContent = (lastSeenChangeCount, content)
        if !isFocusPaused { onLocalChange?(content) }
    }

    func copySensitiveText(_ text: String) -> Bool {
        guard !text.isEmpty else { return false }
        let item = NSPasteboardItem()
        guard item.setString(text, forType: .string),
              item.setData(Data([1]), forType: sensitivePasteboardType) else { return false }
        pasteboard.prepareForNewContents(with: .currentHostOnly)
        guard pasteboard.writeObjects([item]) else { return false }
        invalidateProcessing()
        lastSeenChangeCount = pasteboard.changeCount
        cachedContent = (lastSeenChangeCount, nil)
        return true
    }

    var currentContent: ClipboardContent? {
        get async {
            let count = pasteboard.changeCount
            if let cachedContent, cachedContent.changeCount == count { return cachedContent.content }
            let expectedGeneration = generation
            let captured = captureCurrentContent()
            let content: ClipboardContent?
            if captured.images.isEmpty {
                content = captured.text.map(ClipboardContent.text)
            } else {
                let cancellation = ClipboardWorkCancellation()
                content = await withTaskCancellationHandler {
                    await worker.perform {
                        for data in captured.images {
                            guard !cancellation.isCancelled else { return nil as ClipboardContent? }
                            if let image = ClipboardImageNormalizer.normalize(data) { return image }
                        }
                        return captured.text.map(ClipboardContent.text)
                    }
                } onCancel: { cancellation.cancel() }
            }
            guard !Task.isCancelled, pasteboard.changeCount == count,
                  generation == expectedGeneration else { return nil }
            cachedContent = (count, content)
            return content
        }
    }

    private func suppressCurrentChange(_ content: ClipboardContent) {
        invalidateProcessing()
        let newCount = pasteboard.changeCount
        suppressChangeCount = newCount
        suppressedRemoteContent = content
        remoteSuppressionDeadline = Date().addingTimeInterval(2)
        lastSeenChangeCount = newCount
        cachedContent = (newCount, content)
    }

    private func captureCurrentContent() -> (images: [Data], text: String?) {
        if pasteboard.types?.contains(sensitivePasteboardType) == true { return ([], nil) }
        let types = [UTType.png, .jpeg, .gif, .webP, .bmp].map {
            NSPasteboard.PasteboardType($0.identifier)
        } + [.tiff]
        let images = types.compactMap { pasteboard.data(forType: $0) }
        let text = pasteboard.string(forType: .string).flatMap { $0.isEmpty ? nil : $0 }
        return (images, text)
    }
}

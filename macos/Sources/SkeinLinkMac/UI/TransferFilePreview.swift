import AppKit
import QuickLookThumbnailing
import SwiftUI

struct TransferFilePreview: View {
    let item: FileTransferItem
    var detail = false
    @State private var image: NSImage?
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var source: URL? {
        guard item.direction == .sent || item.state == .completed,
              let path = item.localPath, FileManager.default.fileExists(atPath: path) else { return nil }
        return URL(fileURLWithPath: path)
    }

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: detail ? 16 : 10, style: .continuous)
                .fill(SkeinLinkPalette.onSurface.opacity(0.07))
            Image(systemName: item.mimeType.hasPrefix("image/") ? "photo" : "doc")
                .font(.system(size: detail ? 32 : 19))
            if let image {
                GeometryReader { geometry in
                    Image(nsImage: image).resizable()
                        .aspectRatio(contentMode: detail || !item.mimeType.hasPrefix("image/") && !item.mimeType.hasPrefix("video/") ? .fit : .fill)
                        .frame(width: geometry.size.width, height: geometry.size.height)
                        .clipped()
                }.transition(.opacity)
                if item.mimeType.hasPrefix("video/") {
                    Image(systemName: "play.fill").font(.system(size: detail ? 24 : 13))
                        .foregroundStyle(.white).shadow(color: .black.opacity(0.7), radius: 3)
                }
            }
        }
        .frame(width: detail ? nil : 44, height: detail ? 164 : 44)
        .frame(maxWidth: detail ? .infinity : nil)
        .clipShape(RoundedRectangle(cornerRadius: detail ? 16 : 10, style: .continuous))
        .animation(reduceMotion ? nil : RedesignMotion.hover, value: image != nil)
        .task(id: "\(source?.path ?? ""):\(detail)") {
            image = nil
            guard let source else { return }
            let loaded = await TransferPreviewCache.shared.image(at: source, edge: detail ? 640 : 128)
            guard !Task.isCancelled else { return }
            image = loaded
        }
    }
}

@MainActor
final class TransferPreviewCache {
    static let shared = TransferPreviewCache()
    private let cache = NSCache<NSString, NSImage>()
    private var pending: [String: Task<TransferPreviewResult, Never>] = [:]
    private let workers = TransferPreviewWorkers()
    private var generation = 0

    func clear() {
        generation += 1
        cache.removeAllObjects()
    }

    init() {
        cache.totalCostLimit = 16 * 1024 * 1024
        cache.countLimit = 64
    }

    func image(at url: URL, edge: Int) async -> NSImage? {
        guard url.isFileURL, FileManager.default.fileExists(atPath: url.path) else { return nil }
        let values = try? url.resourceValues(forKeys: [.contentModificationDateKey, .fileSizeKey])
        let key = "\(url.path):\(edge):\(values?.fileSize ?? 0):\(values?.contentModificationDate?.timeIntervalSince1970 ?? 0)"
        if let image = cache.object(forKey: key as NSString) { return image }
        if let task = pending[key] { return await task.value.image }
        let epoch = generation
        let task = Task { () -> TransferPreviewResult in
            await workers.acquire()
            let scoped = url.startAccessingSecurityScopedResource()
            let request = QLThumbnailGenerator.Request(fileAt: url, size: CGSize(width: edge, height: edge), scale: 1, representationTypes: .thumbnail)
            let image = try? await QLThumbnailGenerator.shared.generateBestRepresentation(for: request).nsImage
            if scoped { url.stopAccessingSecurityScopedResource() }
            await workers.release()
            return TransferPreviewResult(image: image)
        }
        pending[key] = task
        let image = await task.value.image
        pending[key] = nil
        if let image, epoch == generation { cache.setObject(image, forKey: key as NSString, cost: edge * edge * 4) }
        return image
    }
}

private actor TransferPreviewWorkers {
    private var active = 0
    private var waiting: [CheckedContinuation<Void, Never>] = []
    func acquire() async {
        if active < 2 { active += 1; return }
        await withCheckedContinuation { waiting.append($0) }
    }
    func release() {
        if waiting.isEmpty { active -= 1 }
        else { waiting.removeFirst().resume() }
    }
}

@MainActor
private final class TransferPreviewResult {
    let image: NSImage?
    init(image: NSImage?) { self.image = image }
}

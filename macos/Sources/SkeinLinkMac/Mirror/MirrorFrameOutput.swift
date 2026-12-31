import AppKit
import CoreImage
import CoreVideo

final class MirrorFrameOutput {
    enum Mode { case display, pixelBuffers }

    struct Statistics {
        var received = 0
        var converted = 0
        var presented = 0
        var dropped = 0
    }

    private let mode: Mode
    private let lock = NSLock()
    private let conversionQueue = DispatchQueue(label: "SkeinLinkMac.mirrorImages", qos: .userInteractive)
    private lazy var imageContext = CIContext(options: [.cacheIntermediates: false])
    private var epoch: UInt64 = 0
    private var pending: (buffer: CVPixelBuffer, generation: UInt64)?
    private var busy = false
    private var counters = Statistics()
    private var pixelBufferHandler: ((CVPixelBuffer) -> Void)?
    private weak var targetLayer: CALayer?
    private var latestImage: CGImage?

    private let convert: ((CVPixelBuffer) -> CGImage?)?
    private let scheduleConversion: ((@escaping () -> Void) -> Void)?
    private let schedulePresentation: (@escaping () -> Void) -> Void

    init(
        mode: Mode,
        convert: ((CVPixelBuffer) -> CGImage?)? = nil,
        scheduleConversion: ((@escaping () -> Void) -> Void)? = nil,
        schedulePresentation: @escaping (@escaping () -> Void) -> Void = { DispatchQueue.main.async(execute: $0) }
    ) {
        self.mode = mode
        self.convert = convert
        self.scheduleConversion = scheduleConversion
        self.schedulePresentation = schedulePresentation
    }

    var generation: UInt64 { lock.withLock { epoch } }
    var statistics: Statistics { lock.withLock { counters } }

    var onPixelBuffer: ((CVPixelBuffer) -> Void)? {
        get { lock.withLock { pixelBufferHandler } }
        set { lock.withLock { pixelBufferHandler = newValue } }
    }

    @MainActor
    func attach(layer: CALayer) {
        targetLayer = layer
        layer.contentsGravity = .resizeAspectFill
        layer.backgroundColor = NSColor.clear.cgColor
        layer.contents = latestImage
    }

    @MainActor
    func detach(layer: CALayer) {
        if targetLayer === layer { targetLayer = nil }
    }

    @MainActor
    func snapshot() -> CGImage? { latestImage }

    func reset() {
        let generation = lock.withLock {
            epoch &+= 1
            pending = nil
            return epoch
        }
        guard mode == .display else { return }
        schedulePresentation { [weak self] in
            guard let self, self.generation == generation else { return }
            self.latestImage = nil
            self.targetLayer?.contents = nil
        }
    }

    func receive(_ buffer: CVPixelBuffer, generation: UInt64) {
        let shouldSchedule = lock.withLock {
            guard generation == epoch else { return false }
            counters.received += 1
            pixelBufferHandler?(buffer)
            guard mode == .display else { return false }
            if pending != nil { counters.dropped += 1 }
            pending = (buffer, generation)
            guard !busy else { return false }
            busy = true
            return true
        }
        if shouldSchedule { enqueueConversion() }
    }

    private func enqueueConversion() {
        let work = { [weak self] in self?.convertLatest() }
        if let scheduleConversion {
            scheduleConversion { work() }
        } else {
            conversionQueue.async { work() }
        }
    }

    private func convertLatest() {
        let frame = lock.withLock { () -> (buffer: CVPixelBuffer, generation: UInt64)? in
            let value = pending
            pending = nil
            if value == nil { busy = false }
            return value
        }
        guard let frame else { return }
        let image: CGImage? = autoreleasepool {
            if let convert { return convert(frame.buffer) }
            let source = CIImage(cvPixelBuffer: frame.buffer)
            return imageContext.createCGImage(source, from: source.extent)
        }
        lock.withLock { counters.converted += 1 }
        schedulePresentation { [weak self] in
            guard let self else { return }
            if self.generation == frame.generation, let image {
                self.latestImage = image
                self.targetLayer?.contents = image
                self.lock.withLock { self.counters.presented += 1 }
            } else if self.generation == frame.generation {
                self.lock.withLock { self.counters.dropped += 1 }
            }
            let hasNext = self.lock.withLock {
                if self.pending != nil { return true }
                self.busy = false
                return false
            }
            if hasNext { self.enqueueConversion() }
        }
    }
}

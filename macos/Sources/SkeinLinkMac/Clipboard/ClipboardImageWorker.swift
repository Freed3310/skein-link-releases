import Foundation

final class ClipboardImageWorker {
    static let shared = ClipboardImageWorker()
    private let queue = DispatchQueue(label: "com.skeinlink.clipboard-images", qos: .userInitiated)

    func enqueue(_ work: @escaping () -> Void) {
        queue.async { autoreleasepool(invoking: work) }
    }

    @MainActor
    func perform<Value>(_ work: @escaping () -> Value) async -> Value {
        await withCheckedContinuation { continuation in
            enqueue { continuation.resume(returning: work()) }
        }
    }

    @MainActor
    func flush() async { await perform {} }
}

final class ClipboardWorkCancellation: @unchecked Sendable {
    private let lock = NSLock()
    private var cancelled = false
    var isCancelled: Bool { lock.lock(); defer { lock.unlock() }; return cancelled }
    func cancel() { lock.lock(); cancelled = true; lock.unlock() }
}

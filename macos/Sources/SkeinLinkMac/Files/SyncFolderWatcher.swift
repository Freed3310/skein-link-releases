import CoreServices
import Foundation

enum SyncFolderEvent: Equatable { case changed, invalidated }

protocol SyncFolderObserving: AnyObject {
    func stop()
}

final class SyncFolderWatcher: SyncFolderObserving {
    private final class Callback {
        let root: String
        let onEvent: (SyncFolderEvent) -> Void

        init(root: String, onEvent: @escaping (SyncFolderEvent) -> Void) {
            self.root = root
            self.onEvent = onEvent
        }

        func receive(paths: [String], flags: UnsafePointer<FSEventStreamEventFlags>) {
            if let event = SyncFolderWatcher.classify(
                paths: paths, flags: UnsafeBufferPointer(start: flags, count: paths.count), root: root
            ) {
                onEvent(event)
            }
        }
    }

    private let queue = DispatchQueue(label: "com.skeinlink.mac.sync-folder.events")
    private let queueKey = DispatchSpecificKey<Bool>()
    private let callback: Callback
    private var stream: FSEventStreamRef?

    static func classify(paths: [String], flags: UnsafeBufferPointer<FSEventStreamEventFlags>, root: String) -> SyncFolderEvent? {
        let invalid = FSEventStreamEventFlags(
            kFSEventStreamEventFlagMustScanSubDirs | kFSEventStreamEventFlagUserDropped |
            kFSEventStreamEventFlagKernelDropped | kFSEventStreamEventFlagRootChanged |
            kFSEventStreamEventFlagUnmount | kFSEventStreamEventFlagEventIdsWrapped
        )
        if flags.contains(where: { $0 & invalid != 0 }) { return .invalidated }
        let prefix = root.hasSuffix("/") ? root : root + "/"
        let trash = prefix + ".Skein Link Trash"
        for (index, path) in paths.enumerated() {
            if (path == root || path.hasPrefix(prefix)), path != trash, !path.hasPrefix(trash + "/"),
               flags[index] & FSEventStreamEventFlags(kFSEventStreamEventFlagHistoryDone) == 0 {
                return .changed
            }
        }
        return nil
    }

    init?(directory: URL, onEvent: @escaping (SyncFolderEvent) -> Void) {
        let path = directory.resolvingSymlinksInPath().standardizedFileURL.path
        callback = Callback(root: path, onEvent: onEvent)
        queue.setSpecific(key: queueKey, value: true)
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: path, isDirectory: &isDirectory), isDirectory.boolValue else {
            return nil
        }
        var context = FSEventStreamContext(
            version: 0, info: Unmanaged.passUnretained(callback).toOpaque(),
            retain: nil, release: nil, copyDescription: nil
        )
        guard let stream = FSEventStreamCreate(
            nil,
            { _, info, _, paths, flags, _ in
                guard let info else { return }
                let callback = Unmanaged<Callback>.fromOpaque(info).takeUnretainedValue()
                callback.receive(paths: unsafeBitCast(paths, to: NSArray.self) as? [String] ?? [], flags: flags)
            },
            &context, [path] as CFArray, FSEventStreamEventId(kFSEventStreamEventIdSinceNow), 0.2,
            FSEventStreamCreateFlags(
                kFSEventStreamCreateFlagUseCFTypes | kFSEventStreamCreateFlagFileEvents |
                kFSEventStreamCreateFlagWatchRoot
            )
        ) else { return nil }
        self.stream = stream
        FSEventStreamSetDispatchQueue(stream, queue)
        guard FSEventStreamStart(stream) else {
            stop()
            return nil
        }
    }

    func stop() {
        guard let stream else { return }
        self.stream = nil
        FSEventStreamStop(stream)
        FSEventStreamInvalidate(stream)
        FSEventStreamRelease(stream)
        if DispatchQueue.getSpecific(key: queueKey) != true { queue.sync {} }
    }

    deinit { stop() }
}

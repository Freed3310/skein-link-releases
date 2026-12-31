import Foundation

enum SharedMediaLayout {
    static let audioMagic: UInt32 = 0x534B4146 // SKAF
    static let version: UInt32 = 1
    static let audioHeaderSize = 64
    static let audioCapacity = 48_000 * 2 * 2
}

enum SharedMediaPaths {
    static func microphoneURL() -> URL {
        URL(fileURLWithPath: "/tmp/com.skeinlink.mac.microphone-ring-v1.bin")
    }
}

final class SharedMicrophoneRingWriter {
    private let mapping: SharedFileMapping
    private let lock = NSLock()
    private var writeIndex: UInt64 = 0

    init() throws {
        mapping = try SharedFileMapping(
            url: SharedMediaPaths.microphoneURL(),
            size: SharedMediaLayout.audioHeaderSize + SharedMediaLayout.audioCapacity,
            permissions: S_IRUSR | S_IWUSR | S_IRGRP | S_IROTH
        )
        mapping.store(UInt32(SharedMediaLayout.audioMagic), at: 0)
        mapping.store(UInt32(SharedMediaLayout.version), at: 4)
        mapping.store(UInt32(48_000), at: 8)
        mapping.store(UInt32(1), at: 12)
        mapping.store(UInt32(2), at: 16)
        mapping.store(UInt32(SharedMediaLayout.audioCapacity), at: 20)
        mapping.store(UInt64(0), at: 24)
    }

    func append(_ data: Data) {
        lock.withLock {
            let ring = mapping.pointer.advanced(by: SharedMediaLayout.audioHeaderSize)
            data.withUnsafeBytes { bytes in
                guard let source = bytes.baseAddress else { return }
                var offset = 0
                while offset < data.count {
                    let ringOffset = Int(writeIndex % UInt64(SharedMediaLayout.audioCapacity))
                    let count = min(data.count - offset, SharedMediaLayout.audioCapacity - ringOffset)
                    memcpy(ring.advanced(by: ringOffset), source.advanced(by: offset), count)
                    offset += count
                    writeIndex &+= UInt64(count)
                }
            }
            mapping.store(writeIndex, at: 24)
        }
    }
}

final class SharedFileMapping {
    let pointer: UnsafeMutableRawPointer
    private let size: Int
    private let descriptor: Int32

    init(
        url: URL,
        size: Int,
        permissions: mode_t = S_IRUSR | S_IWUSR
    ) throws {
        self.size = size
        descriptor = open(url.path, O_RDWR | O_CREAT, S_IRUSR | S_IWUSR)
        guard descriptor >= 0 else { throw Self.currentPOSIXError(fallback: .EIO) }
        guard fchmod(descriptor, permissions) == 0 else {
            close(descriptor)
            throw POSIXError(.EACCES)
        }
        guard ftruncate(descriptor, off_t(size)) == 0 else {
            close(descriptor)
            throw Self.currentPOSIXError(fallback: .EIO)
        }
        let mapped = mmap(nil, size, PROT_READ | PROT_WRITE, MAP_SHARED, descriptor, 0)
        guard mapped != MAP_FAILED, let mapped else {
            close(descriptor)
            throw Self.currentPOSIXError(fallback: .ENOMEM)
        }
        pointer = mapped
    }

    private static func currentPOSIXError(fallback: POSIXErrorCode) -> POSIXError {
        POSIXError(POSIXErrorCode(rawValue: errno) ?? fallback)
    }

    deinit {
        munmap(pointer, size)
        close(descriptor)
    }

    func store<T>(_ value: T, at offset: Int) {
        pointer.advanced(by: offset).storeBytes(of: value, as: T.self)
    }
}

import Foundation

struct ZipArchiveLimits {
    var maximumEntries = 10_000
    var maximumDepth = 32
    var maximumExpandedBytes: UInt64 = 20 * 1024 * 1024 * 1024
    var maximumEntryBytes: UInt64 = 8 * 1024 * 1024 * 1024
    var maximumCompressionRatio: UInt64 = 1_000
}

enum SafeZipArchive {
    private static let endSignature: UInt32 = 0x0605_4b50
    private static let centralSignature: UInt32 = 0x0201_4b50
    private static let localSignature: UInt32 = 0x0403_4b50

    static func validate(_ archive: URL, limits: ZipArchiveLimits = ZipArchiveLimits()) throws {
        let data = try Data(contentsOf: archive, options: .mappedIfSafe)
        guard let endOffset = findEndRecord(in: data) else { throw FileTransferServerError.invalidFolderArchive }
        let disk = try read16(data, endOffset + 4)
        let centralDisk = try read16(data, endOffset + 6)
        let entriesOnDisk = try read16(data, endOffset + 8)
        let entryCount = try read16(data, endOffset + 10)
        let centralSize = try read32(data, endOffset + 12)
        let centralOffset = try read32(data, endOffset + 16)
        guard
            disk == 0,
            centralDisk == 0,
            entriesOnDisk == entryCount,
            entryCount != UInt16.max,
            centralSize != UInt32.max,
            centralOffset != UInt32.max,
            Int(entryCount) <= limits.maximumEntries,
            UInt64(centralOffset) + UInt64(centralSize) == UInt64(endOffset)
        else { throw FileTransferServerError.invalidFolderArchive }

        var cursor = Int(centralOffset)
        var expandedBytes: UInt64 = 0
        var paths = Set<String>()
        for _ in 0..<Int(entryCount) {
            guard try read32(data, cursor) == centralSignature else {
                throw FileTransferServerError.invalidFolderArchive
            }
            let versionMadeBy = try read16(data, cursor + 4)
            let flags = try read16(data, cursor + 8)
            let method = try read16(data, cursor + 10)
            let compressed = UInt64(try read32(data, cursor + 20))
            let expanded = UInt64(try read32(data, cursor + 24))
            let nameLength = Int(try read16(data, cursor + 28))
            let extraLength = Int(try read16(data, cursor + 30))
            let commentLength = Int(try read16(data, cursor + 32))
            let externalAttributes = try read32(data, cursor + 38)
            let localOffset = Int(try read32(data, cursor + 42))
            let nameData = try slice(data, cursor + 46, nameLength)
            guard
                flags & 0x0001 == 0,
                method == 0 || method == 8,
                compressed != UInt64(UInt32.max),
                expanded != UInt64(UInt32.max),
                expanded <= limits.maximumEntryBytes,
                compressionRatio(expanded: expanded, compressed: compressed) <= limits.maximumCompressionRatio,
                let path = String(data: nameData, encoding: .utf8),
                isSafePath(path, maximumDepth: limits.maximumDepth),
                paths.insert(path).inserted,
                isOrdinaryEntry(versionMadeBy: versionMadeBy, externalAttributes: externalAttributes, path: path)
            else { throw FileTransferServerError.invalidFolderArchive }
            let (nextExpanded, overflow) = expandedBytes.addingReportingOverflow(expanded)
            guard !overflow, nextExpanded <= limits.maximumExpandedBytes else {
                throw FileTransferServerError.invalidFolderArchive
            }
            expandedBytes = nextExpanded
            try validateLocalHeader(data, offset: localOffset, centralName: nameData, compressedBytes: compressed)
            cursor += 46 + nameLength + extraLength + commentLength
        }
        guard cursor == endOffset else { throw FileTransferServerError.invalidFolderArchive }
    }

    private static func findEndRecord(in data: Data) -> Int? {
        guard data.count >= 22 else { return nil }
        let first = max(0, data.count - 65_557)
        for offset in stride(from: data.count - 22, through: first, by: -1) {
            guard (try? read32(data, offset)) == endSignature else { continue }
            guard let commentLength = try? read16(data, offset + 20) else { continue }
            if offset + 22 + Int(commentLength) == data.count { return offset }
        }
        return nil
    }

    private static func validateLocalHeader(
        _ data: Data,
        offset: Int,
        centralName: Data,
        compressedBytes: UInt64
    ) throws {
        guard try read32(data, offset) == localSignature else {
            throw FileTransferServerError.invalidFolderArchive
        }
        let nameLength = Int(try read16(data, offset + 26))
        let extraLength = Int(try read16(data, offset + 28))
        let localName = try slice(data, offset + 30, nameLength)
        let payloadOffset = offset + 30 + nameLength + extraLength
        guard
            localName == centralName,
            compressedBytes <= UInt64(Int.max),
            payloadOffset <= data.count,
            UInt64(payloadOffset) + compressedBytes <= UInt64(data.count)
        else { throw FileTransferServerError.invalidFolderArchive }
    }

    private static func isSafePath(_ path: String, maximumDepth: Int) -> Bool {
        guard
            !path.isEmpty,
            !path.hasPrefix("/"),
            !path.contains("\\"),
            !path.unicodeScalars.contains(where: { $0.value == 0 })
        else { return false }
        var components = path.split(separator: "/", omittingEmptySubsequences: false)
        if components.last?.isEmpty == true { components.removeLast() }
        return !components.isEmpty &&
            components.count <= maximumDepth &&
            components.allSatisfy { !$0.isEmpty && $0 != "." && $0 != ".." }
    }

    private static func isOrdinaryEntry(
        versionMadeBy: UInt16,
        externalAttributes: UInt32,
        path: String
    ) -> Bool {
        let host = versionMadeBy >> 8
        guard host == 3 else { return true }
        let mode = UInt16(externalAttributes >> 16)
        let fileType = mode & 0xf000
        if path.hasSuffix("/") { return fileType == 0 || fileType == 0x4000 }
        return fileType == 0 || fileType == 0x8000
    }

    private static func compressionRatio(expanded: UInt64, compressed: UInt64) -> UInt64 {
        guard expanded > 0 else { return 0 }
        guard compressed > 0 else { return UInt64.max }
        return (expanded + compressed - 1) / compressed
    }

    private static func slice(_ data: Data, _ offset: Int, _ count: Int) throws -> Data {
        guard offset >= 0, count >= 0, offset <= data.count, count <= data.count - offset else {
            throw FileTransferServerError.invalidFolderArchive
        }
        return data.subdata(in: offset..<(offset + count))
    }

    private static func read16(_ data: Data, _ offset: Int) throws -> UInt16 {
        let bytes = try slice(data, offset, 2)
        return UInt16(bytes[bytes.startIndex]) | UInt16(bytes[bytes.startIndex + 1]) << 8
    }

    private static func read32(_ data: Data, _ offset: Int) throws -> UInt32 {
        let bytes = try slice(data, offset, 4)
        return UInt32(bytes[bytes.startIndex]) |
            UInt32(bytes[bytes.startIndex + 1]) << 8 |
            UInt32(bytes[bytes.startIndex + 2]) << 16 |
            UInt32(bytes[bytes.startIndex + 3]) << 24
    }
}

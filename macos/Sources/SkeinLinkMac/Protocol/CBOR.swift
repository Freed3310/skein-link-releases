import Foundation

indirect enum CBORValue {
    case map([(String, CBORValue)])
    case array([CBORValue])
    case text(String)
    case bytes([UInt8])
    case uint(UInt64)
    case negative(UInt64)
    case bool(Bool)
    case null

    var uintValue: UInt64? {
        if case let .uint(v) = self { return v }
        return nil
    }

    var int64Value: Int64? {
        switch self {
        case let .uint(v): return Int64(exactly: v)
        case let .negative(argument):
            guard argument <= UInt64(Int64.max) else { return nil }
            return -1 - Int64(argument)
        default: return nil
        }
    }

    static func signed(_ value: Int64) -> CBORValue {
        value >= 0 ? .uint(UInt64(value)) : .negative(UInt64(-(value + 1)))
    }

    var textValue: String? {
        if case let .text(v) = self { return v }
        return nil
    }

    var bytesValue: [UInt8]? {
        if case let .bytes(v) = self { return v }
        return nil
    }

    var mapValue: [(String, CBORValue)]? {
        if case let .map(v) = self { return v }
        return nil
    }

    var arrayValue: [CBORValue]? {
        if case let .array(v) = self { return v }
        return nil
    }

    var boolValue: Bool? {
        if case let .bool(v) = self { return v }
        return nil
    }

    func field(_ key: String) -> CBORValue? {
        mapValue?.first { $0.0 == key }?.1
    }
}

enum CBORError: Error, CustomStringConvertible {
    case unexpectedEnd
    case unsupportedMajorType(UInt8)
    case malformed(String)

    var description: String {
        switch self {
        case .unexpectedEnd: return "Unexpected end of CBOR data"
        case let .unsupportedMajorType(m): return "Unsupported/unimplemented CBOR major type \(m)"
        case let .malformed(reason): return "Malformed CBOR: \(reason)"
        }
    }
}

enum CBOR {

    static func encode(_ value: CBORValue) -> Data {
        var data = Data()
        write(value, into: &data)
        return data
    }

    private static func write(_ value: CBORValue, into data: inout Data) {
        switch value {
        case let .map(entries):
            data.append(0xBF)
            for (key, v) in entries {
                writeTextString(key, into: &data)
                write(v, into: &data)
            }
            data.append(0xFF)
        case let .array(elements):
            data.append(0x9F)
            for v in elements {
                write(v, into: &data)
            }
            data.append(0xFF)
        case let .text(s):
            writeTextString(s, into: &data)
        case let .bytes(b):
            writeUnsigned(majorType: 2, value: UInt64(b.count), into: &data)
            data.append(contentsOf: b)
        case let .uint(v):
            writeUnsigned(majorType: 0, value: v, into: &data)
        case let .negative(argument):
            writeUnsigned(majorType: 1, value: argument, into: &data)
        case let .bool(value):
            data.append(value ? 0xF5 : 0xF4)
        case .null:
            data.append(0xF6)
        }
    }

    private static func writeTextString(_ s: String, into data: inout Data) {
        let utf8 = Array(s.utf8)
        writeUnsigned(majorType: 3, value: UInt64(utf8.count), into: &data)
        data.append(contentsOf: utf8)
    }

    private static func writeUnsigned(majorType: UInt8, value: UInt64, into data: inout Data) {
        let m = majorType << 5
        switch value {
        case 0...23:
            data.append(m | UInt8(value))
        case 24...0xFF:
            data.append(m | 24)
            data.append(UInt8(value))
        case 0x100...0xFFFF:
            data.append(m | 25)
            data.append(UInt8((value >> 8) & 0xFF))
            data.append(UInt8(value & 0xFF))
        case 0x1_0000...0xFFFF_FFFF:
            data.append(m | 26)
            for shift in stride(from: 24, through: 0, by: -8) {
                data.append(UInt8((value >> UInt64(shift)) & 0xFF))
            }
        default:
            data.append(m | 27)
            for shift in stride(from: 56, through: 0, by: -8) {
                data.append(UInt8((value >> UInt64(shift)) & 0xFF))
            }
        }
    }


    static func decode(_ data: Data) throws -> CBORValue {
        var cursor = Cursor(data: data)
        let value = try decodeValue(&cursor)
        guard cursor.isAtEnd else { throw CBORError.malformed("trailing bytes after top-level value") }
        return value
    }

    private struct Cursor {
        let data: Data
        var index: Data.Index

        init(data: Data) {
            self.data = data
            self.index = data.startIndex
        }

        mutating func readByte() throws -> UInt8 {
            guard index < data.endIndex else { throw CBORError.unexpectedEnd }
            defer { index = data.index(after: index) }
            return data[index]
        }

        mutating func readBytes(_ count: Int) throws -> [UInt8] {
            guard count >= 0, data.distance(from: index, to: data.endIndex) >= count else {
                throw CBORError.unexpectedEnd
            }
            let end = data.index(index, offsetBy: count)
            let bytes = Array(data[index..<end])
            index = end
            return bytes
        }

        func peekByte() -> UInt8? {
            index < data.endIndex ? data[index] : nil
        }

        var isAtEnd: Bool { index == data.endIndex }
    }

    private static func decodeValue(_ cursor: inout Cursor) throws -> CBORValue {
        let initial = try cursor.readByte()
        let majorType = initial >> 5
        let additionalInfo = initial & 0x1F

        switch majorType {
        case 0:
            let v = try readUnsignedTail(additionalInfo, &cursor)
            return .uint(v)
        case 1:
            return .negative(try readUnsignedTail(additionalInfo, &cursor))
        case 2:
            let length = try readUnsignedTail(additionalInfo, &cursor)
            guard let count = Int(exactly: length) else {
                throw CBORError.malformed("byte string length exceeds platform limits")
            }
            let bytes = try cursor.readBytes(count)
            return .bytes(bytes)
        case 3:
            let length = try readUnsignedTail(additionalInfo, &cursor)
            guard let count = Int(exactly: length) else {
                throw CBORError.malformed("text string length exceeds platform limits")
            }
            let bytes = try cursor.readBytes(count)
            guard let s = String(bytes: bytes, encoding: .utf8) else {
                throw CBORError.malformed("text string is not valid UTF-8")
            }
            return .text(s)
        case 4:
            guard additionalInfo == 31 else {
                throw CBORError.unsupportedMajorType(majorType)
            }
            var elements: [CBORValue] = []
            while cursor.peekByte() != 0xFF {
                elements.append(try decodeValue(&cursor))
            }
            _ = try cursor.readByte()
            return .array(elements)
        case 5:
            guard additionalInfo == 31 else {
                throw CBORError.unsupportedMajorType(majorType)
            }
            var entries: [(String, CBORValue)] = []
            while cursor.peekByte() != 0xFF {
                let keyValue = try decodeValue(&cursor)
                guard let key = keyValue.textValue else {
                    throw CBORError.malformed("map key is not a text string")
                }
                guard !entries.contains(where: { $0.0 == key }) else {
                    throw CBORError.malformed("duplicate map key: \(key)")
                }
                let value = try decodeValue(&cursor)
                entries.append((key, value))
            }
            _ = try cursor.readByte()
            return .map(entries)
        case 7:
            if additionalInfo == 20 {
                return .bool(false)
            }
            if additionalInfo == 21 {
                return .bool(true)
            }
            if additionalInfo == 22 {
                return .null
            }
            throw CBORError.unsupportedMajorType(majorType)
        default:
            throw CBORError.unsupportedMajorType(majorType)
        }
    }

    private static func readUnsignedTail(_ additionalInfo: UInt8, _ cursor: inout Cursor) throws -> UInt64 {
        switch additionalInfo {
        case 0...23:
            return UInt64(additionalInfo)
        case 24:
            return UInt64(try cursor.readByte())
        case 25:
            let bytes = try cursor.readBytes(2)
            return bytes.reduce(0) { ($0 << 8) | UInt64($1) }
        case 26:
            let bytes = try cursor.readBytes(4)
            return bytes.reduce(0) { ($0 << 8) | UInt64($1) }
        case 27:
            let bytes = try cursor.readBytes(8)
            return bytes.reduce(0) { ($0 << 8) | UInt64($1) }
        default:
            throw CBORError.malformed("unsupported additional info \(additionalInfo) for an unsigned integer")
        }
    }
}

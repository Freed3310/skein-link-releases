import Foundation

enum AoaProtocol {
    static let manufacturer = "Skein Link"
    static let model = "Skein Link Android"
    static let description = "Skein Link cable transport"
    static let version = "1.0"
    static let uri = "https://skeinlink.local"
    static let serial = "0000000000000001"

    static let stringIndexManufacturer: UInt16 = 0
    static let stringIndexModel: UInt16 = 1
    static let stringIndexDescription: UInt16 = 2
    static let stringIndexVersion: UInt16 = 3
    static let stringIndexURI: UInt16 = 4
    static let stringIndexSerial: UInt16 = 5

    static let requestGetProtocol: UInt8 = 51
    static let requestSendString: UInt8 = 52
    static let requestStart: UInt8 = 53

    static let requestTypeIn: UInt8 = 0xC0
    static let requestTypeOut: UInt8 = 0x40

    static let accessoryVendorID: UInt16 = 0x18D1
    static let accessoryProductID: UInt16 = 0x2D00
    static let accessoryProductIDWithADB: UInt16 = 0x2D01
    static let accessoryProductIDs: Set<UInt16> = [accessoryProductID, accessoryProductIDWithADB]

    static let minSupportedProtocol = 1

    static var identifyingStrings: [(index: UInt16, value: String)] {
        [
            (stringIndexManufacturer, manufacturer),
            (stringIndexModel, model),
            (stringIndexDescription, description),
            (stringIndexVersion, version),
            (stringIndexURI, uri),
            (stringIndexSerial, serial)
        ]
    }

    static func stringPayload(_ value: String) -> Data {
        Data(value.utf8) + Data([0])
    }

    static func supportsAccessoryMode(protocolVersion: Int) -> Bool {
        protocolVersion >= minSupportedProtocol
    }

    static func isAccessoryMode(vendorID: UInt16, productID: UInt16) -> Bool {
        vendorID == accessoryVendorID && accessoryProductIDs.contains(productID)
    }

    static func isAccessorySwitchCandidate(
        vendorID: UInt16,
        productID: UInt16,
        deviceClass: UInt8? = nil
    ) -> Bool {
        guard !isAccessoryMode(vendorID: vendorID, productID: productID) else { return false }
        if deviceClass == 0x09 { return false }
        if vendorID == 0x05AC { return false }
        return true
    }

    static func parseProtocolVersion(_ data: Data) -> Int? {
        guard data.count >= 2 else { return nil }
        let bytes = [UInt8](data)
        return Int(bytes[0]) | (Int(bytes[1]) << 8)
    }

    static func isBulkEndpoint(attributes: UInt8) -> Bool {
        (attributes & 0x03) == 0x02
    }

    static func isInputEndpoint(address: UInt8) -> Bool {
        (address & 0x80) != 0
    }
}

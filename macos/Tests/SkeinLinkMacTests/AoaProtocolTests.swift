import XCTest
@testable import SkeinLinkMac

final class AoaProtocolTests: XCTestCase {
    func testIdentifyingStringsAreNulTerminated() {
        XCTAssertEqual(AoaProtocol.stringPayload("ab"), Data([0x61, 0x62, 0x00]))
        XCTAssertEqual(AoaProtocol.stringPayload(AoaProtocol.model).last, 0)
    }

    func testHostSendsAllSixStringsInSpecOrder() {
        XCTAssertEqual(AoaProtocol.identifyingStrings.map(\.index), [0, 1, 2, 3, 4, 5])
        XCTAssertEqual(AoaProtocol.identifyingStrings.first?.value, AoaProtocol.manufacturer)
    }

    func testAccessoryModeRecognisedWithAndWithoutADB() {
        XCTAssertTrue(AoaProtocol.isAccessoryMode(vendorID: 0x18D1, productID: 0x2D00))
        XCTAssertTrue(AoaProtocol.isAccessoryMode(vendorID: 0x18D1, productID: 0x2D01))
    }

    func testAccessorySwitchCandidateAcceptsGooglePixelAndSkipsAccessoryHubsAndApple() {
        XCTAssertTrue(AoaProtocol.isAccessorySwitchCandidate(vendorID: 0x18D1, productID: 0x4EE7, deviceClass: 0x00))
        XCTAssertTrue(AoaProtocol.isAccessorySwitchCandidate(vendorID: 0x04E8, productID: 0x6860, deviceClass: 0x00))
        XCTAssertFalse(AoaProtocol.isAccessorySwitchCandidate(vendorID: 0x18D1, productID: 0x2D00, deviceClass: 0x00))
        XCTAssertFalse(AoaProtocol.isAccessorySwitchCandidate(vendorID: 0x18D1, productID: 0x2D01, deviceClass: 0x00))
        XCTAssertFalse(AoaProtocol.isAccessorySwitchCandidate(vendorID: 0x05AC, productID: 0x12A8, deviceClass: 0x00))
        XCTAssertFalse(AoaProtocol.isAccessorySwitchCandidate(vendorID: 0x2109, productID: 0x2817, deviceClass: 0x09))
    }

    func testNormalModeDeviceIsNotAccessory() {
        XCTAssertFalse(AoaProtocol.isAccessoryMode(vendorID: 0x04E8, productID: 0x6860))
        XCTAssertFalse(AoaProtocol.isAccessoryMode(vendorID: 0x18D1, productID: 0x4EE7))
    }

    func testProtocolVersionParsesLittleEndian() {
        XCTAssertEqual(AoaProtocol.parseProtocolVersion(Data([0x02, 0x00])), 2)
        XCTAssertEqual(AoaProtocol.parseProtocolVersion(Data([0x01, 0x00])), 1)
        XCTAssertNil(AoaProtocol.parseProtocolVersion(Data([0x01])))
    }

    func testProtocolVersionZeroMeansUnsupported() {
        XCTAssertFalse(AoaProtocol.supportsAccessoryMode(protocolVersion: 0))
        XCTAssertTrue(AoaProtocol.supportsAccessoryMode(protocolVersion: 1))
    }

    func testBulkEndpointDetection() {
        XCTAssertTrue(AoaProtocol.isBulkEndpoint(attributes: 0x02))
        XCTAssertFalse(AoaProtocol.isBulkEndpoint(attributes: 0x03))
        XCTAssertFalse(AoaProtocol.isBulkEndpoint(attributes: 0x00))
    }

    func testEndpointDirectionFromAddress() {
        XCTAssertTrue(AoaProtocol.isInputEndpoint(address: 0x81))
        XCTAssertFalse(AoaProtocol.isInputEndpoint(address: 0x01))
    }

    func testIdentifyingStringsAreTheAgreedContract() {
        XCTAssertEqual(AoaProtocol.manufacturer, "Skein Link")
        XCTAssertEqual(AoaProtocol.model, "Skein Link Android")
        XCTAssertEqual(AoaProtocol.version, "1.0")
    }
}

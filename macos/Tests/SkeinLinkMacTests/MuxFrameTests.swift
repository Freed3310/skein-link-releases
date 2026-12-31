import XCTest
@testable import SkeinLinkMac

final class MuxFrameTests: XCTestCase {
    func testControlRoundTripsWithZeroStream() throws {
        let decoded = try XCTUnwrap(MuxFrame.decode(MuxFrame.control(Data("сообщение".utf8))))
        XCTAssertEqual(decoded.kind, MuxFrame.kindControl)
        XCTAssertEqual(decoded.streamId, MuxFrame.controlStreamId)
        XCTAssertEqual(decoded.payload, Data("сообщение".utf8))
    }

    func testStreamIdentifiersSurviveTheRange() throws {
        for id: UInt32 in [0, 1, 2, 255, 256, 65_535, 16_777_216, UInt32(Int32.max)] {
            let decoded = try XCTUnwrap(MuxFrame.decode(MuxFrame.encode(kind: MuxFrame.kindData, streamId: id, payload: Data([7]))))
            XCTAssertEqual(decoded.streamId, id)
        }
    }

    func testEmptyPayloadIsLegal() throws {
        let decoded = try XCTUnwrap(MuxFrame.decode(MuxFrame.encode(kind: MuxFrame.kindClose, streamId: 4, payload: Data())))
        XCTAssertEqual(decoded.kind, MuxFrame.kindClose)
        XCTAssertTrue(decoded.payload.isEmpty)
    }

    func testEachSideAllocatesFromItsOwnHalf() {
        var mac = MuxFrame.firstStreamId(isInitiator: true)
        var android = MuxFrame.firstStreamId(isInitiator: false)
        var macIds = Set<UInt32>()
        var androidIds = Set<UInt32>()
        for _ in 0..<100 {
            macIds.insert(mac)
            androidIds.insert(android)
            mac = MuxFrame.nextStreamId(mac)
            android = MuxFrame.nextStreamId(android)
        }
        XCTAssertTrue(macIds.isDisjoint(with: androidIds))
        XCTAssertFalse(macIds.contains(MuxFrame.controlStreamId))
        XCTAssertFalse(androidIds.contains(MuxFrame.controlStreamId))
    }

    func testTruncatedOrUnknownFrameIsRejected() {
        XCTAssertNil(MuxFrame.decode(Data(count: 4)))
        XCTAssertNil(MuxFrame.decode(Data([9, 0, 0, 0, 0])))
    }

    func testHeaderLayoutMatchesTheKotlinContract() {
        let frame = MuxFrame.encode(kind: MuxFrame.kindData, streamId: 0x01020304, payload: Data([0xAA]))
        XCTAssertEqual([UInt8](frame), [2, 0x01, 0x02, 0x03, 0x04, 0xAA])
    }
}

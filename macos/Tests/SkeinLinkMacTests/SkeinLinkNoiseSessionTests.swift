import XCTest
@testable import SkeinLinkMac

final class SkeinLinkNoiseSessionTests: XCTestCase {
    func testDeterministicSkeinLinkV2VectorMatchesAndroidByteForByte() throws {
        func key(_ start: UInt8) throws -> BleX25519KeyPair {
            try BleX25519KeyPair(privateKeyRaw: Data((0..<32).map { start &+ UInt8($0) }))
        }
        let initiatorStatic = try key(0x00)
        let responderStatic = try key(0x40)
        let initiator = try SkeinLinkNoiseInitiator(
            localStatic: initiatorStatic,
            domain: SessionDomain.bleV2,
            expectedRemoteStaticPublicKey: responderStatic.publicKeyRaw,
            localEphemeral: try key(0x20)
        )
        let responder = try SkeinLinkNoiseResponder(
            localStatic: responderStatic,
            domain: SessionDomain.bleV2,
            expectedRemoteStaticPublicKey: initiatorStatic.publicKeyRaw,
            localEphemeral: try key(0x60)
        )

        let one = try initiator.messageOne()
        let two = try responder.receiveMessageOne(one)
        let three = try initiator.receiveMessageTwo(two)
        let finished = try responder.receiveMessageThree(three)
        let initiatorSession = try initiator.receiveFinished(finished.message)
        let i2r = try initiatorSession.sendCipher.encrypt(Data("golden-i2r".utf8))
        let r2i = try finished.session.sendCipher.encrypt(Data("golden-r2i".utf8))

        XCTAssertEqual(one, data("534b413201358072d6365880d1aeea329adf9121383851ed21a28e3b75e965d0d2cd166254"))
        XCTAssertEqual(
            two,
            data(
                "534b413202675dd574ed7789310b3d2e7681f3790b466c773b1521fecf36577958371ea52f" +
                    "7e1866de56d6c9b805d589b5e65bd14858f21fba6e576ce64993fbf55eb0045703b766a" +
                    "f1664dde30e648ab4ebf5688212807f8d3eb25eda125a2d17a81729a0"
            )
        )
        XCTAssertEqual(three, data("534b4132031dc00df062a51249321a8f8349c312567dc00ed837b5fc3fa4c72162d39a4973cf997040237ad47781060f8aafe19e3f6b4026cbeec9ed988f2fccef071e3f6a"))
        XCTAssertEqual(finished.message, data("534b41320400000000000000000000000068fab73bcb3b675dd90a85b1fe743bbcccf92635705cf7346a5300ee337f1647ba98acc178627a2cb859accf8669dfa218435d19f32baba299f45c1714843e30d1dc9a785262b07b6d"))
        XCTAssertEqual(initiatorSession.handshakeHash, data("f245bd5c184b7b70fab610f6c77c6b0088613a03751fd56e64dfc94834ddced4"))
        XCTAssertEqual(i2r, data("000000000000000000000000f9df90467f511b344c7de60ca2ebea5a2e064e32dcd34b0a4af9"))
        XCTAssertEqual(r2i, data("000000000000000000000001a583f4a67fd6a311cd0f75079652a0ea934e380c701f42353e08"))
    }

    func testV2EnvelopeFinishedAndRecordAADEstablishUsableSession() throws {
        let initiatorStatic = BleX25519KeyPair()
        let responderStatic = BleX25519KeyPair()
        let initiator = try SkeinLinkNoiseInitiator(
            localStatic: initiatorStatic,
            domain: SessionDomain.bleV2,
            expectedRemoteStaticPublicKey: responderStatic.publicKeyRaw
        )
        let responder = try SkeinLinkNoiseResponder(
            localStatic: responderStatic,
            domain: SessionDomain.bleV2,
            expectedRemoteStaticPublicKey: initiatorStatic.publicKeyRaw
        )

        let messageOne = try initiator.messageOne()
        let messageTwo = try responder.receiveMessageOne(messageOne)
        let messageThree = try initiator.receiveMessageTwo(messageTwo)
        let responderFinished = try responder.receiveMessageThree(messageThree)
        let initiatorSession = try initiator.receiveFinished(responderFinished.message)

        XCTAssertEqual(messageOne.count, 37)
        XCTAssertEqual(messageTwo.count, 101)
        XCTAssertEqual(messageThree.count, 69)
        XCTAssertEqual(responderFinished.message.count, 90)
        XCTAssertEqual(initiatorSession.remoteStaticPublicKey, responderStatic.publicKeyRaw)
        XCTAssertEqual(responderFinished.session.remoteStaticPublicKey, initiatorStatic.publicKeyRaw)
        XCTAssertEqual(initiatorSession.handshakeHash, responderFinished.session.handshakeHash)

        let initiatorRecord = try initiatorSession.sendCipher.encrypt(Data("hello".utf8))
        XCTAssertEqual(
            try responderFinished.session.receiveCipher.decrypt(initiatorRecord),
            Data("hello".utf8)
        )
        let responderRecord = try responderFinished.session.sendCipher.encrypt(Data("world".utf8))
        XCTAssertEqual(try initiatorSession.receiveCipher.decrypt(responderRecord), Data("world".utf8))
    }

    func testV1RawHandshakeUnknownDomainWrongPinAndTamperedFinishedFailClosed() throws {
        let initiatorStatic = BleX25519KeyPair()
        let responderStatic = BleX25519KeyPair()
        XCTAssertThrowsError(
            try SkeinLinkNoiseInitiator(
                localStatic: initiatorStatic,
                domain: SessionDomain.ble,
                expectedRemoteStaticPublicKey: responderStatic.publicKeyRaw
            )
        )

        let rawRejectingResponder = try SkeinLinkNoiseResponder(
            localStatic: responderStatic,
            domain: SessionDomain.bleV2,
            expectedRemoteStaticPublicKey: nil
        )
        XCTAssertThrowsError(try rawRejectingResponder.receiveMessageOne(Data(repeating: 0, count: 64)))

        let wrongType = Data("SKA2".utf8) + Data([2]) + Data(repeating: 0, count: 32)
        XCTAssertThrowsError(
            try SkeinLinkNoiseResponder(
                localStatic: responderStatic,
                domain: SessionDomain.bleV2,
                expectedRemoteStaticPublicKey: nil
            ).receiveMessageOne(wrongType)
        )
        let lowOrderKey = Data("SKA2".utf8) + Data([1]) + Data(repeating: 0, count: 32)
        XCTAssertThrowsError(
            try SkeinLinkNoiseResponder(
                localStatic: responderStatic,
                domain: SessionDomain.bleV2,
                expectedRemoteStaticPublicKey: nil
            ).receiveMessageOne(lowOrderKey)
        )

        let wrongPinInitiator = try SkeinLinkNoiseInitiator(
            localStatic: initiatorStatic,
            domain: SessionDomain.bleV2,
            expectedRemoteStaticPublicKey: Data(repeating: 1, count: 32)
        )
        let pinnedResponder = try SkeinLinkNoiseResponder(
            localStatic: responderStatic,
            domain: SessionDomain.bleV2,
            expectedRemoteStaticPublicKey: initiatorStatic.publicKeyRaw
        )
        XCTAssertThrowsError(
            try wrongPinInitiator.receiveMessageTwo(pinnedResponder.receiveMessageOne(wrongPinInitiator.messageOne()))
        )

        let finishedInitiator = try SkeinLinkNoiseInitiator(
            localStatic: initiatorStatic,
            domain: SessionDomain.bleV2,
            expectedRemoteStaticPublicKey: responderStatic.publicKeyRaw
        )
        let finishedResponder = try SkeinLinkNoiseResponder(
            localStatic: responderStatic,
            domain: SessionDomain.bleV2,
            expectedRemoteStaticPublicKey: initiatorStatic.publicKeyRaw
        )
        let messageTwo = try finishedResponder.receiveMessageOne(finishedInitiator.messageOne())
        let messageThree = try finishedInitiator.receiveMessageTwo(messageTwo)
        var finished = try finishedResponder.receiveMessageThree(messageThree).message
        finished[finished.index(before: finished.endIndex)] ^= 1
        XCTAssertThrowsError(try finishedInitiator.receiveFinished(finished))
    }

    func testDifferentTransportDomainsCannotCompleteHandshake() throws {
        let initiator = try SkeinLinkNoiseInitiator(
            localStatic: BleX25519KeyPair(),
            domain: SessionDomain.usbV2,
            expectedRemoteStaticPublicKey: nil
        )
        let responder = try SkeinLinkNoiseResponder(
            localStatic: BleX25519KeyPair(),
            domain: SessionDomain.bleV2,
            expectedRemoteStaticPublicKey: nil
        )

        XCTAssertThrowsError(
            try initiator.receiveMessageTwo(responder.receiveMessageOne(initiator.messageOne()))
        )
    }

    private func data(_ hex: String) -> Data {
        Data(stride(from: 0, to: hex.count, by: 2).map { offset in
            let start = hex.index(hex.startIndex, offsetBy: offset)
            let end = hex.index(start, offsetBy: 2)
            return UInt8(hex[start..<end], radix: 16)!
        })
    }
}

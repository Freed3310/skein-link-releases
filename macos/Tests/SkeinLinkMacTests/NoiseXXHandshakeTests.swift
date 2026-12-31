import CryptoKit
import XCTest
@testable import SkeinLinkMac

final class NoiseXXHandshakeTests: XCTestCase {
    func testRevision34CacophonyVectorMatchesByteForByte() throws {
        let initiator = NoiseXXHandshake.initiator(
            localStatic: try keyPair("e61ef9919cde45dd5f82166404bd08e38bceb5dfdfded0a34c8df7ed542214d1"),
            prologue: data("4a6f686e2047616c74"),
            localEphemeral: try keyPair("893e28b9dc6ca8d611ab664754b8ceb7bac5117349a4439a6b0569da977c464a")
        )
        let responder = NoiseXXHandshake.responder(
            localStatic: try keyPair("4a3acbfdb163dec651dfa3194dece676d437029c62a408b4c5ea9114246e4893"),
            prologue: data("4a6f686e2047616c74"),
            localEphemeral: try keyPair("bbdb4cdbd309f1a1f2e1456967fe288cadd6f712d65dc7b7793d5e63da6b375b")
        )

        let messageOne = try initiator.writeMessage(payload: data("4c756477696720766f6e204d69736573"))
        XCTAssertEqual(
            messageOne,
            data("ca35def5ae56cec33dc2036731ab14896bc4c75dbb07a61f879f8e3afa4c79444c756477696720766f6e204d69736573")
        )
        XCTAssertEqual(try responder.readMessage(messageOne), data("4c756477696720766f6e204d69736573"))

        let messageTwo = try responder.writeMessage(payload: data("4d757272617920526f746862617264"))
        XCTAssertEqual(
            messageTwo,
            data(
                "95ebc60d2b1fa672c1f46a8aa265ef51bfe38e7ccb39ec5be34069f144808843" +
                "81cbad1f276e038c48378ffce2b65285e08d6b68aaa3629a5a8639392490e5b9" +
                "bd5269c2f1e4f488ed8831161f19b7815528f8982ffe09be9b5c412f8a0db50f" +
                "8814c7194e83f23dbd8d162c9326ad"
            )
        )
        XCTAssertEqual(try initiator.readMessage(messageTwo), data("4d757272617920526f746862617264"))

        let messageThree = try initiator.writeMessage(payload: data("462e20412e20486179656b"))
        XCTAssertEqual(
            messageThree,
            data(
                "c7195ffacac1307ff99046f219750fc47693e23c3cb08b89c2af808b444850a80" +
                "ae475b9df0f169ae80a89be0865b57f58c9fea0d4ec82a286427402f113e4b6ae" +
                "769a1d95941d49b25030"
            )
        )
        XCTAssertEqual(try responder.readMessage(messageThree), data("462e20412e20486179656b"))

        XCTAssertTrue(initiator.isComplete)
        XCTAssertTrue(responder.isComplete)
        XCTAssertEqual(
            try initiator.handshakeHash(),
            data("c8e5f64e846193be2a834104c2a009868d6c9f3bd3c186299888b488b2f1f58e")
        )
        XCTAssertEqual(try initiator.handshakeHash(), try responder.handshakeHash())

        let initiatorKeys = try initiator.splitKeys()
        let responderKeys = try responder.splitKeys()
        XCTAssertEqual(initiatorKeys.sendKey, responderKeys.receiveKey)
        XCTAssertEqual(initiatorKeys.receiveKey, responderKeys.sendKey)
        XCTAssertEqual(
            try noiseTransportEncrypt(responderKeys.sendKey, counter: 0, plaintext: data("4361726c204d656e676572")),
            data("96763ed773f8e47bb3712f0e29b3060ffc956ffc146cee53d5e1df")
        )
        XCTAssertEqual(
            try noiseTransportEncrypt(initiatorKeys.sendKey, counter: 0, plaintext: data("4a65616e2d426170746973746520536179")),
            data("3e40f15f6f3a46ae446b253bf8b1d9ffb6ed9b174d272328ff91a7e2e5c79c07f5")
        )
    }

    func testTamperedSecondMessageAndWrongTurnFailClosed() throws {
        let initiator = NoiseXXHandshake.initiator(localStatic: BleX25519KeyPair(), prologue: Data([1]))
        let responder = NoiseXXHandshake.responder(localStatic: BleX25519KeyPair(), prologue: Data([1]))
        try responder.readMessage(initiator.writeMessage())
        var messageTwo = try responder.writeMessage()
        messageTwo[messageTwo.index(before: messageTwo.endIndex)] ^= 1

        XCTAssertThrowsError(try initiator.readMessage(messageTwo))
        XCTAssertThrowsError(try responder.writeMessage())
    }

    func testDifferentPrologueIsCryptographicallyRejected() throws {
        let initiator = NoiseXXHandshake.initiator(localStatic: BleX25519KeyPair(), prologue: Data([1]))
        let responder = NoiseXXHandshake.responder(localStatic: BleX25519KeyPair(), prologue: Data([2]))
        try responder.readMessage(initiator.writeMessage())

        XCTAssertThrowsError(try initiator.readMessage(responder.writeMessage()))
    }

    private func keyPair(_ hex: String) throws -> BleX25519KeyPair {
        try BleX25519KeyPair(privateKeyRaw: data(hex))
    }

    private func data(_ hex: String) -> Data {
        Data(stride(from: 0, to: hex.count, by: 2).map { offset in
            let start = hex.index(hex.startIndex, offsetBy: offset)
            let end = hex.index(start, offsetBy: 2)
            return UInt8(hex[start..<end], radix: 16)!
        })
    }

    private func noiseTransportEncrypt(_ key: Data, counter: UInt64, plaintext: Data) throws -> Data {
        var nonceBytes = Data(repeating: 0, count: 12)
        for index in 0..<8 {
            nonceBytes[4 + index] = UInt8((counter >> UInt64(8 * index)) & 0xFF)
        }
        let sealed = try ChaChaPoly.seal(
            plaintext,
            using: SymmetricKey(data: key),
            nonce: ChaChaPoly.Nonce(data: nonceBytes)
        )
        return sealed.ciphertext + sealed.tag
    }
}

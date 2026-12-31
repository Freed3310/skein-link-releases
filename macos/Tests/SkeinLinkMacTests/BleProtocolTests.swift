import XCTest
@testable import SkeinLinkMac

final class BleProtocolTests: XCTestCase {
    func testEncryptedBleDataDoesNotDependOnAttAcknowledgements() {
        XCTAssertEqual(BleWriteDeliveryMode.encryptedPayload, .unacknowledged)
        XCTAssertEqual(
            BleWriteDeliveryMode.controlHandshake(supportsWriteWithoutResponse: true),
            .unacknowledged
        )
        XCTAssertEqual(
            BleWriteDeliveryMode.controlHandshake(supportsWriteWithoutResponse: false),
            .acknowledged,
            "older Android builds remain compatible"
        )
    }

    func testBleStartupSyncWaitsForCatalogOnlyWithoutLan() {
        var gate = BleStartupSyncGate()

        XCTAssertTrue(gate.begin(hasActiveLanConnection: true))
        XCTAssertFalse(gate.isWaitingForCatalog)
        XCTAssertFalse(gate.catalogCompleted())

        XCTAssertFalse(gate.begin(hasActiveLanConnection: false))
        XCTAssertTrue(gate.isWaitingForCatalog)
        XCTAssertTrue(gate.catalogCompleted())
        XCTAssertFalse(gate.isWaitingForCatalog)
        XCTAssertFalse(gate.catalogCompleted(), "one catalog must flush startup state only once")
    }

    func testBleStartupSyncFallbackAlsoFlushesOnlyOnce() {
        var gate = BleStartupSyncGate()

        XCTAssertFalse(gate.begin(hasActiveLanConnection: false))
        XCTAssertTrue(gate.fallbackExpired())
        XCTAssertFalse(gate.fallbackExpired())
    }

    func testCipherUsesAndroidNonceLayoutAndRejectsTampering() throws {
        let key = Data(0..<32)
        let sender = try BleSessionCipher(key: key)
        let receiver = try BleSessionCipher(key: key)
        let first = try sender.encrypt(Data("hello over BLE".utf8))
        let second = try sender.encrypt(Data("hello over BLE".utf8))

        XCTAssertEqual(first.prefix(12), Data(repeating: 0, count: 12))
        XCTAssertEqual(second.prefix(11), Data(repeating: 0, count: 11))
        XCTAssertEqual(second[11], 1)
        XCTAssertEqual(try receiver.decrypt(first), Data("hello over BLE".utf8))
        XCTAssertThrowsError(try receiver.decrypt(first), "an already accepted nonce must be rejected")
        XCTAssertEqual(
            try BleSessionCipher(key: key).decrypt(second),
            Data("hello over BLE".utf8),
            "a dropped earlier message must not break a later authenticated counter"
        )

        var tampered = first
        tampered[tampered.index(before: tampered.endIndex)] ^= 1
        XCTAssertThrowsError(try BleSessionCipher(key: key).decrypt(tampered))
    }

    func testCipherCounterCannotWrapAndReuseNonceZero() throws {
        let cipher = try BleSessionCipher(
            key: Data(0..<32),
            initialEncryptionCounter: UInt64.max
        )

        XCTAssertThrowsError(try cipher.encrypt(Data()))
        XCTAssertThrowsError(try cipher.encrypt(Data()))
    }

    func testFrameEncodingMatchesSixByteBigEndianHeader() throws {
        let frame = BleFrame(
            messageId: 0x1234,
            sequence: 0x0102,
            total: 0x0304,
            data: Data([0xAA, 0xBB])
        )
        let encoded = BleFrameCodec.encode(frame)
        XCTAssertEqual(encoded, Data([0x12, 0x34, 0x01, 0x02, 0x03, 0x04, 0xAA, 0xBB]))
        XCTAssertEqual(try BleFrameCodec.decode(encoded), frame)
    }

    func testChunkingAndOutOfOrderReassembly() throws {
        let payload = Data(0..<23)
        let chunks = try BleFrameCodec.chunk(messageId: 42, payload: payload, maxChunkDataSize: 7)
        XCTAssertEqual(chunks.count, 4)
        XCTAssertEqual(chunks.map(\.sequence), [0, 1, 2, 3])
        XCTAssertTrue(chunks.allSatisfy { $0.total == 4 })

        let reassembler = BleFrameReassembler()
        XCTAssertNil(try reassembler.accept(chunks[2]))
        XCTAssertNil(try reassembler.accept(chunks[0]))
        XCTAssertNil(try reassembler.accept(chunks[3]))
        XCTAssertEqual(try reassembler.accept(chunks[1]), payload)
    }

    func testReassemblerBoundsIncompleteMessagesAndPayloadSize() throws {
        let bounded = BleFrameReassembler(
            maximumPendingMessages: 1,
            maximumChunksPerMessage: 2,
            maximumPayloadSize: 3
        )
        XCTAssertNil(try bounded.accept(BleFrame(messageId: 1, sequence: 0, total: 2, data: Data([1]))))
        XCTAssertThrowsError(
            try bounded.accept(BleFrame(messageId: 2, sequence: 0, total: 2, data: Data([1])))
        )
        bounded.reset()
        XCTAssertThrowsError(
            try bounded.accept(BleFrame(messageId: 1, sequence: 0, total: 1, data: Data([1, 2, 3, 4])))
        )
    }

    func testPeerIdentityUsesTrustOnFirstUseAndRejectsReplacement() throws {
        let service = "com.skeinlink.tests.ble.\(UUID().uuidString)"
        let account = "android"
        let first = Data(repeating: 1, count: 32)
        let replacement = Data(repeating: 2, count: 32)
        let store = try BlePeerIdentityStore(service: service, account: account)
        defer { try? store.clear() }

        try store.verifyOrEnroll(first)
        XCTAssertEqual(store.pinnedPublicKey, first)
        let pairedAt = try XCTUnwrap(store.pinCreationDate)
        try store.verifyOrEnroll(first)
        let reloaded = try BlePeerIdentityStore(service: service, account: account)
        XCTAssertEqual(reloaded.pinnedPublicKey, first)
        XCTAssertEqual(reloaded.pinCreationDate, pairedAt)
        XCTAssertThrowsError(try store.verifyOrEnroll(replacement))
    }

    func testSasConfirmedEnrollmentCanReplaceAnOrphanedPeerIdentity() throws {
        let service = "com.skeinlink.tests.ble.\(UUID().uuidString)"
        let account = "android"
        let orphaned = Data(repeating: 1, count: 32)
        let confirmed = Data(repeating: 2, count: 32)
        let store = try BlePeerIdentityStore(service: service, account: account)
        defer { try? store.clear() }

        try store.verifyOrEnroll(orphaned)
        try store.enrollAfterSasConfirmation(confirmed)

        XCTAssertEqual(store.pinnedPublicKey, confirmed)
        XCTAssertEqual(try BlePeerIdentityStore(service: service, account: account).pinnedPublicKey, confirmed)
        XCTAssertNoThrow(try store.verifyOrEnroll(confirmed))
    }

    func testPeripheralCooldownSuppressesByFailureKindAndExpires() {
        var tracker = BlePeripheralCooldownTracker()
        let now = Date(timeIntervalSince1970: 1_000)
        let rejected = UUID()
        let timedOut = UUID()
        let incompatible = UUID()
        let dropped = UUID()

        tracker.recordFailure(for: rejected, kind: .handshakeRejected, now: now)
        tracker.recordFailure(for: timedOut, kind: .timeout, now: now)
        tracker.recordFailure(for: incompatible, kind: .incompatibleService, now: now)
        tracker.recordFailure(for: dropped, kind: .disconnectedDuringHandshake, now: now)

        XCTAssertTrue(tracker.isSuppressed(rejected, now: now.addingTimeInterval(44)))
        XCTAssertFalse(tracker.isSuppressed(rejected, now: now.addingTimeInterval(45)))
        XCTAssertTrue(tracker.isSuppressed(timedOut, now: now.addingTimeInterval(14)))
        XCTAssertFalse(tracker.isSuppressed(timedOut, now: now.addingTimeInterval(15)))
        XCTAssertTrue(tracker.isSuppressed(incompatible, now: now.addingTimeInterval(14)))
        XCTAssertFalse(tracker.isSuppressed(incompatible, now: now.addingTimeInterval(15)))
        XCTAssertTrue(tracker.isSuppressed(dropped, now: now.addingTimeInterval(9)))
        XCTAssertFalse(tracker.isSuppressed(dropped, now: now.addingTimeInterval(10)))

        XCTAssertEqual(tracker.earliestExpiry(after: now), now.addingTimeInterval(10))

        tracker.pruneExpired(now: now.addingTimeInterval(15))
        XCTAssertEqual(tracker.earliestExpiry(after: now.addingTimeInterval(15)), now.addingTimeInterval(45))

        tracker.clear(for: rejected)
        XCTAssertFalse(tracker.isSuppressed(rejected, now: now.addingTimeInterval(20)))
        XCTAssertNil(tracker.earliestExpiry(after: now.addingTimeInterval(20)))

        tracker.recordFailure(for: timedOut, kind: .timeout, now: now)
        tracker.clearAll()
        XCTAssertFalse(tracker.isSuppressed(timedOut, now: now))
    }

}

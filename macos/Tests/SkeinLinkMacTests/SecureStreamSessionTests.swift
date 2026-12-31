import XCTest
@testable import SkeinLinkMac

private final class MemoryPipe: @unchecked Sendable {
    private var buffer = Data()
    private var closed = false
    private let lock = NSCondition()

    func write(_ data: Data) {
        lock.lock()
        defer { lock.unlock() }
        buffer.append(data)
        lock.broadcast()
    }

    func close() {
        lock.lock()
        defer { lock.unlock() }
        closed = true
        lock.broadcast()
    }

    func read(exactly count: Int) -> Data? {
        lock.lock()
        defer { lock.unlock() }
        while buffer.count < count {
            if closed { return nil }
            lock.wait()
        }
        let result = Data(buffer.prefix(count))
        buffer = Data(buffer.dropFirst(count))
        return result
    }
}

private final class LoopbackStream: ByteStream, @unchecked Sendable {
    private let inbound: MemoryPipe
    private let outbound: MemoryPipe

    init(inbound: MemoryPipe, outbound: MemoryPipe) {
        self.inbound = inbound
        self.outbound = outbound
    }

    func read(exactly count: Int) throws -> Data? { inbound.read(exactly: count) }
    func write(_ data: Data) throws { outbound.write(data) }
    func closeOutbound() { outbound.close() }
}

final class SecureStreamSessionTests: XCTestCase {
    private func connectedPair(
        initiatorDomain: Data = SessionDomain.usbV2,
        responderDomain: Data = SessionDomain.usbV2,
        initiatorExpectedRemoteStatic: Data? = nil,
        responderExpectedRemoteStatic: Data? = nil
    ) throws -> (initiator: SecureStreamSession, responder: SecureStreamSession, wire: LoopbackStream) {
        let macToAndroid = MemoryPipe()
        let androidToMac = MemoryPipe()
        let initiatorStream = LoopbackStream(inbound: androidToMac, outbound: macToAndroid)
        let responderStream = LoopbackStream(inbound: macToAndroid, outbound: androidToMac)
        let initiatorStatic = BleX25519KeyPair()
        let responderStatic = BleX25519KeyPair()
        let expectedByInitiator = initiatorExpectedRemoteStatic ?? responderStatic.publicKeyRaw
        let expectedByResponder = responderExpectedRemoteStatic ?? initiatorStatic.publicKeyRaw

        var initiator: SecureStreamSession?
        var responder: SecureStreamSession?
        var failure: Error?

        let group = DispatchGroup()
        group.enter()
        DispatchQueue.global().async {
            do {
                initiator = try SecureStreamSession.handshake(
                    stream: initiatorStream,
                    localStatic: initiatorStatic,
                    isInitiator: true,
                    domainSeparator: initiatorDomain,
                    expectedRemoteStaticPublicKey: expectedByInitiator
                )
            } catch {
                failure = error
                initiatorStream.closeOutbound()
            }
            group.leave()
        }
        group.enter()
        DispatchQueue.global().async {
            do {
                responder = try SecureStreamSession.handshake(
                    stream: responderStream,
                    localStatic: responderStatic,
                    isInitiator: false,
                    domainSeparator: responderDomain,
                    expectedRemoteStaticPublicKey: expectedByResponder
                )
            } catch {
                failure = error
                responderStream.closeOutbound()
            }
            group.leave()
        }
        XCTAssertEqual(group.wait(timeout: .now() + 10), .success, "рукопожатие не завершилось")
        if let failure { throw failure }
        return (try XCTUnwrap(initiator), try XCTUnwrap(responder), initiatorStream)
    }

    func testBothSidesExchangeFrames() throws {
        let (initiator, responder, _) = try connectedPair()
        try initiator.writeFrame(Data("привет с Mac".utf8))
        XCTAssertEqual(try responder.readFrame(), Data("привет с Mac".utf8))

        try responder.writeFrame(Data("привет с Android".utf8))
        XCTAssertEqual(try initiator.readFrame(), Data("привет с Android".utf8))
    }

    func testFrameOrderIsPreserved() throws {
        let (initiator, responder, _) = try connectedPair()
        for index in 0..<50 { try initiator.writeFrame(Data("frame-\(index)".utf8)) }
        for index in 0..<50 {
            XCTAssertEqual(try responder.readFrame(), Data("frame-\(index)".utf8))
        }
    }

    func testEmptyAndLargeFramesSurvive() throws {
        let (initiator, responder, _) = try connectedPair()
        try initiator.writeFrame(Data())
        XCTAssertEqual(try responder.readFrame(), Data())

        let large = Data((0..<(256 * 1024)).map { UInt8($0 % 251) })
        try initiator.writeFrame(large)
        XCTAssertEqual(try responder.readFrame(), large)
    }

    func testCleanEndOfStreamReadsAsNil() throws {
        let (initiator, responder, wire) = try connectedPair()
        try initiator.writeFrame(Data("last".utf8))
        XCTAssertEqual(try responder.readFrame(), Data("last".utf8))
        wire.closeOutbound()
        XCTAssertNil(try responder.readFrame())
    }

    func testUsbDomainDiffersFromBleDefault() {
        XCTAssertNotEqual(SessionDomain.usbV2, SessionDomain.bleV2)
    }

    func testCloudDomainDiffersFromLocalTransports() {
        XCTAssertNotEqual(SessionDomain.cloudV2, SessionDomain.usbV2)
        XCTAssertNotEqual(SessionDomain.cloudV2, SessionDomain.bleV2)
    }

    func testCloudHandshakeRejectsUnpinnedRemoteStaticIdentity() {
        let unrelated = BleX25519KeyPair()

        XCTAssertThrowsError(
            try connectedPair(
                initiatorDomain: SessionDomain.cloudV2,
                responderDomain: SessionDomain.cloudV2,
                responderExpectedRemoteStatic: unrelated.publicKeyRaw
            )
        )
    }
}

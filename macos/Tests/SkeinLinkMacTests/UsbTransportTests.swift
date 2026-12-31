import IOKit
import XCTest
@testable import SkeinLinkMac

@MainActor
final class UsbTransportTests: XCTestCase {
    func testDefaultOrderPutsUsbFirst() {
        let store = TransportPriorityStore(defaults: freshDefaults())
        XCTAssertTrue(store.prefers(TransportPriority.usb, over: TransportPriority.lan))
        XCTAssertTrue(store.prefers(TransportPriority.lan, over: TransportPriority.ble))
    }

    func testDefaultMigrationSparesADeliberateOrder() {
        XCTAssertEqual(TransportPriority.migrateDefault(TransportPriority.legacyDefault), TransportPriority.default)

        let chosen = [
            TransportPriority.ble,
            TransportPriority.lan,
            TransportPriority.usb,
            TransportPriority.hotspot,
            TransportPriority.cloud,
        ]
        XCTAssertEqual(
            TransportPriority.migrateDefault(chosen),
            [TransportPriority.ble, TransportPriority.lan, TransportPriority.cloud, TransportPriority.usb]
        )
    }

    func testSessionMagicMatchesTheAndroidContract() {
        XCTAssertEqual(SecureStreamSession.sessionMagic, Data("SKLNK-U2".utf8))
    }

    func testUserCanRaiseUsbAboveLan() {
        let store = TransportPriorityStore(defaults: freshDefaults())
        store.setOrder([TransportPriority.usb, TransportPriority.lan, TransportPriority.ble, TransportPriority.hotspot])
        XCTAssertTrue(store.prefers(TransportPriority.usb, over: TransportPriority.lan))
    }

    func testBluetoothOnlyMigrationPutsBleAboveUsb() {
        let order = TransportPriority.fromLegacyPreference("bluetoothOnly")
        let store = TransportPriorityStore(defaults: freshDefaults())
        store.setOrder(order)
        XCTAssertTrue(store.prefers(TransportPriority.ble, over: TransportPriority.usb))
        XCTAssertTrue(store.prefers(TransportPriority.ble, over: TransportPriority.lan))
    }

    func testUsbWasAlreadyPartOfTheOrderBeforePhase12() {
        XCTAssertTrue(TransportPriority.all.contains(TransportPriority.usb))
        XCTAssertEqual(TransportPriority.normalize([]), TransportPriority.default)
    }

    func testHomeSelectsConnectedUsbUsingTheSharedPriorityRule() {
        XCTAssertEqual(
            selectedTransportId(
                order: [TransportPriority.usb, TransportPriority.lan, TransportPriority.ble, TransportPriority.hotspot],
                connected: [TransportPriority.usb, TransportPriority.ble]
            ),
            TransportPriority.usb
        )
    }

    func testHomeKeepsBleWhenUserPlacedItAboveConnectedUsb() {
        XCTAssertEqual(
            selectedTransportId(
                order: [TransportPriority.ble, TransportPriority.usb, TransportPriority.lan, TransportPriority.hotspot],
                connected: [TransportPriority.usb, TransportPriority.ble]
            ),
            TransportPriority.ble
        )
    }

    func testBulkTransportIsSuppressedWhileBleIsActiveAndFallsBackOtherwise() {
        let bleFirst = [
            TransportPriority.ble,
            TransportPriority.usb,
            TransportPriority.lan,
            TransportPriority.cloud,
        ]
        XCTAssertEqual(
            selectedTransportId(
                order: bleFirst,
                connected: [TransportPriority.ble, TransportPriority.usb, TransportPriority.lan, TransportPriority.cloud]
            ),
            TransportPriority.ble
        )
        XCTAssertNil(
            selectedBulkTransportId(
                order: bleFirst,
                connected: [TransportPriority.ble, TransportPriority.usb, TransportPriority.lan, TransportPriority.cloud]
            )
        )
        XCTAssertEqual(
            selectedBulkTransportId(
                order: bleFirst,
                connected: [TransportPriority.usb, TransportPriority.lan, TransportPriority.cloud]
            ),
            TransportPriority.usb
        )
        XCTAssertEqual(
            selectedBulkTransportId(
                order: bleFirst,
                connected: [TransportPriority.lan, TransportPriority.cloud]
            ),
            TransportPriority.lan
        )
        XCTAssertEqual(
            selectedBulkTransportId(
                order: bleFirst,
                connected: [TransportPriority.cloud]
            ),
            TransportPriority.cloud
        )
        XCTAssertEqual(
            selectedBulkTransportId(
                order: TransportPriority.default,
                connected: [TransportPriority.usb, TransportPriority.ble]
            ),
            TransportPriority.usb
        )
    }

    func testInternetGroupUsesCloudBeforeLowerPriorityBle() {
        XCTAssertEqual(
            selectedTransportId(
                order: TransportPriority.default,
                connected: [TransportPriority.cloud, TransportPriority.ble]
            ),
            TransportPriority.cloud
        )
        XCTAssertEqual(
            selectedTransportId(order: TransportPriority.default, connected: [TransportPriority.cloud]),
            TransportPriority.cloud
        )
    }

    func testInternetGroupAlwaysKeepsLanAheadOfCloud() {
        XCTAssertEqual(
            selectedTransportId(
                order: [
                    TransportPriority.cloud,
                    TransportPriority.usb,
                    TransportPriority.lan,
                    TransportPriority.ble,
                    TransportPriority.hotspot,
                ],
                connected: [TransportPriority.cloud, TransportPriority.lan]
            ),
            TransportPriority.lan
        )
    }

    func testVisiblePriorityCollapsesLanAndCloudAndHidesHotspot() {
        XCTAssertEqual(
            TransportPriority.visibleOrder([
                TransportPriority.usb,
                TransportPriority.lan,
                TransportPriority.ble,
                TransportPriority.hotspot,
                TransportPriority.cloud,
            ]),
            [TransportPriority.usb, TransportPriority.lan, TransportPriority.ble]
        )
        XCTAssertEqual(
            TransportPriority.normalize([TransportPriority.ble, TransportPriority.lan, TransportPriority.usb]),
            [TransportPriority.ble, TransportPriority.lan, TransportPriority.cloud, TransportPriority.usb]
        )
    }

    func testSelectionFallsThroughAndReturnsToRecoveredPriorities() {
        let order = [
            TransportPriority.lan,
            TransportPriority.cloud,
            TransportPriority.ble,
            TransportPriority.usb,
            TransportPriority.hotspot,
        ]

        XCTAssertEqual(
            selectedTransportId(
                order: order,
                connected: [TransportPriority.lan, TransportPriority.cloud, TransportPriority.ble]
            ),
            TransportPriority.lan
        )
        XCTAssertEqual(
            selectedTransportId(
                order: order,
                connected: [TransportPriority.cloud, TransportPriority.ble]
            ),
            TransportPriority.cloud
        )
        XCTAssertEqual(
            selectedTransportId(order: order, connected: [TransportPriority.ble]),
            TransportPriority.ble
        )
        XCTAssertEqual(
            selectedTransportId(
                order: order,
                connected: [TransportPriority.cloud, TransportPriority.ble]
            ),
            TransportPriority.cloud
        )
        XCTAssertEqual(
            selectedTransportId(
                order: order,
                connected: [TransportPriority.lan, TransportPriority.cloud, TransportPriority.ble]
            ),
            TransportPriority.lan
        )
    }

    func testDelayedFallbackTrafficCannotDiscardRecoveredLan() {
        let now = Date(timeIntervalSince1970: 100)
        for source in [TransportPriority.cloud, TransportPriority.ble, TransportPriority.usb] {
            for age in [0.0, 2.0, 9.999] {
                XCTAssertFalse(fallbackTrafficCanSupersedeLan(
                    source,
                    lastLanActivity: now.addingTimeInterval(-age),
                    now: now,
                    lanSilenceThreshold: 10
                ))
            }
        }
    }

    func testRepeatedCloudPacketsCannotDiscardHeartbeatingLan() {
        let started = Date(timeIntervalSince1970: 100)
        for tick in 0 ..< 600 {
            let now = started.addingTimeInterval(Double(tick) / 10)
            let lastHeartbeat = started.addingTimeInterval(Double(tick / 50) * 5)
            XCTAssertFalse(fallbackTrafficCanSupersedeLan(
                TransportPriority.cloud, lastLanActivity: lastHeartbeat,
                now: now, lanSilenceThreshold: 10
            ))
        }
    }

    func testAuthenticatedFallbackTrafficDiscardsOnlyAStaleLanSession() {
        let now = Date(timeIntervalSince1970: 100)
        let staleLanActivity = now.addingTimeInterval(-10)

        for fallback in [TransportPriority.cloud, TransportPriority.ble, TransportPriority.usb] {
            XCTAssertTrue(
                fallbackTrafficCanSupersedeLan(
                    fallback,
                    lastLanActivity: staleLanActivity,
                    now: now,
                    lanSilenceThreshold: 10
                )
            )
        }
        XCTAssertFalse(
            fallbackTrafficCanSupersedeLan(
                TransportPriority.lan,
                lastLanActivity: staleLanActivity,
                now: now,
                lanSilenceThreshold: 10
            )
        )
        XCTAssertFalse(
            fallbackTrafficCanSupersedeLan(
                nil,
                lastLanActivity: staleLanActivity,
                now: now,
                lanSilenceThreshold: 10
            )
        )
    }

    func testInternetTrafficImmediatelyDiscardsLanWithoutActivityHistory() {
        XCTAssertTrue(
            fallbackTrafficCanSupersedeLan(
                TransportPriority.cloud,
                lastLanActivity: nil,
                now: Date(timeIntervalSince1970: 100),
                lanSilenceThreshold: 10
            )
        )
    }

    func testRelaySettingWireRoundTripAndStaleUpdate() throws {
        let saved = RelaySetting(address: "relay.example.com:443", updatedAt: 100)
        let cleared = RelaySetting(address: "", updatedAt: 101)
        let suite = "com.skeinlink.tests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = PeerSettingsVersionStore(defaults: defaults)
        let snapshot = PeerSettingsSnapshot(
            historyLimit: 20, clipboardSyncEnabled: true, notificationsEnabled: true, disabledNotificationAppIds: []
        )
        let message = store.outgoingMessage(snapshot: snapshot, localOriginDeviceId: "test", relay: saved)
        let decoded = try MessageCodec.decode(MessageCodec.encode(message))
        guard case .syncSettings(_, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, let relay, let revision) = decoded else {
            return XCTFail("Expected a settings snapshot")
        }

        XCTAssertEqual(RelaySetting.receive(address: relay, updatedAt: revision, current: nil), saved)
        XCTAssertEqual(RelaySetting.receive(address: "", updatedAt: 101, current: saved), cleared)
        XCTAssertNil(RelaySetting.receive(address: relay, updatedAt: revision, current: cleared))
        XCTAssertNil(RelaySetting.receive(address: nil, updatedAt: nil, current: saved))
    }

    func testCloudRelayConfigurationRequiresAndValidatesUserAddress() {
        let address = CloudRelayConfiguration.normalizedAddress(" Relay.Example.COM:443 ")
        XCTAssertEqual(address, "relay.example.com:443")
        XCTAssertEqual(CloudRelayConfiguration.endpoint(address), CloudRelayEndpoint(host: "relay.example.com", port: 443))
        XCTAssertEqual(CloudRelayConfiguration.normalizedAddress("relay.example.com"), "relay.example.com:58000")
        XCTAssertEqual(CloudRelayConfiguration.normalizedAddress("   "), "")
        XCTAssertNil(CloudRelayConfiguration.endpoint(nil))
        XCTAssertNil(CloudRelayConfiguration.endpoint(""))
        for invalid in ["https://example.com", "user@example.com", "example.com:0", "example.com:65536"] {
            XCTAssertNil(CloudRelayConfiguration.normalizedAddress(invalid))
        }
    }

    func testCloudRendezvousIsSymmetricAndPairScoped() throws {
        let mac = BleX25519KeyPair()
        let android = BleX25519KeyPair()
        let fromMac = try CloudRendezvous.channelId(
            pairId: "mac-1",
            localStatic: mac,
            remoteStaticPublicKey: android.publicKeyRaw
        )
        let fromAndroid = try CloudRendezvous.channelId(
            pairId: "mac-1",
            localStatic: android,
            remoteStaticPublicKey: mac.publicKeyRaw
        )
        XCTAssertEqual(fromMac, fromAndroid)
        XCTAssertNotEqual(
            fromMac,
            try CloudRendezvous.channelId(
                pairId: "mac-2",
                localStatic: mac,
                remoteStaticPublicKey: android.publicKeyRaw
            )
        )
    }

    func testCloudRendezvousServiceChannelsAreSymmetricAndIsolated() throws {
        let mac = BleX25519KeyPair()
        let android = BleX25519KeyPair()
        let macFiles = try CloudRendezvous.channelId(
            pairId: "mac-1",
            localStatic: mac,
            remoteStaticPublicKey: android.publicKeyRaw,
            service: "files"
        )
        let androidFiles = try CloudRendezvous.channelId(
            pairId: "mac-1",
            localStatic: android,
            remoteStaticPublicKey: mac.publicKeyRaw,
            service: "files"
        )
        let mirror = try CloudRendezvous.channelId(
            pairId: "mac-1",
            localStatic: mac,
            remoteStaticPublicKey: android.publicKeyRaw,
            service: "mirror"
        )
        let camera = try CloudRendezvous.channelId(
            pairId: "mac-1",
            localStatic: mac,
            remoteStaticPublicKey: android.publicKeyRaw,
            service: "camera"
        )
        let control = try CloudRendezvous.channelId(
            pairId: "mac-1",
            localStatic: mac,
            remoteStaticPublicKey: android.publicKeyRaw
        )

        XCTAssertEqual(macFiles, androidFiles)
        XCTAssertNotEqual(macFiles, mirror)
        XCTAssertNotEqual(macFiles, camera)
        XCTAssertNotEqual(mirror, camera)
        XCTAssertNotEqual(macFiles, control)
    }

    func testCloudRelayCredentialMatchesCrossPlatformVector() throws {
        let local = try BleX25519KeyPair(
            privateKeyRaw: data(hex: "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f")
        )
        let remotePublic = data(hex: "358072d6365880d1aeea329adf9121383851ed21a28e3b75e965d0d2cd166254")

        let credential = try CloudRendezvous.credential(
            pairId: "mac-1",
            localStatic: local,
            remoteStaticPublicKey: remotePublic,
            service: "files",
            epoch: 42
        )

        XCTAssertEqual(
            credential.proof,
            data(hex: "000000000000002a705aa7693108d5147680bbe50131888228aedc1fee75ceba")
        )
        XCTAssertEqual(
            credential.channelId,
            data(hex: "a704c8bdbdb25421343cf0f33c074d0068979c9d3e5861757c897b35a497c566")
        )

        let requestCredential = try CloudRendezvous.credential(
            pairId: "mac-1",
            localStatic: local,
            remoteStaticPublicKey: remotePublic,
            service: "files",
            epoch: 42,
            requestId: "request-1"
        )
        XCTAssertEqual(
            requestCredential.proof,
            data(hex: "000000000000002a705aa7693108d5147680bbe501bb63359a4c33b78a42fe6c")
        )
        XCTAssertEqual(
            requestCredential.channelId,
            data(hex: "e58cb6f1ed203d09144c178d3260bf7552992756d584b9f5a61da36e316c86c2")
        )
    }

    func testCloudDataRequestIdsProduceSymmetricIsolatedChannels() throws {
        let android = BleX25519KeyPair()
        let mac = BleX25519KeyPair()
        let first = try CloudRendezvous.credential(
            pairId: "mac-1",
            localStatic: android,
            remoteStaticPublicKey: mac.publicKeyRaw,
            service: "files",
            epoch: 42,
            requestId: "request-1"
        )
        let matching = try CloudRendezvous.credential(
            pairId: "mac-1",
            localStatic: mac,
            remoteStaticPublicKey: android.publicKeyRaw,
            service: "files",
            epoch: 42,
            requestId: "request-1"
        )
        let next = try CloudRendezvous.credential(
            pairId: "mac-1",
            localStatic: android,
            remoteStaticPublicKey: mac.publicKeyRaw,
            service: "files",
            epoch: 42,
            requestId: "request-2"
        )

        XCTAssertEqual(first, matching)
        XCTAssertNotEqual(first.channelId, next.channelId)
        XCTAssertEqual(first.proof[8 ..< 21], next.proof[8 ..< 21])
    }

    func testCloudRelayRegistrationUsesR2ProofFrame() throws {
        let credential = CloudRelayCredential(
            channelId: Data(repeating: 0x11, count: 32),
            proof: Data(repeating: 0x22, count: 32)
        )

        XCTAssertEqual(
            try CloudRelayProtocol.registrationFrame(credential: credential),
            Data("SKLNK-R2".utf8) + Data([1]) + credential.channelId + credential.proof
        )
        XCTAssertThrowsError(
            try CloudRelayProtocol.registrationFrame(
                credential: CloudRelayCredential(channelId: Data(count: 31), proof: Data(count: 32))
            )
        )
    }

    func testCloudRelayUsesAuthoritativeEpochFromServerHello() throws {
        var epoch = UInt64(42).bigEndian
        let hello = Data("SKLNK-E2".utf8) + withUnsafeBytes(of: &epoch) { Data($0) }

        XCTAssertEqual(try CloudRelayProtocol.epoch(fromHello: hello), 42)
        XCTAssertThrowsError(try CloudRelayProtocol.epoch(fromHello: Data("SKLNK-E1".utf8) + hello.suffix(8)))
    }

    func testCloudDataForwarderStaysIdleUntilControlRequest() {
        let local = BleX25519KeyPair()
        let remote = BleX25519KeyPair()
        let forwarder = CloudPortForwarder(
            endpoint: CloudRelayEndpoint(host: "127.0.0.1", port: 9),
            pairId: "mac-1",
            localStatic: local,
            remoteStaticPublicKey: remote.publicKeyRaw,
            localPort: 57_997,
            service: "files"
        )

        forwarder.enable()
        XCTAssertFalse(forwarder.hasActiveWorker)
        forwarder.stop()
    }

    func testCloudFileWritePipelineBoundsOutstandingWritesWithoutSerializingEveryChunk() throws {
        let completionLock = NSLock()
        var completions: [@Sendable (Error?) -> Void] = []
        let pipeline = BoundedCloudWritePipeline(maxPendingWrites: 2) { _, completion in
            completionLock.withLock { completions.append(completion) }
        }

        try pipeline.write(Data([1]))
        try pipeline.write(Data([2]))
        XCTAssertEqual(completionLock.withLock { completions.count }, 2)

        let thirdReturned = DispatchSemaphore(value: 0)
        DispatchQueue.global().async {
            try? pipeline.write(Data([3]))
            thirdReturned.signal()
        }
        XCTAssertEqual(thirdReturned.wait(timeout: .now() + 0.05), .timedOut)

        completionLock.withLock { completions.removeFirst() }(nil)
        XCTAssertEqual(thirdReturned.wait(timeout: .now() + 1), .success)

        let remaining = completionLock.withLock { () -> [@Sendable (Error?) -> Void] in
            let result = completions
            completions.removeAll()
            return result
        }
        XCTAssertEqual(remaining.count, 2)
        remaining.forEach { $0(nil) }
        XCTAssertNoThrow(try pipeline.finish())
    }

    func testCloudFileWritePipelineStaysAliveUntilPendingCompletionReturnsItsSlot() throws {
        let completionLock = NSLock()
        var completion: (@Sendable (Error?) -> Void)?
        weak var retainedPipeline: BoundedCloudWritePipeline?

        try autoreleasepool {
            let pipeline = BoundedCloudWritePipeline(maxPendingWrites: 1) { _, callback in
                completionLock.withLock { completion = callback }
            }
            retainedPipeline = pipeline
            try pipeline.write(Data([1]))
        }

        XCTAssertNotNil(retainedPipeline)
        completionLock.withLock { completion }?(nil)
        completionLock.withLock { completion = nil }
        XCTAssertNil(retainedPipeline)
    }

    func testCloudFileWritePipelineDrainsPendingWritesWhenSourceReadFails() throws {
        enum SourceError: Error { case closed }

        let completionLock = NSLock()
        var completion: (@Sendable (Error?) -> Void)?
        let completionReady = DispatchSemaphore(value: 0)
        let operationReturned = DispatchSemaphore(value: 0)
        let pipeline = BoundedCloudWritePipeline(maxPendingWrites: 1) { _, callback in
            completionLock.withLock { completion = callback }
            completionReady.signal()
        }

        DispatchQueue.global().async {
            try? pipeline.runDrainingPendingWrites {
                try pipeline.write(Data([1]))
                throw SourceError.closed
            }
            operationReturned.signal()
        }

        XCTAssertEqual(completionReady.wait(timeout: .now() + 1), .success)
        XCTAssertEqual(operationReturned.wait(timeout: .now() + 0.05), .timedOut)
        completionLock.withLock { completion }?(nil)
        XCTAssertEqual(operationReturned.wait(timeout: .now() + 1), .success)
    }

    func testSilentBleSidecarIsRevalidatedWhenItBecomesSelected() {
        let now = Date(timeIntervalSince1970: 100)
        XCTAssertTrue(
            shouldRevalidateBleSidecar(
                previousTransportId: TransportPriority.usb,
                selectedTransportId: TransportPriority.ble,
                lastActivity: now.addingTimeInterval(-11),
                now: now,
                silenceThreshold: 10
            )
        )
        XCTAssertFalse(
            shouldRevalidateBleSidecar(
                previousTransportId: TransportPriority.usb,
                selectedTransportId: TransportPriority.ble,
                lastActivity: now.addingTimeInterval(-9),
                now: now,
                silenceThreshold: 10
            )
        )
    }

    func testSelectedBleIsNotRepeatedlyRevalidated() {
        let now = Date(timeIntervalSince1970: 100)
        XCTAssertFalse(
            shouldRevalidateBleSidecar(
                previousTransportId: TransportPriority.ble,
                selectedTransportId: TransportPriority.ble,
                lastActivity: now.addingTimeInterval(-60),
                now: now,
                silenceThreshold: 10
            )
        )
    }

    func testProxyWriteFailureIsReportedOnceAndBlocksFurtherWritesInThatSession() {
        enum ExpectedFailure: Error { case failed }
        var failureReported = false
        var attempts = 0

        let first = performUsbProxyWrite(failureReported: &failureReported) {
            attempts += 1
            throw ExpectedFailure.failed
        }
        let second = performUsbProxyWrite(failureReported: &failureReported) {
            attempts += 1
        }

        XCTAssertNotNil(first)
        XCTAssertNil(second)
        XCTAssertTrue(failureReported)
        XCTAssertEqual(attempts, 1)
    }

    func testUsbReadRetriesOnlyTheIokitTimeoutCode() {
        let timeout = NSError(domain: NSMachErrorDomain, code: Int(kIOReturnTimeout))
        let detached = NSError(domain: NSMachErrorDomain, code: Int(kIOReturnNoDevice))

        XCTAssertTrue(isUsbTransferTimeout(timeout))
        XCTAssertFalse(isUsbTransferTimeout(detached))
    }

    func testUsbTimeoutDetectionUnwrapsFrameworkErrors() {
        let timeout = NSError(domain: NSMachErrorDomain, code: Int(kIOReturnTimeout))
        let wrapped = NSError(
            domain: "IOUSBHostErrorDomain",
            code: 1,
            userInfo: [NSUnderlyingErrorKey: timeout]
        )

        XCTAssertTrue(isUsbTransferTimeout(wrapped))
    }

    func testPhysicalDetachAndAbortAreRecognizedAsNormalSessionEnd() {
        let detached = NSError(domain: NSMachErrorDomain, code: Int(kIOReturnNoDevice))
        let aborted = NSError(domain: NSMachErrorDomain, code: Int(kIOReturnAborted))
        let wrapped = NSError(
            domain: "IOUSBHostErrorDomain",
            code: 1,
            userInfo: [NSUnderlyingErrorKey: detached]
        )

        XCTAssertTrue(isUsbDeviceGone(detached))
        XCTAssertTrue(isUsbDeviceGone(aborted))
        XCTAssertTrue(isUsbDeviceGone(wrapped))
        XCTAssertFalse(isUsbDeviceGone(NSError(domain: NSMachErrorDomain, code: Int(kIOReturnTimeout))))
    }

    func testUsbHandshakeTimeoutIsShorterThanEstablishedSessionLiveness() {
        XCTAssertGreaterThan(UsbBulkStream.handshakeLivenessTimeout, 0)
        XCTAssertLessThan(
            UsbBulkStream.handshakeLivenessTimeout,
            UsbBulkStream.defaultLivenessTimeout
        )
    }

    func testUsbTransportIsAPeerLink() {
        let transport = UsbTransport(localStatic: BleX25519KeyPair())
        XCTAssertTrue(transport is PeerLink)
        XCTAssertFalse(transport.isConnected)
    }

    func testSendWithoutSessionThrows() async {
        let transport = UsbTransport(localStatic: BleX25519KeyPair())
        do {
            try await transport.send(Data([1, 2, 3]))
            XCTFail("отправка без сессии должна падать")
        } catch {
            XCTAssertTrue(error is AoaError)
        }
    }

    func testStopIsSafeWhenNeverStarted() {
        let transport = UsbTransport(localStatic: BleX25519KeyPair())
        transport.stop()
        XCTAssertFalse(transport.isConnected)
    }

    private func freshDefaults() -> UserDefaults {
        let suite = UserDefaults(suiteName: "usb-tests-\(UUID().uuidString)")!
        return suite
    }

    private func data(hex: String) -> Data {
        precondition(hex.count.isMultiple(of: 2))
        return Data(stride(from: 0, to: hex.count, by: 2).map { offset in
            let start = hex.index(hex.startIndex, offsetBy: offset)
            let end = hex.index(start, offsetBy: 2)
            return UInt8(hex[start..<end], radix: 16)!
        })
    }
}

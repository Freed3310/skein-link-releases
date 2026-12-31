import XCTest
@testable import SkeinLinkMac

@MainActor
final class AndroidProjectionSetupTests: XCTestCase {
    private let fingerprint = String(repeating: "a", count: 64)

    func testOnlyMatchedPhoneReceivesGrantAndServerIsClosed() async {
        let runner = SetupRunner(devices: "wrong\tdevice\nright\tdevice", fingerprint: fingerprint)
        let setup = AndroidProjectionSetup(client: runner)
        await setup.configure { self.fingerprint }
        XCTAssertTrue(setup.isReady)
        let grants = runner.commands.filter { $0.contains("set") }
        XCTAssertEqual(grants.count, 1)
        XCTAssertEqual(grants.first?.prefix(2), ["-s", "right"])
        XCTAssertEqual(runner.commands.last, ["kill-server"])
    }

    func testWrongOrUnauthorizedPhoneNeverReceivesGrant() async {
        for devices in ["wrong\tdevice", "right\tunauthorized", "right\toffline"] {
            let runner = SetupRunner(devices: devices, fingerprint: fingerprint)
            let setup = AndroidProjectionSetup(client: runner)
            await setup.configure { self.fingerprint }
            XCTAssertFalse(setup.isReady)
            XCTAssertFalse(runner.commands.contains { $0.contains("set") })
            XCTAssertEqual(runner.commands.last, ["kill-server"])
        }
    }

    func testChangingPairWhileProbingPreventsGrant() async {
        let runner = SetupRunner(devices: "right\tdevice", fingerprint: fingerprint)
        let setup = AndroidProjectionSetup(client: runner)
        var reads = 0
        await setup.configure {
            reads += 1
            return reads == 1 ? self.fingerprint : String(repeating: "b", count: 64)
        }
        XCTAssertFalse(setup.isReady)
        XCTAssertFalse(runner.commands.contains { $0.contains("set") })
    }

    func testGrantIsVerifiedAndRawErrorsStayOutOfUI() async {
        let runner = SetupRunner(devices: "right\tdevice", fingerprint: fingerprint)
        runner.grantOutput = "PROJECT_MEDIA: ignore; rejectTime=technical details"
        let setup = AndroidProjectionSetup(client: runner)
        await setup.configure { self.fingerprint }
        XCTAssertFalse(setup.isReady)
        XCTAssertFalse(setup.message?.contains("PROJECT_MEDIA") ?? true)
        XCTAssertEqual(runner.commands.last, ["kill-server"])
    }

    func testPairingInputAndDiscoveryStayOnSelectedHost() {
        XCTAssertTrue(AndroidProjectionSetup.validPairingAddress("192.168.1.2:37123"))
        for input in ["-s device", "192.168.1.2:99999", "user@192.168.1.2:5555", "192.168.1.2:5555/path"] {
            XCTAssertFalse(AndroidProjectionSetup.validPairingAddress(input))
        }
        let services = "one _adb-tls-connect._tcp 192.168.1.2:40000\ntwo _adb-tls-connect._tcp. 192.168.1.2:40001\nother _adb-tls-connect._tcp 192.168.1.3:40002"
        XCTAssertEqual(AndroidProjectionSetup.wirelessEndpoints(services, pairingAddress: "192.168.1.2:37123"), ["192.168.1.2:40000", "192.168.1.2:40001"])
        XCTAssertFalse(AndroidProjectionSetup.projectionAllowed("PROJECT_MEDIA: ignored; allow something else"))
        XCTAssertNil(AndroidProjectionSetup.probeFingerprint("Broadcast completed: result=0, data=\"\(fingerprint)\""))
    }
}

@MainActor
private final class SetupRunner: AndroidSetupCommandRunning {
    var commands: [[String]] = []
    var grantOutput = "PROJECT_MEDIA: allow; time=1s"
    let devices: String
    let fingerprint: String

    init(devices: String, fingerprint: String) {
        self.devices = devices
        self.fingerprint = fingerprint
    }

    func run(_ arguments: [String]) async throws -> AdbCommandResult {
        commands.append(arguments)
        let output: String
        if arguments == ["devices"] { output = "List of devices attached\n" + devices }
        else if arguments.contains("broadcast") {
            let value = arguments.contains("right") ? fingerprint : String(repeating: "c", count: 64)
            output = "Broadcast completed: result=-1, data=\"\(value)\""
        } else if arguments.contains("get") { output = grantOutput }
        else { output = "" }
        return AdbCommandResult(status: 0, output: output)
    }
}

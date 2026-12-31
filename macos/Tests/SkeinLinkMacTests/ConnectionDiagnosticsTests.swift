import CoreBluetooth
import XCTest
@testable import SkeinLinkMac

final class ConnectionDiagnosticsTests: XCTestCase {
    private var available: ConnectionDiagnosticsSnapshot {
        ConnectionDiagnosticsSnapshot(
            startupIssue: nil,
            bluetoothState: .poweredOn,
            bluetoothAuthorization: .allowedAlways,
            networkAvailable: true,
            cloudEnabled: true
        )
    }

    func testActiveTransportLabelsMatchAndroid() {
        XCTAssertEqual(TransportPriority.displayName(for: TransportPriority.lan), "INTERNET")
        XCTAssertEqual(TransportPriority.displayName(for: TransportPriority.cloud), "INTERNET")
        XCTAssertEqual(TransportPriority.displayName(for: TransportPriority.usb), "USB")
        XCTAssertEqual(TransportPriority.displayName(for: TransportPriority.ble), "BLE")
    }

    func testAvailableLocalChannelsReportNoConfirmedObstacles() {
        XCTAssertTrue(available.issues.isEmpty)
    }

    func testPendingNetworkCheckDoesNotReportNoNetwork() {
        var snapshot = available
        snapshot.networkAvailable = nil
        XCTAssertTrue(snapshot.issues.isEmpty)
    }

    func testPermissionDenialIsNotReportedAsBluetoothBeingOff() {
        var snapshot = available
        snapshot.bluetoothState = .poweredOff
        snapshot.bluetoothAuthorization = .denied
        XCTAssertEqual(snapshot.issues, [.bluetoothPermission])
    }

    func testIndependentChannelLimitationsAreReportedTogether() {
        var snapshot = available
        snapshot.startupIssue = .localNetworkUnavailable
        snapshot.bluetoothState = .poweredOff
        snapshot.networkAvailable = false
        snapshot.cloudEnabled = false
        XCTAssertEqual(snapshot.issues, [.localNetworkUnavailable, .bluetoothOff, .noNetwork, .cloudDisabled])
    }

    func testPortConflictHasItsOwnActionableExplanation() {
        var snapshot = available
        snapshot.startupIssue = .anotherInstance
        XCTAssertEqual(snapshot.issues, [.anotherInstance])
    }

    func testUnknownBluetoothStateDoesNotSuggestThatBluetoothIsOff() {
        var snapshot = available
        snapshot.bluetoothState = nil
        XCTAssertTrue(snapshot.issues.isEmpty)
    }
}

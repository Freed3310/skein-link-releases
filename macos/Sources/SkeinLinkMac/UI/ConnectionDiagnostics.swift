import CoreBluetooth
import Network
import SwiftUI

enum ConnectionDiagnosticIssue: String, CaseIterable {
    case localNetworkUnavailable, anotherInstance, startupFailed
    case bluetoothPermission, bluetoothOff, bluetoothUnavailable
    case noNetwork, cloudDisabled

    var titleKey: String {
        switch self {
        case .localNetworkUnavailable: "Direct network connection is unavailable"
        case .anotherInstance: "The connection port is already in use"
        case .startupFailed: "The connection service could not start"
        case .bluetoothPermission: "Bluetooth access is not allowed"
        case .bluetoothOff: "Bluetooth is turned off"
        case .bluetoothUnavailable: "Bluetooth is unavailable"
        case .noNetwork: "No network connection is available"
        case .cloudDisabled: "Internet relay is disabled"
        }
    }

    var detailKey: String {
        switch self {
        case .localNetworkUnavailable: "macOS reports that the local network listener is waiting. This does not identify the state of your Android."
        case .anotherInstance: "Another process is using the port needed for a direct connection."
        case .startupFailed: "Skein Link could not prepare its local connection service."
        case .bluetoothPermission: "macOS has denied or restricted Bluetooth access for Skein Link."
        case .bluetoothOff: "The Bluetooth channel cannot connect while Bluetooth is off on this Mac."
        case .bluetoothUnavailable: "macOS reports that Bluetooth is unsupported or temporarily resetting."
        case .noNetwork: "macOS does not currently report an available network path. This limits network channels, not USB or Bluetooth."
        case .cloudDisabled: "Your settings prevent connecting through the Internet relay. Direct network, USB and Bluetooth connections remain available."
        }
    }

    var solutionKey: String {
        switch self {
        case .localNetworkUnavailable: "Check your network and the Local Network permission for Skein Link in System Settings. You can also use a USB cable or Bluetooth."
        case .anotherInstance: "Close any other running copy of Skein Link, then reopen the app."
        case .startupFailed: "Reopen Skein Link. If this happens again, check Local Network access in System Settings."
        case .bluetoothPermission: "Allow Skein Link in System Settings → Privacy & Security → Bluetooth."
        case .bluetoothOff: "Turn Bluetooth on on both devices and bring Android closer to the Mac."
        case .bluetoothUnavailable: "Wait for Bluetooth to become available, or use a direct network connection or USB cable."
        case .noNetwork: "Connect both devices to the same network, or use USB or Bluetooth."
        case .cloudDisabled: "Use a direct connection. If you want to connect across different networks, enable Internet relay in Skein Link connection settings."
        }
    }
}

struct ConnectionDiagnosticsSnapshot {
    var startupIssue: ServerStartupIssue?
    var bluetoothState: CBManagerState?
    var bluetoothAuthorization: CBManagerAuthorization
    var networkAvailable: Bool?
    var cloudEnabled: Bool

    var issues: [ConnectionDiagnosticIssue] {
        var result: [ConnectionDiagnosticIssue] = []
        switch startupIssue {
        case .localNetworkUnavailable: result.append(.localNetworkUnavailable)
        case .anotherInstance: result.append(.anotherInstance)
        case .failed: result.append(.startupFailed)
        case nil: break
        }
        if bluetoothAuthorization == .denied || bluetoothAuthorization == .restricted {
            result.append(.bluetoothPermission)
        } else {
            switch bluetoothState {
            case .poweredOff: result.append(.bluetoothOff)
            case .unsupported, .resetting: result.append(.bluetoothUnavailable)
            default: break
            }
        }
        if networkAvailable == false { result.append(.noNetwork) }
        if !cloudEnabled { result.append(.cloudDisabled) }
        return result
    }
}

@MainActor
final class ConnectionDiagnosticsMonitor: ObservableObject {
    @Published private(set) var networkAvailable: Bool?
    private var monitor: NWPathMonitor?

    deinit { monitor?.cancel() }

    func start() {
        guard monitor == nil else { return }
        let pathMonitor = NWPathMonitor()
        monitor = pathMonitor
        pathMonitor.pathUpdateHandler = { [weak self, weak pathMonitor] path in
            Task { @MainActor in
                guard let self, let pathMonitor, self.monitor === pathMonitor else { return }
                self.networkAvailable = path.status == .satisfied
            }
        }
        pathMonitor.start(queue: DispatchQueue(label: "com.skeinlink.connection-info"))
    }

    func stop() {
        monitor?.cancel()
        monitor = nil
        networkAvailable = nil
    }
}

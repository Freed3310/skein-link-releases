import Combine
import Foundation
import OSLog

@MainActor
final class AndroidProjectionSetup: ObservableObject {
    @Published private(set) var isBusy = false
    @Published private(set) var message: String?
    @Published private(set) var isReady = false
    private let client: AndroidSetupCommandRunning

    init(client: AndroidSetupCommandRunning? = nil) {
        self.client = client ?? InstalledAdbClient()
    }

    func configure(fingerprint: @escaping @MainActor () -> String?) async {
        await perform(fingerprint: fingerprint, pairing: nil)
    }

    func pair(address: String, code: String, fingerprint: @escaping @MainActor () -> String?) async {
        let address = address.trimmingCharacters(in: .whitespacesAndNewlines)
        let code = code.trimmingCharacters(in: .whitespacesAndNewlines)
        guard Self.validPairingAddress(address), code.count == 6, code.allSatisfy({ $0.isASCII && $0.isNumber }) else {
            message = "Enter the address and six-digit code shown on your Android."
            return
        }
        await perform(fingerprint: fingerprint, pairing: (address, code))
    }

    private func perform(fingerprint: @escaping @MainActor () -> String?, pairing: (String, String)?) async {
        guard !isBusy else { return }
        guard let expected = fingerprint(), expected.count == 64 else {
            message = "Link your Android to Skein Link first."
            return
        }
        if client is InstalledAdbClient, InstalledAdbClient.locate() == nil {
            message = "Install Android SDK Platform-Tools in ~/platform-tools and try again."
            return
        }
        isBusy = true
        isReady = false
        message = "Checking Android connection…"
        do {
            let started = try await client.run(["start-server"])
            guard started.status == 0 else { throw SetupFailure.connection }
            if let pairing {
                let result = try await client.run(["pair", pairing.0, pairing.1])
                guard result.status == 0 else { throw SetupFailure.pairing }
                try await Task.sleep(nanoseconds: 1_000_000_000)
                let services = try await client.run(["mdns", "services"])
                for endpoint in Self.wirelessEndpoints(services.output, pairingAddress: pairing.0) {
                    _ = try await client.run(["connect", endpoint])
                }
            }
            message = try await configurePhone(expected: expected, fingerprint: fingerprint)
            isReady = message == "Setup complete. Debugging can now be turned off on your Android."
        } catch SetupFailure.pairing {
            message = "Couldn't connect over Wi-Fi. Check the address and code on your Android and try again."
        } catch {
            message = "Couldn't complete setup. Check Android connection and try again."
        }
        do {
            let stopped = try await client.run(["kill-server"])
            if stopped.status != 0 { throw SetupFailure.connection }
        } catch {
            Logger(subsystem: "com.skeinlink.mac", category: "AndroidSetup")
                .error("Could not stop the private Android setup server")
            message = "Couldn't close the setup connection. Quit Skein Link and try again."
            isReady = false
        }
        isBusy = false
    }

    private func configurePhone(expected: String, fingerprint: @escaping @MainActor () -> String?) async throws -> String {
        var listing = try await client.run(["devices"])
        for _ in 0..<6 where Self.connectedDevices(listing.output).isEmpty && !listing.output.contains("unauthorized") {
            guard listing.status == 0 else { throw SetupFailure.connection }
            try await Task.sleep(nanoseconds: 500_000_000)
            listing = try await client.run(["devices"])
        }
        guard listing.status == 0 else { throw SetupFailure.connection }
        let devices = Self.connectedDevices(listing.output)
        guard !devices.isEmpty else {
            return listing.output.contains("unauthorized")
                ? "Unlock your Android and allow the Mac connection, then try again."
                : "Connect your Android by USB or pair it over Wi-Fi below."
        }
        for serial in devices {
            let probe = try await client.run([
                "-s", serial, "shell", "am", "broadcast", "--receiver-foreground",
                "-a", "com.skeinlink.app.action.CHECK_PROJECTION_SETUP",
                "-n", "com.skeinlink.app/.ProjectionSetupReceiver"
            ])
            guard probe.status == 0, Self.probeFingerprint(probe.output) == expected else { continue }
            guard fingerprint() == expected else { return "The linked Android changed. Start setup again." }
            let grant = try await client.run([
                "-s", serial, "shell", "cmd", "appops", "set", "com.skeinlink.app", "PROJECT_MEDIA", "allow"
            ])
            guard grant.status == 0 else { throw SetupFailure.connection }
            let check = try await client.run([
                "-s", serial, "shell", "cmd", "appops", "get", "com.skeinlink.app", "PROJECT_MEDIA"
            ])
            guard check.status == 0, Self.projectionAllowed(check.output) else { throw SetupFailure.connection }
            return "Setup complete. Debugging can now be turned off on your Android."
        }
        return "The connected Android doesn't match your linked Android. Connect the linked Android and update Skein Link on it."
    }

    static func connectedDevices(_ output: String) -> [String] {
        output.split(whereSeparator: \.isNewline).compactMap { line in
            let fields = line.split(whereSeparator: \.isWhitespace)
            guard fields.count >= 2, fields[1] == "device" else { return nil }
            return String(fields[0])
        }
    }

    static func probeFingerprint(_ output: String) -> String? {
        let pattern = #"Broadcast completed: result=-1, data="([0-9a-f]{64})""#
        guard let expression = try? NSRegularExpression(pattern: pattern),
              let match = expression.firstMatch(in: output, range: NSRange(output.startIndex..., in: output)),
              let range = Range(match.range(at: 1), in: output) else { return nil }
        return String(output[range])
    }

    static func projectionAllowed(_ output: String) -> Bool {
        output.split(whereSeparator: \.isNewline).contains {
            $0.trimmingCharacters(in: .whitespaces).hasPrefix("PROJECT_MEDIA: allow;") ||
                $0.trimmingCharacters(in: .whitespaces) == "PROJECT_MEDIA: allow"
        }
    }

    static func validPairingAddress(_ address: String) -> Bool {
        guard let url = URLComponents(string: "tcp://" + address),
              let host = url.host, !host.isEmpty,
              let port = url.port, (1...65535).contains(port),
              url.user == nil, url.password == nil, url.path.isEmpty,
              url.query == nil, url.fragment == nil else { return false }
        return !address.contains(where: { $0.isWhitespace }) && !host.hasPrefix("-")
    }

    static func wirelessEndpoints(_ output: String, pairingAddress: String) -> [String] {
        let host = URLComponents(string: "tcp://" + pairingAddress)?.host
        return output.split(whereSeparator: \.isNewline).compactMap { line in
            let fields = line.split(whereSeparator: \.isWhitespace)
            guard fields.count >= 3,
                  fields[1] == "_adb-tls-connect._tcp" || fields[1] == "_adb-tls-connect._tcp.",
                  let endpoint = fields.last.map(String.init), validPairingAddress(endpoint),
                  URLComponents(string: "tcp://" + endpoint)?.host == host else { return nil }
            return endpoint
        }
    }

    private enum SetupFailure: Error { case connection, pairing }
}

import Foundation
import Network
import Security
import XCTest
@testable import SkeinLinkMac

final class CloudRelayTLSTests: XCTestCase {
    private static var fixture: TLSFixture!

    override class func setUp() {
        super.setUp()
        fixture = try! TLSFixture.make()
    }

    override class func tearDown() {
        fixture.remove()
        fixture = nil
        super.tearDown()
    }

    func testValidHostnameAndTrustedFixtureConnectsWithTLS13() throws {
        let server = try LocalFixtureServer(identity: Self.fixture.identity, tlsVersion: .TLSv13)
        defer { server.stop() }

        let parameters = try CloudRelayTLS.fixtureParameters(
            hostname: "localhost",
            trustAnchors: [Self.fixture.certificate]
        )

        XCTAssertTrue(connect(parameters: parameters, port: server.port))
    }

    func testWrongHostnameIsRejectedEvenWhenFixtureCertificateIsTrusted() throws {
        let server = try LocalFixtureServer(identity: Self.fixture.identity, tlsVersion: .TLSv13)
        defer { server.stop() }

        let parameters = try CloudRelayTLS.fixtureParameters(
            hostname: "wrong.example",
            trustAnchors: [Self.fixture.certificate]
        )

        XCTAssertFalse(connect(parameters: parameters, port: server.port))
    }

    func testUntrustedCertificateIsRejected() throws {
        let server = try LocalFixtureServer(identity: Self.fixture.identity, tlsVersion: .TLSv13)
        defer { server.stop() }

        XCTAssertFalse(connect(parameters: try CloudRelayTLS.parameters(hostname: "localhost"), port: server.port))
    }

    func testTLS12OnlyServerIsRejected() throws {
        let server = try LocalFixtureServer(identity: Self.fixture.identity, tlsVersion: .TLSv12)
        defer { server.stop() }

        let parameters = try CloudRelayTLS.fixtureParameters(
            hostname: "localhost",
            trustAnchors: [Self.fixture.certificate]
        )

        XCTAssertFalse(connect(parameters: parameters, port: server.port))
    }

    func testPlaintextServerIsRejectedWithoutFallback() throws {
        let server = try LocalFixtureServer(identity: nil, tlsVersion: nil)
        defer { server.stop() }

        let parameters = try CloudRelayTLS.fixtureParameters(
            hostname: "localhost",
            trustAnchors: [Self.fixture.certificate]
        )

        XCTAssertFalse(connect(parameters: parameters, port: server.port))
    }

    private func connect(parameters: NWParameters, port: NWEndpoint.Port) -> Bool {
        let connection = NWConnection(host: "127.0.0.1", port: port, using: parameters)
        let completion = expectation(description: "connection reaches a terminal TLS state")
        let resultLock = NSLock()
        var connected = false
        var completed = false
        connection.stateUpdateHandler = { state in
            let terminal: Bool
            switch state {
            case .ready:
                resultLock.withLock { connected = true }
                terminal = true
            case .failed, .cancelled:
                terminal = true
            default:
                terminal = false
            }
            guard terminal else { return }
            let shouldFulfill = resultLock.withLock {
                guard !completed else { return false }
                completed = true
                return true
            }
            if shouldFulfill { completion.fulfill() }
        }
        connection.start(queue: DispatchQueue(label: "CloudRelayTLSTests.client"))
        _ = XCTWaiter().wait(for: [completion], timeout: 2)
        connection.cancel()
        return resultLock.withLock { connected }
    }
}

private final class LocalFixtureServer {
    private let listener: NWListener
    private let queue = DispatchQueue(label: "CloudRelayTLSTests.server")
    private var connections: [NWConnection] = []
    var port: NWEndpoint.Port { listener.port! }

    init(identity: SecIdentity?, tlsVersion: tls_protocol_version_t?) throws {
        let parameters: NWParameters
        if let identity, let tlsVersion {
            let tlsOptions = NWProtocolTLS.Options()
            guard let securityIdentity = sec_identity_create(identity) else {
                throw TLSFixtureError.identityCreation
            }
            sec_protocol_options_set_local_identity(tlsOptions.securityProtocolOptions, securityIdentity)
            sec_protocol_options_set_min_tls_protocol_version(tlsOptions.securityProtocolOptions, tlsVersion)
            sec_protocol_options_set_max_tls_protocol_version(tlsOptions.securityProtocolOptions, tlsVersion)
            parameters = NWParameters(tls: tlsOptions, tcp: NWProtocolTCP.Options())
        } else {
            parameters = .tcp
        }

        listener = try NWListener(using: parameters, on: .any)
        let ready = DispatchSemaphore(value: 0)
        var startupError: NWError?
        listener.stateUpdateHandler = { state in
            switch state {
            case .ready:
                ready.signal()
            case let .failed(error):
                startupError = error
                ready.signal()
            default:
                break
            }
        }
        listener.newConnectionHandler = { [weak self] connection in
            guard let self else { return }
            self.connections.append(connection)
            connection.start(queue: self.queue)
        }
        listener.start(queue: queue)
        guard ready.wait(timeout: .now() + 4) == .success else {
            listener.cancel()
            throw TLSFixtureError.listenerTimeout
        }
        if let startupError {
            listener.cancel()
            throw startupError
        }
        guard listener.port != nil else {
            listener.cancel()
            throw TLSFixtureError.listenerPort
        }
    }

    func stop() {
        listener.cancel()
        queue.sync {
            connections.forEach { $0.cancel() }
            connections.removeAll()
        }
    }

    deinit { stop() }
}

private struct TLSFixture {
    let directory: URL
    let identity: SecIdentity
    let certificate: SecCertificate

    static func make() throws -> TLSFixture {
        let directory = FileManager.default.temporaryDirectory
            .appendingPathComponent("SkeinLink-TLS-(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        do {
            let key = directory.appendingPathComponent("server-key.pem")
            let certificatePEM = directory.appendingPathComponent("server-cert.pem")
            let certificateDER = directory.appendingPathComponent("server-cert.der")
            let pkcs12 = directory.appendingPathComponent("server.p12")
            try runOpenSSL([
                "req", "-x509", "-newkey", "rsa:2048", "-sha256", "-nodes", "-days", "1",
                "-subj", "/CN=localhost",
                "-addext", "subjectAltName=DNS:localhost,IP:127.0.0.1",
                "-addext", "basicConstraints=critical,CA:FALSE",
                "-addext", "keyUsage=critical,digitalSignature,keyEncipherment",
                "-addext", "extendedKeyUsage=serverAuth",
                "-keyout", key.path,
                "-out", certificatePEM.path,
            ])
            try runOpenSSL([
                "x509", "-in", certificatePEM.path, "-outform", "DER", "-out", certificateDER.path,
            ])
            try runOpenSSL([
                "pkcs12", "-export", "-inkey", key.path, "-in", certificatePEM.path,
                "-passout", "pass:fixture", "-out", pkcs12.path,
            ])

            let der = try Data(contentsOf: certificateDER)
            guard let certificate = SecCertificateCreateWithData(nil, der as CFData) else {
                throw TLSFixtureError.certificateCreation
            }
            var imported: CFArray?
            let status = SecPKCS12Import(
                try Data(contentsOf: pkcs12) as CFData,
                [kSecImportExportPassphrase as String: "fixture"] as CFDictionary,
                &imported
            )
            guard status == errSecSuccess,
                  let item = (imported as? [[String: Any]])?.first,
                  let identity = item[kSecImportItemIdentity as String] as! SecIdentity? else {
                throw TLSFixtureError.pkcs12Import(status)
            }
            return TLSFixture(directory: directory, identity: identity, certificate: certificate)
        } catch {
            try? FileManager.default.removeItem(at: directory)
            throw error
        }
    }

    func remove() {
        try? FileManager.default.removeItem(at: directory)
    }

    private static func runOpenSSL(_ arguments: [String]) throws {
        let candidates = ["/usr/bin/openssl", "/opt/homebrew/bin/openssl", "/usr/local/bin/openssl"]
        guard let executable = candidates.first(where: { FileManager.default.isExecutableFile(atPath: $0) }) else {
            throw TLSFixtureError.opensslMissing
        }
        let process = Process()
        process.executableURL = URL(fileURLWithPath: executable)
        process.arguments = arguments
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try process.run()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else {
            throw TLSFixtureError.opensslFailure(process.terminationStatus)
        }
    }
}

private enum TLSFixtureError: Error {
    case opensslMissing
    case opensslFailure(Int32)
    case certificateCreation
    case pkcs12Import(OSStatus)
    case identityCreation
    case listenerTimeout
    case listenerPort
}

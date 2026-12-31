import XCTest
@testable import SkeinLinkMac

final class WireFixtureManifestTests: XCTestCase {
    private var directory: URL {
        let macRoot = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .deletingLastPathComponent().deletingLastPathComponent()
        let root = ProcessInfo.processInfo.environment["SKEINLINK_ANDROID_ROOT"].map { URL(fileURLWithPath: $0) }
            ?? macRoot.deletingLastPathComponent().appendingPathComponent("android")
        return root.appendingPathComponent("core/src/test/resources/golden")
    }

    func testManifestInventoriesAllSharedFixturesAndTypedCases() throws {
        let rows = try manifest()
        let names = rows.map { $0[0] }
        XCTAssertEqual(names.count, Set(names).count)
        let files = try FileManager.default.contentsOfDirectory(atPath: directory.path).filter { $0.hasSuffix(".hex") }
        XCTAssertEqual(Set(files), Set(names))
        let coverage = try String(contentsOf: directory.appendingPathComponent("coverage.tsv"), encoding: .utf8)
            .split(separator: "\n").dropFirst().map { $0.split(separator: "\t").map(String.init) }
        XCTAssertTrue(coverage.allSatisfy { $0.count == 2 && ["covered", "uncovered"].contains($0[1]) })
        XCTAssertEqual(coverage.count, Set(coverage.map { $0[0] }).count)
        let covered = Set(rows.filter { $0[2] != "unsupported" && $0[1] != "pairing_payload" }.map { $0[1] })
        XCTAssertEqual(covered, Set(coverage.filter { $0[1] == "covered" }.map { $0[0] }))
        XCTAssertEqual(Set(WireFixtureCases.all.keys), Set(rows.filter { $0[2] == "case" }.map { $0[3] }))
        let androidOnly = Set(rows.filter { $0[2] == "legacy_android_receiver" }.map { $0[1] })
        XCTAssertEqual(androidOnly, Set(["contact_save", "place_call", "send_mms"]))
        XCTAssertEqual(androidOnly, Set(WireFixtureCases.androidReceiverOnly.keys))
        for row in rows {
            XCTAssertTrue(["legacy", "legacy_android_receiver", "case", "unsupported"].contains(row[2]))
            _ = try bytes(row[0])
            if row[2] != "unsupported" {
                XCTAssertTrue(names.contains(row[4]))
                XCTAssertTrue(names.contains(row[5]))
            }
        }
    }

    func testAndroidAndSwiftBytesDecodeToTypedCasesAndSwiftEncodingStaysFrozen() throws {
        let cases = WireFixtureCases.all
        for row in try manifest().filter({ $0[2] == "case" }) {
            let expected = try XCTUnwrap(cases[row[3]])
            XCTAssertEqual(try MessageCodec.decode(bytes(row[0])), expected, row[0])
            XCTAssertEqual(expected.serialName, row[1], row[0])
            XCTAssertEqual(MessageCodec.encode(expected), try bytes(row[5]), row[0])
        }
    }

    func testLegacySharedFixturesDecodeAndRetainTheirBytes() throws {
        for row in try manifest().filter({ $0[2].hasPrefix("legacy") }) {
            let raw = try bytes(row[0])
            if row[2] == "legacy_android_receiver" {
                let expected = try XCTUnwrap(WireFixtureCases.androidReceiverOnly[row[1]])
                XCTAssertEqual(MessageCodec.encode(expected), raw, row[0])
                XCTAssertThrowsError(try MessageCodec.decode(raw), row[0]) { error in
                    guard case let ProtocolError.invalidPairingPayload(reason) = error else {
                        return XCTFail("Wrong direction error: \(error)")
                    }
                    XCTAssertEqual(reason, "unknown message discriminator: \(row[1])")
                }
            } else if row[1] == "pairing_payload" {
                XCTAssertEqual(try PairingPayload.decode(raw).encoded(), raw, row[0])
            } else {
                let decoded = try MessageCodec.decode(raw)
                XCTAssertEqual(decoded.serialName, row[1], row[0])
                XCTAssertEqual(MessageCodec.encode(decoded), try bytes(row[5]), row[0])
            }
        }
    }

    func testUnsupportedSharedEnvelopeVersionsReportExactVersion() throws {
        for row in try manifest().filter({ $0[2] == "unsupported" }) {
            XCTAssertThrowsError(try MessageCodec.decode(bytes(row[0])), row[0]) { error in
                guard case let ProtocolError.unsupportedProtocolVersion(found, supported) = error else {
                    return XCTFail("Wrong error for \(row[0]): \(error)")
                }
                XCTAssertEqual(found, Int(row[3]))
                XCTAssertEqual(supported, currentMessageEnvelopeVersion)
            }
        }
    }

    private func manifest() throws -> [[String]] {
        let lines = try String(contentsOf: directory.appendingPathComponent("manifest.tsv"), encoding: .utf8)
            .split(separator: "\n").map(String.init)
        XCTAssertEqual(lines.first, "fixture\ttype\tpolicy\tcase\tandroidEncoding\tmacEncoding")
        return try lines.dropFirst().map { line in
            let row = line.split(separator: "\t", omittingEmptySubsequences: false).map(String.init)
            guard row.count == 6 else { throw FixtureError.malformedManifest }
            return row
        }
    }

    private func bytes(_ name: String) throws -> Data {
        guard name.range(of: "^[a-z0-9_]+\\.hex$", options: .regularExpression) != nil else {
            throw FixtureError.invalidHex
        }
        let hex = try String(contentsOf: directory.appendingPathComponent(name), encoding: .utf8)
            .trimmingCharacters(in: .whitespacesAndNewlines)
        guard !hex.isEmpty, hex.count % 2 == 0 else { throw FixtureError.invalidHex }
        var result = Data()
        var index = hex.startIndex
        while index < hex.endIndex {
            let end = hex.index(index, offsetBy: 2)
            guard let byte = UInt8(hex[index..<end], radix: 16) else { throw FixtureError.invalidHex }
            result.append(byte)
            index = end
        }
        return result
    }

    private enum FixtureError: Error { case malformedManifest, invalidHex }
}

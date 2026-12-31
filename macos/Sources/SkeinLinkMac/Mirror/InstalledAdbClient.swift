import Foundation
import Darwin

struct AdbCommandResult {
    let status: Int32
    let output: String
}

@MainActor
protocol AndroidSetupCommandRunning {
    func run(_ arguments: [String]) async throws -> AdbCommandResult
}

@MainActor
struct InstalledAdbClient: AndroidSetupCommandRunning {
    static let serverPort = "15037"
    static func locate() -> URL? {
        let env = ProcessInfo.processInfo.environment
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        let candidates = [
            env["SKEINLINK_ADB"],
            env["ANDROID_HOME"].map { $0 + "/platform-tools/adb" },
            env["ANDROID_SDK_ROOT"].map { $0 + "/platform-tools/adb" },
            home + "/Library/Android/sdk/platform-tools/adb",
            home + "/platform-tools/adb",
            "/opt/homebrew/bin/adb", "/usr/local/bin/adb"
        ]
        return candidates.compactMap { $0 }.first {
            $0.hasPrefix("/") && FileManager.default.isExecutableFile(atPath: $0)
        }.map { URL(fileURLWithPath: $0) }
    }

    func run(_ arguments: [String]) async throws -> AdbCommandResult {
        guard let executable = Self.locate() else {
            throw CocoaError(.fileNoSuchFile)
        }
        return try await withCheckedThrowingContinuation { continuation in
            let process = Process()
            let pipe = Pipe()
            process.executableURL = executable
            process.arguments = ["-P", Self.serverPort] + arguments
            process.standardOutput = pipe
            process.standardError = pipe
            process.standardInput = FileHandle.nullDevice
            let timeout = DispatchWorkItem {
                if process.isRunning { kill(process.processIdentifier, SIGKILL) }
            }
            process.terminationHandler = { process in
                timeout.cancel()
                let output = pipe.fileHandleForReading.readDataToEndOfFile()
                continuation.resume(returning: AdbCommandResult(
                    status: process.terminationStatus,
                    output: String(decoding: output, as: UTF8.self)
                ))
            }
            do {
                try process.run()
                DispatchQueue.global().asyncAfter(deadline: .now() + 15, execute: timeout)
            } catch {
                timeout.cancel()
                continuation.resume(throwing: error)
            }
        }
    }
}

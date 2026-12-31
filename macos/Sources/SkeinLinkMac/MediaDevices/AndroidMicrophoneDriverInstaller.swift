import CryptoKit
import Foundation

@MainActor
final class AndroidMicrophoneDriverInstaller: ObservableObject {
    @Published private(set) var isInstalling = false
    @Published private(set) var lastError: String?

    private static let resourceName = "SkeinLinkAndroidMicrophone.driver"
    private static let binaryName = "SkeinLinkAndroidMicrophone"
    private static let destinationURL = URL(
        fileURLWithPath: "/Library/Audio/Plug-Ins/HAL/SkeinLinkAndroidMicrophone.driver"
    )

    var isInstalled: Bool {
        guard let bundledURL else { return false }
        guard let installed = binaryChecksum(at: Self.destinationURL) else { return false }
        return installed == binaryChecksum(at: bundledURL)
    }

    private func binaryChecksum(at bundleURL: URL) -> String? {
        let binaryURL = bundleURL
            .appendingPathComponent("Contents/MacOS")
            .appendingPathComponent(Self.binaryName)
        guard let data = try? Data(contentsOf: binaryURL) else { return nil }
        return SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
    }

    func ensureInstalled(completion: @escaping (Bool) -> Void) {
        guard !isInstalling else { return }
        guard let sourceURL = bundledURL else {
            lastError = "The microphone driver is missing from the application bundle."
            completion(false)
            return
        }
        if isInstalled {
            lastError = nil
            completion(true)
            return
        }

        isInstalling = true
        lastError = nil
        let destination = Self.destinationURL
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let sourcePath = Self.shellQuote(sourceURL.path)
            let destinationPath = Self.shellQuote(destination.path)
            let command = [
                "/bin/rm -rf \(destinationPath)",
                "/usr/bin/ditto \(sourcePath) \(destinationPath)",
                "/usr/sbin/chown -R root:wheel \(destinationPath)",
                "/usr/bin/killall -9 coreaudiod >/dev/null 2>&1 || true",
            ].joined(separator: " && ")
            let escaped = command
                .replacingOccurrences(of: "\\", with: "\\\\")
                .replacingOccurrences(of: "\"", with: "\\\"")
            let process = Process()
            let errorPipe = Pipe()
            process.executableURL = URL(fileURLWithPath: "/usr/bin/osascript")
            process.arguments = ["-e", "do shell script \"\(escaped)\" with administrator privileges"]
            process.standardError = errorPipe
            do {
                try process.run()
                process.waitUntilExit()
                let errorData = errorPipe.fileHandleForReading.readDataToEndOfFile()
                let errorText = String(decoding: errorData, as: UTF8.self)
                    .trimmingCharacters(in: .whitespacesAndNewlines)
                DispatchQueue.main.async {
                    guard let self else { return }
                    self.isInstalling = false
                    let installed = process.terminationStatus == 0 && self.isInstalled
                    self.lastError = installed
                        ? nil
                        : (errorText.isEmpty ? "Microphone driver installation failed." : errorText)
                    completion(installed)
                }
            } catch {
                DispatchQueue.main.async {
                    guard let self else { return }
                    self.isInstalling = false
                    self.lastError = error.localizedDescription
                    completion(false)
                }
            }
        }
    }

    private var bundledURL: URL? {
        Bundle.main.resourceURL?.appendingPathComponent(Self.resourceName)
    }

    nonisolated private static func shellQuote(_ value: String) -> String {
        "'" + value.replacingOccurrences(of: "'", with: "'\\''") + "'"
    }
}

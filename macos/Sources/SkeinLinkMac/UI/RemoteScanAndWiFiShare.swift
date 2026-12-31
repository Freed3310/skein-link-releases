import AppKit
import ApplicationServices
import CoreLocation
import CoreWLAN
import Security
import SwiftUI

private let maxRemoteScanValueCharacters = 16 * 1_024

struct RemoteScanCard: Identifiable, Equatable {
    let requestId: String
    let kind: String
    let format: String
    let value: String

    var id: String { requestId }
    var isWebLink: Bool {
        guard let url = URL(string: value), let scheme = url.scheme?.lowercased() else { return false }
        return scheme == "http" || scheme == "https"
    }

    var maskedCardNumber: String {
        String(repeating: "•", count: max(0, value.count - 4)) + String(value.suffix(4))
    }
}

struct WiFiShareNetwork: Equatable, Sendable {
    let ssid: String
    let securityRawValue: Int
    let qrPayload: String

    func matches(ssid: String, securityRawValue: Int) -> Bool {
        self.ssid == ssid && self.securityRawValue == securityRawValue
    }
}

struct WiFiSharePresentation: Identifiable, Equatable {
    enum State: Equatable {
        case loading
        case ready(WiFiShareNetwork)
        case failed(String)
    }

    let id: UUID
    var state: State
}

enum WiFiQRPayload {
    static func make(ssid: String, password: String?, security: String, hidden: Bool = false) -> String {
        var fields = "WIFI:S:\(escape(ssid));T:\(security);"
        if let password, !password.isEmpty { fields += "P:\(escape(password));" }
        if hidden { fields += "H:true;" }
        return fields + ";"
    }

    private static func escape(_ value: String) -> String {
        value.reduce(into: "") { result, character in
            if ["\\", ";", ",", ":", "\""].contains(character) { result.append("\\") }
            result.append(character)
        }
    }
}

enum CurrentWiFiCredentialsError: LocalizedError {
    case notConnected
    case locationDenied
    case timedOut
    case unsupportedSecurity
    case passwordUnavailable(OSStatus)

    var errorDescription: String? {
        switch self {
        case .notConnected:
            String(localized: "This Mac is not connected to a Wi-Fi network")
        case .locationDenied:
            String(localized: "Location access is required to read the current Wi-Fi network name")
        case .timedOut:
            String(localized: "Reading the current Wi-Fi network took too long")
        case .unsupportedSecurity:
            String(localized: "This Wi-Fi security type cannot be shared with a QR code")
        case .passwordUnavailable:
            String(localized: "The Wi-Fi password could not be read from Keychain")
        }
    }
}

@MainActor
final class WiFiLocationAuthorizer: NSObject, CLLocationManagerDelegate {
    private let manager = CLLocationManager()
    private var completion: ((Bool) -> Void)?

    override init() {
        super.init()
        manager.delegate = self
    }

    func authorize(_ completion: @escaping (Bool) -> Void) {
        switch manager.authorizationStatus {
        case .authorized, .authorizedAlways:
            completion(true)
        case .notDetermined:
            self.completion = completion
            manager.requestWhenInUseAuthorization()
        case .denied, .restricted:
            completion(false)
        @unknown default:
            completion(false)
        }
    }

    func locationManagerDidChangeAuthorization(_ manager: CLLocationManager) {
        guard manager.authorizationStatus != .notDetermined, let completion else { return }
        self.completion = nil
        completion(manager.authorizationStatus == .authorized || manager.authorizationStatus == .authorizedAlways)
    }
}

enum CurrentWiFiCredentialsProvider {
    static func load(cached: WiFiShareNetwork? = nil) throws -> WiFiShareNetwork {
        guard let interface = CWWiFiClient.shared().interface(), let ssid = interface.ssid(), !ssid.isEmpty else {
            throw CurrentWiFiCredentialsError.notConnected
        }
        let security = interface.security().rawValue
        if let cached, cached.matches(ssid: ssid, securityRawValue: security) {
            return cached
        }
        switch security {
        case 0:
            return WiFiShareNetwork(
                ssid: ssid,
                securityRawValue: security,
                qrPayload: WiFiQRPayload.make(ssid: ssid, password: nil, security: "nopass")
            )
        case 1:
            let password = try password(for: ssid)
            return WiFiShareNetwork(
                ssid: ssid,
                securityRawValue: security,
                qrPayload: WiFiQRPayload.make(ssid: ssid, password: password, security: "WEP")
            )
        case 2, 3, 4, 5, 11, 13:
            let password = try password(for: ssid)
            return WiFiShareNetwork(
                ssid: ssid,
                securityRawValue: security,
                qrPayload: WiFiQRPayload.make(ssid: ssid, password: password, security: "WPA")
            )
        default:
            throw CurrentWiFiCredentialsError.unsupportedSecurity
        }
    }

    private static func password(for ssid: String) throws -> String {
        let query: [CFString: Any] = [
            kSecClass: kSecClassGenericPassword,
            kSecAttrDescription: "AirPort network password",
            kSecAttrAccount: ssid,
            kSecReturnData: true,
            kSecMatchLimit: kSecMatchLimitOne,
        ]
        var item: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &item)
        guard status == errSecSuccess, let bytes = item as? Data else {
            throw CurrentWiFiCredentialsError.passwordUnavailable(status)
        }
        guard let password = String(data: bytes, encoding: .utf8) else {
            throw CurrentWiFiCredentialsError.passwordUnavailable(errSecDecode)
        }
        return password
    }
}

enum UnicodeTextInserter {
    static func insert(_ text: String) -> Bool {
        guard AXIsProcessTrusted(), !text.isEmpty else { return false }
        guard let source = CGEventSource(stateID: .hidSystemState) else { return false }
        var characters = Array(text.utf16)
        guard let keyDown = CGEvent(keyboardEventSource: source, virtualKey: 0, keyDown: true) else { return false }
        keyDown.keyboardSetUnicodeString(stringLength: characters.count, unicodeString: &characters)
        keyDown.post(tap: .cghidEventTap)
        CGEvent(keyboardEventSource: source, virtualKey: 0, keyDown: false)?.post(tap: .cghidEventTap)
        return true
    }
}

struct RemoteScanResultSheet: View {
    let card: RemoteScanCard
    let onInsert: () -> Void
    let onCopy: () -> Void
    let onOpen: () -> Void
    let onClose: () -> Void
    var embedded = false
    @State private var showsCardNumber = false

    var body: some View {
        VStack(spacing: 18) {
            Image(systemName: symbol)
                .font(.system(size: 34, weight: .medium))
                .foregroundStyle(SkeinLinkPalette.brandInk)
            VStack(spacing: 5) {
                Text(title).font(.title3.weight(.semibold))
                Group {
                    if card.kind == "card_pan" {
                        Text("NFC payment card")
                    } else {
                        Text(card.format)
                    }
                }
                .font(.caption)
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.58))
            }
            ScrollView {
                Group {
                    if card.kind == "card_pan" {
                        Text(showsCardNumber ? card.value : card.maskedCardNumber)
                    } else {
                        Text(card.value).textSelection(.enabled)
                    }
                }
                .font(.system(size: 13, design: .monospaced))
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(12)
            }
            .frame(maxHeight: 150)
            .background(SkeinLinkPalette.onSurface.opacity(0.055), in: RoundedRectangle(cornerRadius: 14))

            if card.kind == "card_pan" {
                if embedded {
                    RedesignActionButton(title: showsCardNumber ? "Hide number" : "Show number") {
                        showsCardNumber.toggle()
                    }
                } else {
                Button(showsCardNumber ? String(localized: "Hide number") : String(localized: "Show number")) {
                    showsCardNumber.toggle()
                }.buttonStyle(.bordered)
                }
            }
            if embedded {
                VStack(spacing: 8) {
                    RedesignActionButton(title: "Insert", primary: true, action: onInsert)
                    HStack(spacing: 8) {
                        RedesignActionButton(title: "Copy", action: onCopy)
                        if card.isWebLink { RedesignActionButton(title: "Open", action: onOpen) }
                    }
                }
            } else {
            HStack(spacing: 10) {
                Button("Insert", action: onInsert).buttonStyle(.borderedProminent)
                Button("Copy", action: onCopy).buttonStyle(.bordered)
                if card.isWebLink { Button("Open", action: onOpen).buttonStyle(.bordered) }
                Button("Close", action: onClose).buttonStyle(.bordered)
            }
            }
        }
        .padding(embedded ? 0 : 24)
        .frame(width: embedded ? nil : 430)
        .frame(minHeight: 320)
        .task(id: card.id) {
            guard card.kind == "card_pan" else { return }
            try? await Task.sleep(nanoseconds: 60_000_000_000)
            if !Task.isCancelled { onClose() }
        }
    }

    private var title: LocalizedStringKey {
        switch card.kind {
        case "card_pan": "Payment card number"
        case "wifi": "Wi-Fi configuration received"
        case "url", "nfc_uri": "Link received"
        case "nfc_serial": "NFC tag read"
        default: "Code received"
        }
    }

    private var symbol: String {
        switch card.kind {
        case "card_pan": "creditcard"
        case "wifi": "wifi"
        case "url", "nfc_uri": "link"
        case "nfc_serial", "nfc_text": "wave.3.right"
        default: "barcode.viewfinder"
        }
    }
}

struct WiFiShareSheet: View {
    let presentation: WiFiSharePresentation
    let onRetry: () -> Void
    let onClose: () -> Void
    var embedded = false

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    @ViewBuilder var body: some View {
        if embedded { embeddedBody } else { legacyBody }
    }

    private var embeddedBody: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("Your Android can join the Mac Wi-Fi network by scanning its QR code.")
                .font(.system(size: 12)).foregroundStyle(.secondary).lineSpacing(4).skeinLinkHeadingInset()
            switch presentation.state {
            case .loading:
                HStack(spacing: 10) {
                    ProgressView().controlSize(.small)
                    Text("Reading the current Wi-Fi network…").font(.system(size: 11)).foregroundStyle(.secondary)
                }.padding(13).frame(maxWidth: .infinity, alignment: .leading).skeinLinkRowSurface(cornerRadius: 12)
            case let .ready(network):
                VStack(spacing: 12) {
                    if let image = QRCodeGenerator.image(for: Data(network.qrPayload.utf8), scale: 9) {
                        Image(nsImage: image).interpolation(.none).resizable().frame(width: 220, height: 220)
                            .padding(12).background(Color.white, in: RoundedRectangle(cornerRadius: 12))
                    }
                    Text(network.ssid).font(.system(size: 12, weight: .semibold)).textSelection(.enabled)
                    Text("Scan this QR code with the Android camera").font(.system(size: 11)).foregroundStyle(.secondary)
                }.frame(maxWidth: .infinity)
            case let .failed(message):
                VStack(alignment: .leading, spacing: 6) {
                    Label("Could not share Wi-Fi", systemImage: "wifi.exclamationmark").font(.system(size: 12, weight: .semibold))
                    Text(message).font(.system(size: 11)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }.padding(13).frame(maxWidth: .infinity, alignment: .leading).skeinLinkRowSurface(cornerRadius: 12)
                RedesignActionButton(title: "Try Again", primary: true, action: onRetry)
            }
        }.animation(reduceMotion ? nil : RedesignMotion.page, value: presentation.state)
    }

    private var legacyBody: some View {
        VStack(spacing: 18) {
            switch presentation.state {
            case .loading:
                ProgressView()
                    .controlSize(.large)
                Text("Reading the current Wi-Fi network…")
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.65))
                Button("Cancel", action: onClose)
                    .buttonStyle(.bordered)
                    .keyboardShortcut(.cancelAction)
            case let .ready(network):
                if let image = QRCodeGenerator.image(for: Data(network.qrPayload.utf8), scale: 9) {
                    Image(nsImage: image)
                        .interpolation(.none)
                        .resizable()
                        .frame(width: 230, height: 230)
                        .padding(12)
                        .background(Color.white, in: RoundedRectangle(cornerRadius: 18))
                }
                Text(network.ssid).font(.title3.weight(.semibold)).textSelection(.enabled)
                Text("Scan this QR code with the Android camera")
                    .font(.callout)
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.62))
                Button("Close", action: onClose).buttonStyle(.borderedProminent)
            case let .failed(message):
                Image(systemName: "wifi.exclamationmark")
                    .font(.system(size: 36))
                    .foregroundStyle(Color.orange)
                Text("Could not share Wi-Fi").font(.title3.weight(.semibold))
                Text(message)
                    .multilineTextAlignment(.center)
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.65))
                HStack {
                    Button("Try Again", action: onRetry).buttonStyle(.borderedProminent)
                    Button("Close", action: onClose).buttonStyle(.bordered)
                }
            }
        }
        .animation(.easeInOut(duration: 0.2), value: presentation.state)
        .padding(embedded ? 0 : 26)
        .frame(width: embedded ? nil : 390)
        .frame(minHeight: 360)
    }
}

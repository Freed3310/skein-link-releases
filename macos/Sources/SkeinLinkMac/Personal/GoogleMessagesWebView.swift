import SwiftUI
import WebKit

struct GoogleMessagesWebView: NSViewRepresentable {
    static let url = URL(string: "https://messages.google.com/web/")!

    @Binding var reloadToken: Int

    func makeNSView(context: Context) -> WKWebView {
        let configuration = WKWebViewConfiguration()
        configuration.websiteDataStore = Self.sessionStore
        let webView = WKWebView(frame: .zero, configuration: configuration)
        webView.customUserAgent = Self.desktopUserAgent
        webView.load(URLRequest(url: Self.url))
        context.coordinator.lastToken = reloadToken
        return webView
    }

    func updateNSView(_ webView: WKWebView, context: Context) {
        guard context.coordinator.lastToken != reloadToken else { return }
        context.coordinator.lastToken = reloadToken
        webView.load(URLRequest(url: Self.url))
    }

    func makeCoordinator() -> Coordinator { Coordinator() }

    final class Coordinator {
        var lastToken = 0
    }

    private static let sessionStore: WKWebsiteDataStore = {
        if #available(macOS 14.0, *) {
            return WKWebsiteDataStore(forIdentifier: UUID(uuidString: "6B1C0A2E-9F4D-4C8B-9B2A-0F5D3E7A1C44")!)
        }
        return .default()
    }()

    private static let desktopUserAgent =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 " +
        "(KHTML, like Gecko) Version/17.0 Safari/605.1.15"

    static func signOut() async {
        let types = WKWebsiteDataStore.allWebsiteDataTypes()
        await sessionStore.removeData(ofTypes: types, modifiedSince: .distantPast)
    }
}

import Foundation
import OSLog

private let wifiShareTimeoutNanoseconds: UInt64 = 15_000_000_000

@MainActor
final class WiFiShareCoordinator {
    private let wifiShareLogger = Logger(subsystem: "com.skeinlink.mac", category: "WiFiShare")
    private var wifiShareTimeoutTask: Task<Void, Never>?
    private var cachedWiFiShareNetwork: WiFiShareNetwork?
    private var wifiSharePresentation: WiFiSharePresentation? { didSet { onPresentation(wifiSharePresentation) } }
    private let authorize: (@escaping (Bool) -> Void) -> Void
    private let load: (WiFiShareNetwork?) async -> Result<WiFiShareNetwork, Error>
    private let sleep: (UInt64) async throws -> Void
    private let onPresentation: (WiFiSharePresentation?) -> Void

    init(authorize: @escaping (@escaping (Bool) -> Void) -> Void,
         onPresentation: @escaping (WiFiSharePresentation?) -> Void,
         load: @escaping (WiFiShareNetwork?) async -> Result<WiFiShareNetwork, Error> = { cached in
             await Task.detached(priority: .userInitiated) {
                 Result { try CurrentWiFiCredentialsProvider.load(cached: cached) }
             }.value
         },
         sleep: @escaping (UInt64) async throws -> Void = { try await Task.sleep(nanoseconds: $0) }) {
        self.authorize = authorize
        self.onPresentation = onPresentation
        self.load = load
        self.sleep = sleep
    }

    func prepareWiFiShare() {
        wifiShareTimeoutTask?.cancel()
        let id = UUID()
        wifiSharePresentation = WiFiSharePresentation(id: id, state: .loading)
        wifiShareLogger.info("Preparing current Wi-Fi QR")
        authorize { [weak self] granted in
            guard let self, self.isWiFiShareLoading(id: id) else { return }
            guard granted else {
                self.wifiShareTimeoutTask?.cancel()
                self.wifiShareTimeoutTask = nil
                self.wifiShareLogger.notice("Wi-Fi QR denied because Location access is unavailable")
                self.wifiSharePresentation = WiFiSharePresentation(
                    id: id,
                    state: .failed(CurrentWiFiCredentialsError.locationDenied.localizedDescription)
                )
                return
            }
            self.loadWiFiShare(id: id)
        }
    }

    private func loadWiFiShare(id: UUID) {
        scheduleWiFiShareTimeout(id: id)
        let cachedNetwork = cachedWiFiShareNetwork
        let load = self.load
        Task { [weak self] in
            let result = await load(cachedNetwork)
            guard let self, self.isWiFiShareLoading(id: id) else { return }
            self.wifiShareTimeoutTask?.cancel()
            self.wifiShareTimeoutTask = nil
            switch result {
            case let .success(network):
                if network != cachedNetwork {
                    self.cachedWiFiShareNetwork = network
                }
                self.wifiShareLogger.info("Current Wi-Fi QR is ready")
                self.wifiSharePresentation = WiFiSharePresentation(id: id, state: .ready(network))
            case let .failure(error):
                self.wifiShareLogger.error("Current Wi-Fi QR failed: \(String(describing: error), privacy: .public)")
                self.wifiSharePresentation = WiFiSharePresentation(
                    id: id,
                    state: .failed(error.localizedDescription)
                )
            }
        }
    }

    func dismissWiFiShare() {
        wifiShareTimeoutTask?.cancel()
        wifiShareTimeoutTask = nil
        wifiSharePresentation = nil
        wifiShareLogger.info("Wi-Fi QR presentation dismissed")
    }

    private func scheduleWiFiShareTimeout(id: UUID) {
        let sleep = self.sleep
        wifiShareTimeoutTask = Task { [weak self] in
            do {
                try await sleep(wifiShareTimeoutNanoseconds)
            } catch {
                return
            }
            guard let self, self.isWiFiShareLoading(id: id) else { return }
            self.wifiShareTimeoutTask = nil
            self.wifiShareLogger.error("Current Wi-Fi QR timed out")
            self.wifiSharePresentation = WiFiSharePresentation(
                id: id,
                state: .failed(CurrentWiFiCredentialsError.timedOut.localizedDescription)
            )
        }
    }

    private func isWiFiShareLoading(id: UUID) -> Bool {
        guard let presentation = wifiSharePresentation, presentation.id == id else { return false }
        guard case .loading = presentation.state else { return false }
        return true
    }

}

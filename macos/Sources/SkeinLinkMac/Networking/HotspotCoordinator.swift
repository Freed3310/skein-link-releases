import Foundation

enum HotspotState: Equatable {
    case idle
    case requesting
    case awaitingConnection
    case connected
    case failed(String)
}

enum HotspotFailure {
    static let noAnswer = "hotspot_no_answer"
    static let settingsUnavailable = "hotspot_settings_unavailable"
}

@MainActor
final class HotspotCoordinator: ObservableObject {
    @Published private(set) var state: HotspotState = .idle

    private weak var server: SkeinLinkServer?
    private var pendingRequestId: String?
    private var timeoutTask: Task<Void, Never>?
    private var lanConnected = false
    private var remoteTetheringActive = false

    private static let answerTimeout: Duration = .seconds(20)

    func attach(server: SkeinLinkServer) {
        self.server = server
    }

    var isActive: Bool {
        switch state {
        case .idle, .failed: return false
        case .requesting, .awaitingConnection, .connected: return true
        }
    }

    var isJoined: Bool { state == .connected }

    func requestHotspot() {
        guard state != .requesting else { return }
        let requestId = UUID().uuidString
        pendingRequestId = requestId
        state = .requesting
        server?.sendHotspotRequest(requestId: requestId)
        startAnswerTimeout()
    }

    func stopHotspot() {
        if let requestId = pendingRequestId {
            server?.sendHotspotStop(requestId: requestId)
        }
        reset()
    }

    func handleRemoteStop() {
        remoteTetheringActive = false
        reset()
    }

    func handleRemoteStatus(active: Bool) {
        remoteTetheringActive = active
        guard active else {
            reset()
            return
        }
        cancelAnswerTimeout()
        pendingRequestId = nil
        state = lanConnected ? .connected : .awaitingConnection
    }

    private func reset() {
        cancelAnswerTimeout()
        pendingRequestId = nil
        remoteTetheringActive = false
        state = .idle
    }

    func handleCredentials(requestId: String, ssid _: String, passphrase _: String, error: String?) {
        let phoneInitiated = requestId.isEmpty && pendingRequestId == nil
        guard phoneInitiated || requestId == pendingRequestId else { return }
        cancelAnswerTimeout()
        pendingRequestId = nil
        if let error, !error.isEmpty {
            state = .failed(error)
        } else {
            state = remoteTetheringActive && lanConnected ? .connected : .awaitingConnection
        }
    }

    func lanConnectionChanged(connected: Bool) {
        lanConnected = connected
        guard remoteTetheringActive else {
            if !connected, state == .connected { state = .idle }
            return
        }
        state = connected ? .connected : .awaitingConnection
    }

    private func startAnswerTimeout() {
        cancelAnswerTimeout()
        timeoutTask = Task { [weak self] in
            try? await Task.sleep(for: Self.answerTimeout)
            guard !Task.isCancelled, let self, self.state == .requesting else { return }
            self.pendingRequestId = nil
            self.state = .failed(HotspotFailure.noAnswer)
        }
    }

    private func cancelAnswerTimeout() {
        timeoutTask?.cancel()
        timeoutTask = nil
    }
}

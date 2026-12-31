import AppKit
import SwiftUI

enum ContentPresentation {
    case window
    case popover
}

enum ContentDestination: Equatable {
    case home
    case clipboard
    case settings
    case notifications
    case files
    case more
    case photos

    var isRoot: Bool {
        self != .notifications && self != .files
    }
}

@MainActor
final class ContentNavigation: ObservableObject {
    @Published private(set) var destination: ContentDestination = .home
    private var returnDestination: ContentDestination = .home

    func select(_ destination: ContentDestination) {
        if destination == .notifications {
            openNotifications()
            return
        }
        if destination == .files {
            openFiles()
            return
        }
        self.destination = destination
        returnDestination = destination
    }

    func openNotifications() {
        if destination.isRoot { returnDestination = destination }
        destination = .notifications
    }

    func openFiles() {
        if destination.isRoot { returnDestination = destination }
        destination = .files
    }

    func goBack() {
        destination = returnDestination
    }

    func reset() {
        destination = .home
        returnDestination = .home
    }
}

struct ContentView: View {
    @ObservedObject var server: SkeinLinkServer
    @ObservedObject var updates: AppUpdateStore
    @ObservedObject var languageStore: AppLanguageStore
    @ObservedObject var themeStore: AppThemeStore
    @ObservedObject var navigation: ContentNavigation
    @ObservedObject var settingsNavigation: SettingsNavigation
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    var presentation: ContentPresentation = .window

    var body: some View {
        let updateNotice = presentation == .window ? updates.notice : nil
        Group {
            if let code = server.pairingCode {
                PairingPresentationView(stage: .confirmation(code),
                    onReject: server.rejectPendingEnrollment, onConfirm: server.confirmPendingEnrollment)
            } else if server.awaitingPairingActivation {
                PairingPresentationView(stage: .awaitingActivation, onReject: server.rejectPendingEnrollment)
            } else if server.pairingSucceeded {
                PairingPresentationView(stage: .success(server.androidDeviceName),
                    onContinue: server.completePairingSuccess)
            } else if server.isPaired {
                HomeView(
                    server: server,
                    mirrorSession: server.screenMirrorSession,
                    macMirrorSession: server.macScreenBroadcastSession,
                    calendarSync: server.calendarSync,
                    document: server.documentScanStore,
                    transfers: server.fileTransferStore,
                    navigation: navigation,
                    settingsNavigation: settingsNavigation,
                    languageStore: languageStore,
                    themeStore: themeStore,
                    presentation: presentation
                )
            } else if let payload = server.pairingPayload,
                      let image = QRCodeGenerator.image(for: payload.encoded()) {
                PairingPresentationView(stage: .qr(image))
            } else if let issue = server.startupIssue {
                startupIssueCard(issue)
            } else if !server.isListening {
                ProgressView("Starting…")
                    .padding(24)
                    .frame(width: contentWidth, height: contentHeight)
            } else {
                ProgressView("Preparing QR…")
                    .padding(24)
                    .frame(width: contentWidth, height: contentHeight)
            }
        }
        .id(contentStateID)
        .transition(reduceMotion ? .identity : .opacity.combined(with: .scale(scale: 0.98)))
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .skeinLinkWindowGlassSurface()
        .disabled(updateNotice != nil)
        .accessibilityHidden(updateNotice != nil)
        .overlay {
            if let updateNotice {
                ZStack {
                    SkeinLinkPalette.backdropBottom.opacity(0.64)
                        .accessibilityHidden(true)
                    AppUpdateDialog(notice: updateNotice, dismiss: updates.dismissNotice)
                }
                .transition(.opacity)
            }
        }
        .animation(reduceMotion ? nil : RedesignMotion.panel, value: updateNotice)
        .environmentObject(updates)
        .environment(\.locale, languageStore.locale)
        .animation(reduceMotion ? nil : RedesignMotion.panel, value: server.isPaired)
        .animation(reduceMotion ? nil : RedesignMotion.panel, value: server.pairingCode)
        .animation(reduceMotion ? nil : RedesignMotion.panel, value: server.pairingSucceeded)
        .animation(reduceMotion ? nil : RedesignMotion.panel, value: server.awaitingPairingActivation)
        .onChange(of: server.isPaired) { isPaired in
            if !isPaired { navigation.reset() }
        }
    }

    private var contentStateID: Int {
        if server.pairingCode != nil { return 0 }
        if server.awaitingPairingActivation { return 6 }
        if server.pairingSucceeded { return 1 }
        if server.isPaired { return 2 }
        if server.pairingPayload != nil { return 3 }
        return server.isListening ? 4 : 5
    }

    private var contentWidth: CGFloat { presentation == .window ? 560 : 400 }
    private var contentHeight: CGFloat { presentation == .window ? 582 : 612 }

    private func startupIssueCard(_ issue: ServerStartupIssue) -> some View {
        VStack(spacing: 18) {
            Image(systemName: issue == .localNetworkUnavailable ? "network.slash" : "exclamationmark.triangle")
                .font(.system(size: 32, weight: .light))
                .foregroundStyle(.secondary)

            VStack(spacing: 7) {
                Text(startupIssueTitle(issue))
                    .font(.system(size: 19, weight: .semibold))
                Text(startupIssueMessage(issue))
                    .font(.system(size: 13.5))
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
            }

            if issue == .localNetworkUnavailable {
                Button("Open System Settings", action: openLocalNetworkSettings)
                    .buttonStyle(.borderedProminent)
                Button("Try Again", action: server.retryStartup)
                    .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 8, roominess: EdgeInsets(top: 4, leading: 8, bottom: 4, trailing: 8)))
            } else {
                Button("Try Again", action: server.retryStartup)
                    .buttonStyle(.borderedProminent)
            }
        }
        .padding(28)
        .frame(width: presentation == .window ? 440 : 340)
        .skeinLinkGlassSurface(cornerRadius: 30)
        .padding(20)
    }

    private func startupIssueTitle(_ issue: ServerStartupIssue) -> LocalizedStringKey {
        switch issue {
        case .localNetworkUnavailable: "Local Network Access Required"
        case .anotherInstance: "Skein Link Is Already Running"
        case .failed: "Skein Link Could Not Start"
        }
    }

    private func startupIssueMessage(_ issue: ServerStartupIssue) -> LocalizedStringKey {
        switch issue {
        case .localNetworkUnavailable:
            "Allow Skein Link to access the local network in System Settings, then try again."
        case .anotherInstance:
            "Close the other copy of Skein Link, then try again."
        case .failed:
            "Restart the app. If the problem continues, collect the Skein Link system log."
        }
    }

    private func openLocalNetworkSettings() {
        guard let url = URL(
            string: "x-apple.systempreferences:com.apple.preference.security?Privacy_LocalNetwork"
        ) else { return }
        NSWorkspace.shared.open(url)
    }

}

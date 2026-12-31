import AppKit
import SwiftUI

enum ScreenStreamingSource: String {
    case android
    case mac
}

@MainActor
final class ScreenStreamingNavigation: ObservableObject {
    @Published var selected: ScreenStreamingSource?
}

struct ScreenStreamingView: View {
    @ObservedObject var navigation: ScreenStreamingNavigation
    @ObservedObject var androidSession: ScreenMirrorSession
    @ObservedObject var macSession: MacScreenBroadcastSession
    let deviceName: String
    let onStartAndroid: () -> Void
    let androidFingerprint: @MainActor () -> String?
    let onRemoteControlEnabledChanged: (Bool) -> Void
    let onRemoteControlGesture: (RemoteControlGesture) -> Void
    let onStopAndroid: () -> Void
    let onSendFilesToAndroid: ([URL]) -> Void
    let onStopMac: () -> Void
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency
    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.locale) private var locale
    @State private var showsRemoteSetup = false
    @State private var showsQualityInfo = false
    @StateObject private var androidSetup = AndroidProjectionSetup()

    var body: some View {
        VStack(spacing: 0) {
            header
                .padding(.horizontal, 28)
                .padding(.top, 22)
                .padding(.bottom, 14)
            SettingsDivider()
            Group {
                switch navigation.selected {
                case .android:
                    MirrorScreenView(
                        session: androidSession,
                        deviceName: deviceName,
                        onRemoteControlEnabledChanged: onRemoteControlEnabledChanged,
                        onRemoteControlGesture: onRemoteControlGesture,
                        onStartStreaming: onStartAndroid,
                        onStopStreaming: onStopAndroid,
                        onSendFiles: onSendFilesToAndroid
                    )
                case .mac:
                    MacScreenBroadcastView(session: macSession, onStop: onStopMac)
                case nil:
                    emptySelection
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .id(navigation.selected)
            .transition(.opacity)
            .animation(reduceMotion ? nil : RedesignMotion.page, value: navigation.selected)
        }
        .frame(minWidth: 900, minHeight: 680)
        .skeinLinkWindowGlassSurface()
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .environment(\.skeinLinkRedesignUI, true)
        .blur(radius: showsRemoteSetup && !reduceTransparency ? 7 : 0)
        .allowsHitTesting(!showsRemoteSetup)
        .accessibilityHidden(showsRemoteSetup)
        .overlay {
            if showsRemoteSetup {
                (colorScheme == .light ? SkeinLinkPalette.onSurface : SkeinLinkPalette.primaryActionLabel)
                    .opacity(0.313725)
                    .contentShape(Rectangle())
                    .onTapGesture { showsRemoteSetup = false }
                    .accessibilityHidden(true)
                RedesignPanel(title: SkeinLinkUILocalization.string("Start from Mac without confirmation", locale: locale),
                              onClose: { showsRemoteSetup = false }) {
                    VStack(alignment: .leading, spacing: 16) {
                        Text("For the first-time setup, open Developer options in Android settings and enable USB debugging or Wireless debugging. Connect your Android to your Mac, allow the connection on Android, then click “Set up Mac start” on your Mac. Once setup is complete, debugging can be turned off. Keep Skein Link accessibility enabled to start streaming from your Mac.")
                            .font(.system(size: 12))
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.66))
                            .fixedSize(horizontal: false, vertical: true)
                            .skeinLinkHeadingInset()
                        AndroidProjectionSetupControls(setup: androidSetup, fingerprint: androidFingerprint)
                        Text("Without this setup, you can still start streaming on Android and approve the standard screen-sharing prompt.")
                            .font(.system(size: 12))
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.66))
                            .skeinLinkHeadingInset()
                    }
                }
                .frame(maxWidth: 560)
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottom)
                .transition(reduceMotion ? .opacity : .opacity.combined(with: .offset(y: 18)))
            }
        }
        .animation(reduceMotion ? nil : RedesignMotion.panel, value: showsRemoteSetup)
        .alert("Streaming quality", isPresented: $showsQualityInfo) {
            Button("OK", role: .cancel) {}
        } message: {
            Text("Image quality depends on your internet connection and adjusts automatically.")
        }
        .onAppear(perform: selectActiveStream)
        .onChange(of: androidSession.state) { _ in selectActiveStream() }
        .onChange(of: macSession.state) { _ in selectActiveStream() }
    }

    private var header: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text("Screen Streaming")
                    .font(.system(size: 19, weight: .semibold)).skeinLinkHeadingInset()
                Spacer()
                Button { showsQualityInfo = true } label: {
                    Image(systemName: "info.circle").font(.system(size: 16)).frame(width: 34, height: 34)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
                .accessibilityLabel(Text("Streaming quality"))
                .help("Streaming quality")
            }
            Text("Choose what you want to stream:")
                .font(.system(size: 11))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.66)).skeinLinkHeadingInset()
            HStack(spacing: 10) {
                sourceButton(
                    title: "Stream Android screen",
                    symbol: "smartphone",
                    source: .android,
                    disabled: oppositeSourceIsActive(.android)
                ) {
                    withAnimation(reduceMotion ? nil : RedesignMotion.page) { navigation.selected = .android }
                }
                sourceButton(
                    title: "Stream this Mac's screen",
                    symbol: "laptopcomputer",
                    source: .mac,
                    disabled: oppositeSourceIsActive(.mac)
                ) {
                    withAnimation(reduceMotion ? nil : RedesignMotion.page) { navigation.selected = .mac }
                }
            }
            if navigation.selected == .android && androidSession.state != .streaming {
                Button { showsRemoteSetup = true } label: {
                    Label("Start from Mac without confirmation", systemImage: "gearshape")
                        .font(.system(size: 11, weight: .medium))
                        .padding(.horizontal, 12).padding(.vertical, 8)
                        .skeinLinkRowSurface(cornerRadius: 10)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
            }
        }
    }

    private func sourceButton(
        title: LocalizedStringKey,
        symbol: String,
        source: ScreenStreamingSource,
        disabled: Bool,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            HStack(spacing: 9) {
                Image(systemName: symbol)
                Text(title).lineLimit(1)
            }
            .font(.system(size: 12, weight: .semibold))
            .foregroundStyle(SkeinLinkPalette.onSurface)
            .frame(maxWidth: .infinity)
            .frame(minHeight: 44)
            .skeinLinkRowSurface(cornerRadius: 13)
            .overlay {
                RoundedRectangle(cornerRadius: 13, style: .continuous)
                    .fill(SkeinLinkPalette.onSurface.opacity(navigation.selected == source ? 0.08 : 0))
                    .allowsHitTesting(false)
            }
            .animation(reduceMotion ? nil : RedesignMotion.page, value: navigation.selected)
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 13))
        .accessibilityAddTraits(navigation.selected == source ? .isSelected : [])
        .disabled(disabled)
    }

    private var emptySelection: some View {
        VStack(spacing: 14) {
            Image(systemName: "rectangle.on.rectangle.slash")
                .font(.system(size: 36, weight: .light))
            Text("Select a screen above to begin")
                .font(.system(size: 12, weight: .medium))
        }
        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.48))
        .transition(.opacity)
    }

    private func oppositeSourceIsActive(_ source: ScreenStreamingSource) -> Bool {
        switch source {
        case .android:
            return macSession.state == .streaming || macSession.state == .selecting
        case .mac:
            return androidSession.state == .streaming
        }
    }

    private func selectActiveStream() {
        if macSession.state == .streaming || macSession.state == .selecting {
            navigation.selected = .mac
        } else if androidSession.state == .streaming {
            navigation.selected = .android
        }
    }
}

private struct MacScreenBroadcastView: View {
    @ObservedObject var session: MacScreenBroadcastSession
    let onStop: () -> Void
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.locale) private var locale
    @State private var accessibilityGranted = MacRemoteControlDispatcher.isAccessibilityTrusted()

    var body: some View {
        VStack(spacing: 18) {
            HStack {
                Spacer()
                Button {
                    NSApp.keyWindow?.toggleFullScreen(nil)
                } label: {
                    Image(systemName: "arrow.up.left.and.arrow.down.right")
                        .font(.system(size: 15))
                        .foregroundStyle(SkeinLinkPalette.onSurface)
                        .frame(width: 38, height: 38)
                        .skeinLinkRowSurface(cornerRadius: 10)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
                .help("Full screen")
                .accessibilityLabel(Text("Full screen"))
            }
            .padding(.horizontal, 28)

            if !accessibilityGranted {
                MacAccessibilityNotice(granted: $accessibilityGranted)
                    .padding(.horizontal, 28)
                    .transition(.opacity.combined(with: .move(edge: .top)))
            }

            laptopPreview
                .frame(maxWidth: 720, maxHeight: 420)

            status

            if session.state == .streaming {
                Button(action: onStop) {
                    Label("Stop streaming", systemImage: "stop.fill")
                        .font(.system(size: 12, weight: .semibold))
                        .padding(.horizontal, 20)
                        .padding(.vertical, 10)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 11))
                .foregroundStyle(SkeinLinkPalette.dangerInk)
                .skeinLinkRowSurface(cornerRadius: 11)
            } else {
                RedesignActionButton(title: "Start streaming", primary: true) { session.chooseContent() }
                    .frame(width: 200)
                    .disabled(session.state == .selecting)
            }
            Spacer(minLength: 18)
        }
        .padding(.top, 18)
        .animation(reduceMotion ? nil : RedesignMotion.page, value: accessibilityGranted)
        .watchingAccessibilityAccess(granted: $accessibilityGranted)
    }

    private var laptopPreview: some View {
        VStack(spacing: 0) {
            GeometryReader { geometry in
                ZStack {
                    RoundedRectangle(cornerRadius: 13, style: .continuous)
                        .fill(SkeinLinkPalette.surfaceFill)
                        .overlay {
                            RoundedRectangle(cornerRadius: 13, style: .continuous)
                                .stroke(SkeinLinkPalette.surfaceStroke, lineWidth: 1)
                        }
                    if let previewImage = session.previewImage {
                        Image(decorative: previewImage, scale: 1)
                            .resizable()
                            .scaledToFill()
                            .frame(
                                width: max(0, geometry.size.width - 12),
                                height: max(0, geometry.size.height - 12)
                            )
                            .clipShape(RoundedRectangle(cornerRadius: 11, style: .continuous))
                    } else {
                        VStack(spacing: 12) {
                            if session.state == .selecting { ProgressView().controlSize(.small) }
                            Image(systemName: "laptopcomputer")
                                .font(.system(size: 36, weight: .light))
                            Text("The Mac screen preview appears here")
                                .font(.system(size: 12))
                        }
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.55))
                    }
                }
            }
            .aspectRatio(previewAspectRatio, contentMode: .fit)
        }
        .padding(.horizontal, 28)
    }

    private var status: some View {
        VStack(spacing: 5) {
            Text(statusTitle)
                .font(.system(size: 19, weight: .semibold))
                .multilineTextAlignment(.center)
            TimelineView(.periodic(from: .now, by: 1)) { context in
                Text(statusDetail(at: context.date))
                    .font(.system(size: 11)).monospacedDigit()
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                    .multilineTextAlignment(.center)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(.horizontal, 28)
    }

    private var statusTitle: String {
        switch session.state {
        case .idle: SkeinLinkUILocalization.string("Ready to stream this Mac", locale: locale)
        case .selecting: SkeinLinkUILocalization.string("Choose a screen or window", locale: locale)
        case .streaming: SkeinLinkUILocalization.string("This Mac is streaming its screen", locale: locale)
        case .failed: SkeinLinkUILocalization.string("Screen streaming is unavailable", locale: locale)
        }
    }

    private func statusDetail(at date: Date) -> String {
        if case let .failed(message) = session.state { return message }
        guard session.state == .streaming, let startedAt = session.startedAt else {
            return SkeinLinkUILocalization.string("Android will be notified after streaming starts", locale: locale)
        }
        let total = max(0, Int(date.timeIntervalSince(startedAt)))
        return String(format: "%02d:%02d:%02d", total / 3_600, total / 60 % 60, total % 60)
    }

    private var previewAspectRatio: CGFloat {
        if let previewImage = session.previewImage, previewImage.height > 0 {
            return CGFloat(previewImage.width) / CGFloat(previewImage.height)
        }
        guard session.width > 0, session.height > 0 else { return 16 / 10 }
        return CGFloat(session.width) / CGFloat(session.height)
    }
}

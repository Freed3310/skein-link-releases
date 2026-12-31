import CoreBluetooth
import SwiftUI

struct ConnectionInfoOverlay: View {
    @ObservedObject var server: SkeinLinkServer
    let onDismiss: () -> Void
    var embeddedInHomeSheet = false
    @StateObject private var monitor = ConnectionDiagnosticsMonitor()
    @Environment(\.locale) private var locale

    @ViewBuilder var body: some View {
        if embeddedInHomeSheet {
            RedesignPanel(title: localized("Restore Android connection"), onClose: onDismiss) {
                TimelineView(.periodic(from: .now, by: 1)) { _ in details }
            }
            .onAppear(perform: monitor.start)
            .onDisappear(perform: monitor.stop)
        } else {
            legacyBody
        }
    }

    private var legacyBody: some View {
        GeometryReader { geometry in
            ZStack {
                Color.black.opacity(0.28)
                    .contentShape(Rectangle())
                    .onTapGesture(perform: onDismiss)
                    .accessibilityHidden(true)
                VStack(spacing: 14) {
                    header
                    Divider().opacity(0.25)
                    ScrollView(.vertical) {
                        TimelineView(.periodic(from: .now, by: 1)) { _ in details }
                            .padding(.trailing, 8)
                    }
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                    Button(action: onDismiss) {
                        Text("Got it")
                            .font(.system(size: 13, weight: .semibold))
                            .foregroundStyle(SkeinLinkPalette.brandInk)
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 10)
                            .background(SkeinLinkPalette.brandInk.opacity(0.12), in: Capsule())
                    }
                    .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 18))
                    .keyboardShortcut(.cancelAction)
                }
                .padding(20)
                .frame(
                    width: min(440, max(0, geometry.size.width - 32)),
                    height: min(460, max(0, geometry.size.height - 32))
                )
                .foregroundStyle(SkeinLinkPalette.onSurface)
                .background(SkeinLinkPalette.surfaceFill, in: RoundedRectangle(cornerRadius: 22, style: .continuous))
                .skeinLinkGlassSurface(cornerRadius: 22)
                .overlay(RoundedRectangle(cornerRadius: 22, style: .continuous).stroke(SkeinLinkPalette.surfaceStroke, lineWidth: 1))
                .shadow(color: .black.opacity(0.18), radius: 12, y: 4)
                .accessibilityIdentifier("connection-info-dialog")
            }
            .frame(width: geometry.size.width, height: geometry.size.height)
        }
        .onAppear(perform: monitor.start)
        .onDisappear(perform: monitor.stop)
    }

    private var header: some View {
        HStack(spacing: 10) {
            Image(systemName: "info.circle")
                .font(.system(size: 20))
                .foregroundStyle(SkeinLinkPalette.brandInk)
            Text("Why isn't there a connection?")
                .font(.system(size: 16, weight: .semibold))
                .fixedSize(horizontal: false, vertical: true)
                .frame(maxWidth: .infinity, alignment: .leading)
                .accessibilityAddTraits(.isHeader).skeinLinkHeadingInset()
            Button(action: onDismiss) {
                Image(systemName: "xmark")
                    .font(.system(size: 12, weight: .medium))
                    .frame(width: 30, height: 30)
            }
            .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 15))
            .accessibilityLabel(Text("Close connection information"))
        }
    }

    private var details: some View {
        let snapshot = ConnectionDiagnosticsSnapshot(
            startupIssue: server.startupIssue,
            bluetoothState: server.bluetoothAvailability,
            bluetoothAuthorization: CBManager.authorization,
            networkAvailable: monitor.networkAvailable,
            cloudEnabled: server.transportPriorityStore.cloudFallbackEnabled
        )
        return VStack(alignment: .leading, spacing: 18) {
            Text("Devices aren’t connected.")
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.65))
            let issues = snapshot.issues
            ForEach(issues, id: \.self) { issue in
                VStack(alignment: .leading, spacing: 7) {
                    Text(localized(issue.titleKey))
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundStyle(SkeinLinkPalette.brandInk)
                    Text(localized(issue.detailKey))
                    Text(localized(issue.solutionKey))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.65))
                }
            }
            if issues.isEmpty {
                Divider().opacity(0.25)
                Text("What you can try").font(.system(size: 13, weight: .semibold))
                Text("Open Skein Link on both devices. Connect them to the same Wi-Fi network, move them closer for Bluetooth, or connect them with a USB data cable.")
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.65))
            }
        }
        .font(.system(size: 13))
        .fixedSize(horizontal: false, vertical: true)
        .frame(maxWidth: .infinity, alignment: .leading).skeinLinkHeadingInset()
    }

    private func localized(_ key: String) -> String {
        String(localized: String.LocalizationValue(key), bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
    }
}

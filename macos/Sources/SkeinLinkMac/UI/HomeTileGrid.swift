import SwiftUI

struct HomeQuickAction: Identifiable {
    let id: String
    let symbol: String
    let label: String
    let detail: String
    var isActive = false
    var isEnabled = true
    let action: () -> Void
}

struct HomeNavigationSyncItem: Identifiable {
    let id: String
    let symbol: String
    let label: String
    let status: String
    var requiresSetup = false
    let action: () -> Void
}

struct HomeBottomAction: Identifiable {
    let id: String
    let symbol: String
    let label: String
    let detail: String
    var isLoading = false
    var isEnabled = true
    let action: () -> Void
}

struct HomeControlSections<HotspotHint: View>: View {
    let quickActions: [HomeQuickAction]
    @Binding var clipboardSyncEnabled: Bool
    let navigationItems: [HomeNavigationSyncItem]
    @Binding var androidMicrophoneEnabled: Bool
    var androidMicrophoneError: String?
    @ObservedObject var microphoneInstaller: AndroidMicrophoneDriverInstaller
    @ObservedObject var focusMode: FocusModeStore
    @ObservedObject var documentScan: DocumentScanStore
    var onCancelDocumentScan: () -> Void
    let bottomActions: [HomeBottomAction]
    @ViewBuilder var hotspotHint: HotspotHint

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            HStack(spacing: 10) {
                ForEach(quickActions) { action in
                    quickActionButton(action)
                }
            }

            hotspotHint

            VStack(alignment: .leading, spacing: 9) {
                sectionTitle("Synchronization")
                VStack(spacing: 0) {
                    clipboardRow
                    ForEach(navigationItems) { item in
                        Divider().opacity(0.18)
                        navigationRow(item)
                    }
                }
                .clipShape(RoundedRectangle(cornerRadius: 20, style: .continuous))
                .skeinLinkGlassSurface(cornerRadius: 20)
                .overlay(
                    RoundedRectangle(cornerRadius: 20, style: .continuous)
                        .stroke(SkeinLinkPalette.onSurface.opacity(0.1), lineWidth: 1)
                )
            }

            VStack(alignment: .leading, spacing: 9) {
                sectionTitle("Microphone")
                VStack(spacing: 0) {
                    mediaMicrophoneRow
                }
                .skeinLinkGlassSurface(cornerRadius: 20)
                .overlay(
                    RoundedRectangle(cornerRadius: 20, style: .continuous)
                        .stroke(SkeinLinkPalette.onSurface.opacity(0.1), lineWidth: 1)
                )
            }

            VStack(alignment: .leading, spacing: 9) {
                sectionTitle("Tools")
                VStack(spacing: 0) {
                    FocusModeRow(store: focusMode)
                    Divider().opacity(0.18)
                    ForEach(bottomActions.indices, id: \.self) { index in
                        if index > bottomActions.startIndex {
                            Divider().opacity(0.18)
                        }
                        bottomActionButton(bottomActions[index])
                        if bottomActions[index].id == "document-scan" {
                            DocumentScanStatusView(store: documentScan, onCancel: onCancelDocumentScan)
                        }
                    }
                }
                .clipShape(RoundedRectangle(cornerRadius: 20, style: .continuous))
                .skeinLinkGlassSurface(cornerRadius: 20)
                .overlay(
                    RoundedRectangle(cornerRadius: 20, style: .continuous)
                        .stroke(SkeinLinkPalette.onSurface.opacity(0.1), lineWidth: 1)
                )
            }
        }
    }

    private func sectionTitle(_ title: String) -> some View {
        Text(LocalizedStringKey(title))
            .font(.system(size: 14.5, weight: .semibold))
            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.68))
            .padding(.leading, 6)
            .padding(.trailing, 2)
    }

    private func quickActionButton(_ action: HomeQuickAction) -> some View {
        let shape = RoundedRectangle(cornerRadius: 22, style: .continuous)
        return Button(action: action.action) {
            VStack(alignment: .leading, spacing: 0) {
                HStack {
                    iconBadge(action.symbol, active: action.isActive, size: 40)
                    Spacer()
                    Image(systemName: "chevron.right")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.48))
                }
                Spacer(minLength: 12)
                Text(LocalizedStringKey(action.label))
                    .font(.system(size: 14.5, weight: .semibold))
                    .lineLimit(1)
                Text(LocalizedStringKey(action.detail))
                    .font(.system(size: 11))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.56))
                    .lineLimit(1)
                    .minimumScaleFactor(0.8)
                    .padding(.top, 4)
            }
            .padding(15)
            .frame(maxWidth: .infinity, minHeight: 96, alignment: .leading)
            .contentShape(shape)
            .background(actionBackground(action.isActive), in: shape)
            .skeinLinkGlassSurface(cornerRadius: 22)
            .overlay(
                shape.stroke(SkeinLinkPalette.onSurface.opacity(action.isActive ? 0.2 : 0.1), lineWidth: 1)
            )
        }
        .buttonStyle(SkeinLinkTileButtonStyle())
        .disabled(!action.isEnabled)
        .opacity(action.isEnabled ? 1 : 0.6)
    }

    private var clipboardRow: some View {
        HStack(spacing: 10) {
            iconBadge("list.bullet.rectangle", size: 34)
            syncText(label: "Clipboard", status: focusMode.isActive ? "Paused by Focus" : "Syncs automatically")
            Toggle("", isOn: $clipboardSyncEnabled)
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.small)
        }
        .padding(.horizontal, 13)
        .frame(minHeight: 62)
    }

    private var mediaMicrophoneRow: some View {
        HStack(spacing: 10) {
            iconBadge("mic", size: 34)
            syncText(
                label: "Use Android microphone as Mac microphone",
                status: microphoneStatus,
                requiresSetup: microphoneInstaller.lastError != nil || androidMicrophoneError != nil
            )
            Toggle("", isOn: $androidMicrophoneEnabled)
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.small)
                .disabled(microphoneInstaller.isInstalling)
        }
        .padding(.horizontal, 13)
        .frame(minHeight: 62)
    }

    private var microphoneStatus: String {
        if microphoneInstaller.isInstalling { return "Installing…" }
        if let error = microphoneInstaller.lastError { return error }
        if let androidMicrophoneError {
            switch androidMicrophoneError {
            case "permission_required": return String(localized: "Grant the microphone permission on your Android")
            case "background_start_not_allowed": return String(localized: "Unlock your Android and try again")
            default: return String(localized: "Android could not turn on the microphone")
            }
        }
        return androidMicrophoneEnabled ? "Active on Mac" : "Off"
    }

    private func bottomActionButton(_ action: HomeBottomAction) -> some View {
        return Button(action: action.action) {
            HStack(spacing: 12) {
                iconBadge(action.symbol, size: 38)
                VStack(alignment: .leading, spacing: 3) {
                    Text(LocalizedStringKey(action.label))
                        .font(.system(size: 13.5, weight: .semibold))
                    Text(LocalizedStringKey(action.detail))
                        .font(.system(size: 10.5))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.56))
                        .lineLimit(2)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                if action.isLoading {
                    ProgressView().controlSize(.small)
                } else {
                    Image(systemName: "chevron.right")
                        .font(.system(size: 11, weight: .bold))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.44))
                }
            }
            .padding(.horizontal, 14)
            .frame(maxWidth: .infinity, minHeight: 66)
            .contentShape(Rectangle())
        }
        .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 0, fillsWidth: true))
        .disabled(!action.isEnabled)
        .opacity(action.isEnabled ? 1 : 0.55)
    }

    private func navigationRow(_ item: HomeNavigationSyncItem) -> some View {
        Button(action: item.action) {
            HStack(spacing: 10) {
                iconBadge(item.symbol, size: 34)
                syncText(label: item.label, status: item.status, requiresSetup: item.requiresSetup)
                HStack(spacing: 5) {
                    Text("Configure")
                    Image(systemName: "chevron.right")
                        .font(.system(size: 10, weight: .bold))
                }
                .font(.system(size: 10.5, weight: .semibold))
                .foregroundStyle(Color.accentColor)
            }
            .padding(.horizontal, 13)
            .frame(minHeight: 62)
            .contentShape(Rectangle())
        }
        .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 0, fillsWidth: true))
    }

    private func syncText(label: String, status: String, requiresSetup: Bool = false) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(LocalizedStringKey(label))
                .font(.system(size: 13, weight: .semibold))
            if !status.isEmpty {
                Text(LocalizedStringKey(status))
                    .font(.system(size: 10.5))
                    .foregroundStyle(requiresSetup ? Color.orange : SkeinLinkPalette.onSurface.opacity(0.56))
                    .lineLimit(2)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func iconBadge(_ symbol: String, active: Bool = false, size: CGFloat) -> some View {
        Image(systemName: symbol)
            .font(.system(size: size == 40 ? 18 : 15, weight: .medium))
            .frame(width: size, height: size)
            .background(
                RoundedRectangle(cornerRadius: size == 40 ? 13 : 10, style: .continuous)
                    .fill(SkeinLinkPalette.onSurface.opacity(active ? 0.2 : 0.09))
            )
    }

    private func actionBackground(_ isActive: Bool) -> some ShapeStyle {
        if isActive {
            return AnyShapeStyle(
                LinearGradient(
                    colors: [
                        SkeinLinkBrand.gradientStart.opacity(0.34),
                        SkeinLinkBrand.gradientEnd.opacity(0.28),
                    ],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                )
            )
        }
        return AnyShapeStyle(SkeinLinkPalette.onSurface.opacity(0.045))
    }
}

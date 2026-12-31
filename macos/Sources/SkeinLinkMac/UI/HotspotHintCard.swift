import SwiftUI

struct HotspotHintCard: View {
    var state: HotspotState
    var onTurnOn: () -> Void
    var onDismiss: (() -> Void)?
    @Environment(\.locale) private var locale

    var body: some View {
        HStack(alignment: .center, spacing: 10) {
            Image(systemName: "wifi")
                .font(.system(size: 13, weight: .medium))
                .foregroundStyle(SkeinLinkPalette.brandInk)
            VStack(alignment: .leading, spacing: 2) {
                Text("No shared Wi-Fi")
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(SkeinLinkPalette.onSurface)
                Text(subtitle)
                    .font(.system(size: 11))
                    .foregroundStyle(subtitleColor)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 8)
            action

            if let onDismiss {
                Button(action: onDismiss) {
                    Image(systemName: "xmark")
                        .font(.system(size: 9, weight: .bold))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.45))
                        .frame(width: 22, height: 22)
                        .contentShape(Rectangle())
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
                .help("Dismiss")
            }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 10)
        .background(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .fill(SkeinLinkPalette.brandInk.opacity(0.09))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .stroke(SkeinLinkPalette.brandInk.opacity(0.26), lineWidth: 1)
        )
    }

    @ViewBuilder
    private var action: some View {
        if HotspotStatusDisplay.isBusy(state) {
            ProgressView()
                .controlSize(.small)
                .frame(width: 22, height: 22)
        } else {
            Button(action: onTurnOn) {
                Text(actionTitle)
                    .lineLimit(1)
                    .fixedSize(horizontal: true, vertical: false)
                    .padding(.horizontal, 12)
                    .padding(.vertical, 6)
                    .background(Capsule().fill(SkeinLinkPalette.brandInk.opacity(0.16)))
                    .overlay(Capsule().stroke(SkeinLinkPalette.brandInk.opacity(0.3), lineWidth: 1))
            }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 13))
                .font(.system(size: 11.5, weight: .semibold))
                .foregroundStyle(SkeinLinkPalette.brandInk)
                .layoutPriority(1)
        }
    }

    private var retrying: Bool { HotspotStatusDisplay.isFailure(state) }

    private var actionTitle: LocalizedStringKey {
        if retrying { return "Try again" }
        if state == .awaitingConnection { return "Open on Android" }
        return "Turn on"
    }

    private var subtitle: String {
        HotspotStatusDisplay.text(for: state, locale: locale)
            ?? String(localized: "Your Android can share a faster network", locale: locale)
    }

    private var subtitleColor: Color {
        retrying ? Color.orange.opacity(0.95) : SkeinLinkPalette.onSurface.opacity(0.6)
    }
}

struct HotspotHintSlot: View {
    @ObservedObject var hotspot: HotspotCoordinator
    @ObservedObject var priorityStore: TransportPriorityStore
    let activeTransportId: String?
    var onTurnOn: () -> Void
    var onDismiss: (() -> Void)?
    var topSpacing: CGFloat = 0
    @State private var measuredHeight: CGFloat = 0

    var body: some View {
        HotspotHintCard(state: hotspot.state, onTurnOn: onTurnOn, onDismiss: onDismiss)
            .background(
                GeometryReader { geometry in
                    Color.clear.preference(key: HotspotHintHeightKey.self, value: geometry.size.height)
                }
            )
            .onPreferenceChange(HotspotHintHeightKey.self) { height in
                if height > 0 { measuredHeight = height }
            }
            .frame(height: shows ? measuredHeight : 0, alignment: .top)
            .opacity(shows ? 1 : 0)
            .clipped()
            .allowsHitTesting(shows)
            .padding(.top, shows ? topSpacing : 0)
            .animation(.easeInOut(duration: 0.22), value: shows)
    }

    private var shows: Bool {
        shouldShowHotspotHint(
            activeTransportId: activeTransportId,
            isJoined: hotspot.isJoined,
            isDismissed: onDismiss != nil && priorityStore.hotspotHintDismissed
        )
    }
}

func shouldShowHotspotHint(activeTransportId: String?, isJoined: Bool, isDismissed: Bool) -> Bool {
    activeTransportId == TransportPriority.ble && !isJoined && !isDismissed
}

private struct HotspotHintHeightKey: PreferenceKey {
    static var defaultValue: CGFloat = 0

    static func reduce(value: inout CGFloat, nextValue: () -> CGFloat) {
        value = max(value, nextValue())
    }
}

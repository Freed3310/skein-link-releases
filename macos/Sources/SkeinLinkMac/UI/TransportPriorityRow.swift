import SwiftUI

enum TransportDisplay {
    struct Info {
        let title: String
        let subtitle: String
    }

    static func info(for id: String, locale: Locale) -> Info {
        switch id {
        case TransportPriority.lan:
            return Info(
                title: "INTERNET",
                subtitle: String(
                    localized: "Connect both devices to the same Wi-Fi network. If they use different networks, set up your own relay server.",
                    bundle: SkeinLinkUILocalization.bundle(for: locale),
                    locale: locale
                )
            )
        case TransportPriority.usb:
            return Info(
                title: String(localized: "USB cable", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale),
                subtitle: String(
                    localized: "Connect Android to your Mac with a cable. You can send files and share your screen without Wi-Fi.",
                    bundle: SkeinLinkUILocalization.bundle(for: locale),
                    locale: locale
                )
            )
        default:
            return Info(
                title: String(localized: "Bluetooth", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale),
                subtitle: String(
                    localized: "Shares only text and notifications when your devices are nearby.",
                    bundle: SkeinLinkUILocalization.bundle(for: locale),
                    locale: locale
                )
            )
        }
    }
}

enum HotspotStatusDisplay {
    static func text(for state: HotspotState, locale: Locale) -> String? {
        switch state {
        case .idle:
            return nil
        case .requesting:
            return String(localized: "Opening hotspot settings on Android…", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
        case .awaitingConnection:
            return String(localized: "Turn on the hotspot and connect this Mac", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
        case .connected:
            return String(localized: "Connected · INTERNET", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
        case let .failed(reason):
            return failureText(reason, locale: locale)
        }
    }

    static func isFailure(_ state: HotspotState) -> Bool {
        if case .failed = state { return true }
        return false
    }

    static func isBusy(_ state: HotspotState) -> Bool {
        switch state {
        case .requesting: return true
        case .idle, .awaitingConnection, .connected, .failed: return false
        }
    }

    private static func failureText(_ reason: String, locale: Locale) -> String {
        if let known = knownFailures(locale: locale)[reason] { return known }
        if reason.hasPrefix("hotspot_failed_") {
            return String(localized: "Android could not start the hotspot", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
        }
        return reason
    }

    private static func knownFailures(locale: Locale) -> [String: String] {
        [
            HotspotFailure.noAnswer: String(localized: "Android did not answer", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale),
            HotspotFailure.settingsUnavailable: String(
                localized: "Open hotspot settings on Android manually",
                locale: locale
            ),
        ]
    }
}

private struct TransportRowFrames: PreferenceKey {
    static let defaultValue: [String: CGRect] = [:]

    static func reduce(value: inout [String: CGRect], nextValue: () -> [String: CGRect]) {
        value.merge(nextValue()) { _, new in new }
    }
}

struct TransportPriorityList: View {
    @ObservedObject var priorityStore: TransportPriorityStore
    var usbState: UsbConnectionState

    @State private var dragging: String?
    @State private var rowFrames: [String: CGRect] = [:]
    @Environment(\.locale) private var locale

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    private static let space = "transportPriorityList"

    var body: some View {
        VStack(spacing: 0) {
            ForEach(Array(TransportPriority.visibleOrder(priorityStore.order).enumerated()), id: \.element) { index, id in
                if index > 0 { SettingsDivider() }
                row(id: id, position: index + 1)
            }
        }
        .coordinateSpace(name: Self.space)
        .onPreferenceChange(TransportRowFrames.self) { rowFrames = $0 }
    }

    private func row(id: String, position: Int) -> some View {
        let info = TransportDisplay.info(for: id, locale: locale)
        return HStack(alignment: .center, spacing: 11) {
            Image(systemName: "line.3.horizontal")
                .font(.system(size: 11))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.45))
            Text("\(position)")
                .font(.system(size: 10.5, weight: .bold))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                .frame(width: 19, height: 19)
                .background(RoundedRectangle(cornerRadius: 6, style: .continuous).fill(SkeinLinkPalette.onSurface.opacity(0.12)))
            VStack(alignment: .leading, spacing: 4) {
                Text(verbatim: info.title).font(.system(size: 12, weight: .semibold))
                Text(verbatim: info.subtitle).font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                    .fixedSize(horizontal: false, vertical: true)
                usbStatus(for: id)
            }
            .skeinLinkHeadingInset()
            Spacer(minLength: 8)
            HStack(spacing: 2) {
                priorityButton(id: id, direction: -1, symbol: "chevron.up", label: "Move up", disabled: position == 1)
                priorityButton(id: id, direction: 1, symbol: "chevron.down", label: "Move down",
                               disabled: position == TransportPriority.visibleOrder(priorityStore.order).count)
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 12)
        .background(rowBackground(id: id))
        .contentShape(Rectangle())
        .zIndex(dragging == id ? 1 : 0)
        .gesture(dragGesture(for: id))
    }

    private func priorityButton(id: String, direction: Int, symbol: String, label: LocalizedStringKey, disabled: Bool) -> some View {
        Button {
            var order = TransportPriority.visibleOrder(priorityStore.order)
            guard let index = order.firstIndex(of: id), order.indices.contains(index + direction) else { return }
            order.swapAt(index, index + direction)
            withAnimation(reduceMotion ? nil : RedesignMotion.page) { priorityStore.setOrder(order) }
        } label: {
            Image(systemName: symbol).font(.system(size: 11)).frame(width: 27, height: 30)
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 8))
        .accessibilityLabel(Text(label))
        .disabled(disabled)
    }

    @ViewBuilder
    private func usbStatus(for id: String) -> some View {
        if id == TransportPriority.usb, usbState == .connected {
            Text("Connected over the cable")
                .font(.system(size: 11))
                .foregroundStyle(SkeinLinkPalette.brandInk)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private func rowBackground(id: String) -> some View {
        ZStack {
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .fill(dragging == id ? SkeinLinkPalette.onSurface.opacity(0.12) : Color.clear)
            GeometryReader { geometry in
                Color.clear.preference(
                    key: TransportRowFrames.self,
                    value: [id: geometry.frame(in: .named(Self.space))]
                )
            }
        }
    }

    private func dragGesture(for id: String) -> some Gesture {
        DragGesture(minimumDistance: 5, coordinateSpace: .named(Self.space))
            .onChanged { value in
                if dragging != id { dragging = id }
                moveIfCrossed(id: id, y: value.location.y)
            }
            .onEnded { _ in dragging = nil }
    }

    private func moveIfCrossed(id: String, y: CGFloat) {
        guard
            let targetId = rowFrames.first(where: { $0.value.minY <= y && y < $0.value.maxY })?.key,
            targetId != id
        else { return }
        var order = TransportPriority.visibleOrder(priorityStore.order)
        guard
            let from = order.firstIndex(of: id),
            let to = order.firstIndex(of: targetId)
        else { return }
        order.remove(at: from)
        order.insert(id, at: to)
        withAnimation(reduceMotion ? nil : RedesignMotion.page) {
            priorityStore.setOrder(order)
        }
    }
}

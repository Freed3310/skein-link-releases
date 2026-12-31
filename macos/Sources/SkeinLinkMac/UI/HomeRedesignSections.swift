import AppKit
import QuartzCore
import SwiftUI

struct HomeRedesignSections: View {
    @ObservedObject var server: SkeinLinkServer
    @ObservedObject var focus: FocusModeStore
    @ObservedObject var document: DocumentScanStore
    @ObservedObject var transfers: FileTransferStore
    @ObservedObject var calendar: CalendarSyncCoordinator
    let actions: [HomeQuickAction]
    var onTools: () -> Void
    var onFocusDuration: () -> Void
    var onSync: () -> Void
    var panelFocus: FocusState<HomePanel?>.Binding
    @Environment(\.locale) private var locale
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var hasTask: Bool {
        document.phase != .idle || transfers.items.contains { $0.state.isUnfinished } || server.isRemoteScanPending || server.screenMirrorSession.state == .streaming || server.macScreenBroadcastSession.state == .streaming || server.macScreenBroadcastSession.state == .selecting
    }

    var body: some View {
        VStack(alignment: .leading, spacing: hasTask ? 12 : 16) {
            HStack(alignment: .top, spacing: 10) {
                ForEach(actions) { action in
                    Button(action: action.action) {
                        VStack(alignment: .leading, spacing: 0) {
                            HStack {
                                Image(systemName: action.symbol).font(.system(size: 22))
                                Spacer()
                                Image(systemName: "arrow.up.right").font(.system(size: 12))
                                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.45))
                            }
                            .frame(height: 26)
                            .padding(.bottom, hasTask ? 7 : 11)
                            Text(LocalizedStringKey(action.label))
                                .font(.system(size: 14, weight: .semibold))
                                .fixedSize(horizontal: false, vertical: true)
                            if !hasTask {
                                Text(LocalizedStringKey(action.detail)).font(.system(size: 10))
                                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                                    .padding(.top, 6)
                                    .fixedSize(horizontal: false, vertical: true)
                            }
                        }
                        .padding(EdgeInsets(top: hasTask ? 12 : 15, leading: hasTask ? 12 : 16, bottom: 13, trailing: hasTask ? 12 : 16))
                        .frame(maxWidth: .infinity, minHeight: hasTask ? 84 : 108, maxHeight: .infinity, alignment: .topLeading)
                        .skeinLinkRowSurface(cornerRadius: 16)
                    }
                    .buttonStyle(RedesignButtonStyle(cornerRadius: 16))
                    .disabled(!action.isEnabled)
                }
            }
            .fixedSize(horizontal: false, vertical: true)
            .padding(.bottom, hasTask ? 2 : 4)

            VStack(spacing: 9) {
                HStack {
                    Text("Tools").font(.system(size: 11, weight: .medium)).skeinLinkHeadingInset()
                    Spacer()
                    Text("Always at hand").font(.system(size: 10))
                }
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.6))
                HStack(spacing: 9) {
                    CompactFocusControl(store: focus, onDuration: onFocusDuration, durationFocus: panelFocus)
                    Button(action: onTools) {
                        HStack(spacing: 8) {
                            Image(systemName: "square.grid.2x2").font(.system(size: 16))
                            Text("All tools").font(.system(size: 12, weight: .semibold))
                                .fixedSize(horizontal: false, vertical: true)
                        }
                        .padding(.horizontal, 13)
                        .frame(minHeight: 47)
                        .skeinLinkRowSurface(cornerRadius: 13)
                    }
                    .buttonStyle(RedesignButtonStyle(cornerRadius: 13))
                    .focused(panelFocus, equals: .tools)
                }
            }

            RedesignRow(symbol: focus.isActive ? "pause" : "arrow.triangle.2.circlepath",
                        title: "Synchronization", detail: summary, compact: hasTask, action: onSync)
                .skeinLinkRowSurface(cornerRadius: 13)
                .focused(panelFocus, equals: .sync)

            DocumentScanStatusView(store: document, onCancel: server.cancelDocumentScan)

            ForEach(transfers.items.filter { $0.state.isUnfinished && $0.id != document.requestID }) { item in
                HomeTransferCard(item: item,
                                 onPause: { server.pauseFileTransfer(item.id) },
                                 onResume: { server.resumeFileTransfer(item.id) },
                                 onCancel: { server.cancelFileTransfer(item.id) })
            }
        }
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .animation(reduceMotion ? nil : RedesignMotion.page, value: hasTask)
    }

    private var summary: String {
        if server.activeTransportId == nil && server.bleConnectionState != .connected {
            return "Resumes when connected"
        }
        if focus.isActive { return "Clipboard and notifications paused by Focus" }
        let count = [server.clipboardSyncEnabled, server.notificationsEnabled, calendar.isEnabled].filter { $0 }.count
        if count == 3 { return "Clipboard, notifications and calendar" }
        if count == 0 { return "Everything is off" }
        return String(format: String(localized: "%lld of 3 enabled", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale), Int64(count))
    }
}

struct QuickSyncPanel: View {
    @ObservedObject var server: SkeinLinkServer
    @ObservedObject var calendar: CalendarSyncCoordinator
    @ObservedObject var reminders: ReminderSyncCoordinator
    @ObservedObject var focus: FocusModeStore
    var onSettings: () -> Void
    var onNotifications: () -> Void
    var onStopFocus: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text(focus.isActive ? "Clipboard and notifications paused by Focus" : "Choose what to share between your Android and Mac.")
                .font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                .fixedSize(horizontal: false, vertical: true).skeinLinkHeadingInset()
            VStack(spacing: 0) {
                syncToggle("Clipboard exchange", detail: "Text and photos between devices", symbol: "doc.on.clipboard", value: $server.clipboardSyncEnabled)
                    .disabled(focus.isActive)
                Divider().opacity(0.2)
                syncToggle(
                    "Automatically copy codes",
                    detail: "Codes go only to your paired Mac. Occasionally, other text may be mistaken for a code.",
                    symbol: "number",
                    value: $server.oneTimeCodeEnabled
                )
                .disabled(focus.isActive)
                Divider().opacity(0.2)
                syncToggle("Notifications", detail: "Show Android notifications on Mac", symbol: "bell", value: $server.notificationsEnabled)
                    .disabled(focus.isActive)
                Divider().opacity(0.2)
                syncToggle("Calendar", detail: "Events between devices", symbol: "calendar", value: $calendar.isEnabled)
            }
            .skeinLinkRowSurface(cornerRadius: 14)
            InlineCalendarInterval(selection: $server.calendarSyncIntervalMinutes,
                                   enabled: calendar.isEnabled || reminders.isEnabled)
            Text(calendar.isEnabled || reminders.isEnabled ? "The chosen interval applies to calendar and reminders." : "Sync is off. Your selected interval is saved.")
                .font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).lineSpacing(4).skeinLinkHeadingInset()
            CalendarSetupGuide()
            RedesignActionButton(title: "All synchronization settings", action: onSettings)
            RedesignActionButton(title: "Notification settings", action: onNotifications)
            if focus.isActive {
                RedesignActionButton(title: "Turn Focus off", primary: true, action: onStopFocus)
            }
        }
    }

    private func syncToggle(_ title: LocalizedStringKey, detail: LocalizedStringKey, symbol: String, value: Binding<Bool>) -> some View {
        HStack(spacing: 11) {
            Image(systemName: symbol).frame(width: 22)
            Toggle(isOn: value) {
                VStack(alignment: .leading, spacing: 4) {
                    Text(title).font(.system(size: 12, weight: .semibold))
                    Text(detail).font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                }
            }.toggleStyle(RedesignToggleStyle()).accessibilityLabel(Text(title))
        }
        .font(.system(size: 12))
        .padding(13)
        .frame(minHeight: 58)
    }
}

struct CalendarSetupGuide: View {
    @State private var expanded = false
    @State private var troubleshooting = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        RedesignList(cornerRadius: 14) {
            disclosure("How to set up a local calendar", symbol: "calendar.badge.plus", open: $expanded)
            if expanded {
                Divider().opacity(0.2)
                VStack(alignment: .leading, spacing: 12) {
                    step("1.circle", "Open Calendar on your Mac. Look for On My Mac in the sidebar.")
                    step("2.circle", "If it’s there, turn on calendar sync in Skein Link and allow full calendar access if asked.")
                    step("checkmark.circle", "After the next sync, look for calendars named Skein Link under On My Mac. Select them to see your events.")
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(14)
                Divider().opacity(0.2)
                disclosure("I can’t find On My Mac", symbol: "questionmark.circle", open: $troubleshooting)
                if troubleshooting {
                    VStack(alignment: .leading, spacing: 12) {
                        step("1.circle", "In Calendar, choose File → New Calendar → On My Mac. Name it Skein Link. If you see that option, you’re done.")
                        step("exclamationmark.triangle", "No On My Mac option? First check that your latest events are saved online. If you’re unsure, stop here.")
                        step("2.circle", "Quit Skein Link. In Calendar, open Calendar → Settings → Accounts. Note which accounts are on.")
                        step("3.circle", "For each of those accounts, uncheck Enable this account. Events will disappear temporarily. Don’t delete any accounts.")
                        step("4.circle", "Choose File → New Calendar → On My Mac. Name it Skein Link and add one event to it so the calendar stays visible.")
                        step("5.circle", "Turn the same accounts back on. Wait for your events to return, then open Skein Link and turn on calendar sync.")
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(14)
                }
            }
        }
    }

    private func disclosure(_ title: LocalizedStringKey, symbol: String, open: Binding<Bool>) -> some View {
        Button {
            withAnimation(reduceMotion ? nil : RedesignMotion.panel) { open.wrappedValue.toggle() }
        } label: {
            HStack(spacing: 11) {
                Image(systemName: symbol).font(.system(size: 15)).frame(width: 22)
                Text(title).font(.system(size: 12, weight: .semibold))
                    .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 0)
                Image(systemName: "chevron.down").font(.system(size: 11, weight: .semibold))
                    .rotationEffect(.degrees(open.wrappedValue ? 180 : 0))
            }
            .padding(14)
            .contentShape(Rectangle())
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 0))
        .accessibilityValue(open.wrappedValue ? Text("Expanded") : Text("Collapsed"))
    }

    private func step(_ symbol: String, _ text: LocalizedStringKey) -> some View {
        HStack(alignment: .top, spacing: 11) {
            Image(systemName: symbol).font(.system(size: 15)).frame(width: 22).accessibilityHidden(true)
            Text(text).font(.system(size: 12)).lineSpacing(3)
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.86))
                .fixedSize(horizontal: false, vertical: true)
        }
    }
}

struct ToolMicrophoneControl: View {
    @ObservedObject var server: SkeinLinkServer
    @ObservedObject var installer: AndroidMicrophoneDriverInstaller

    var body: some View {
        RedesignToolRow(symbol: "mic", title: "Android microphone", detail: detail, busy: installer.isInstalling, cornerRadius: 15) {
            server.androidMicrophoneEnabled.toggle()
        }
        .disabled(installer.isInstalling)
        .accessibilityValue(Text(server.androidMicrophoneEnabled ? "On" : "Off"))
    }

    private var detail: String {
        if installer.isInstalling || installer.lastError != nil || server.androidMicrophoneError != nil { return status }
        return server.androidMicrophoneEnabled ? "On · click to turn off" : "Use Android as a Mac microphone"
    }

    private var status: String {
        if installer.isInstalling { return String(localized: "Installing…") }
        if let error = installer.lastError { return error }
        if let error = server.androidMicrophoneError {
            switch error {
            case "permission_required": return String(localized: "Grant the microphone permission on your Android")
            case "background_start_not_allowed": return String(localized: "Unlock your Android and try again")
            default: return String(localized: "Android could not turn on the microphone")
            }
        }
        return String(localized: server.androidMicrophoneEnabled ? "Active on Mac" : "Off")
    }
}

struct PhonePhotoOverview: View {
    @Environment(\.floatingNavigationInset) private var navigationInset
    @ObservedObject var store: FileBrowserStore
    @State private var browserClientID = UUID()
    var onBrowse: () -> Void
    var onRefresh: () -> Void
    var canRefresh: Bool
    var onPreview: (StorageEntry) -> Void
    var onThumbnail: (StorageEntry) -> Void

    private var photos: [StorageEntry] {
        guard store.isMediaDirectory else { return [] }
        return store.entries.filter { !$0.isDirectory && $0.mimeType.hasPrefix("image/") }
    }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 0) {
                RedesignPageHeader(title: "Photos") {
                    Button(action: onRefresh) {
                        Image(systemName: "arrow.clockwise").font(.system(size: 16))
                            .frame(width: 38, height: 38)
                            .background(SkeinLinkPalette.surfaceFill, in: RoundedRectangle(cornerRadius: 11))
                    }
                    .buttonStyle(RedesignButtonStyle(cornerRadius: 11))
                    .accessibilityLabel(Text("Reload"))
                    .help("Reload")
                    .disabled(!canRefresh || store.isLoading || store.isMutating)
                }
                VStack(alignment: .leading, spacing: 14) {
                    if store.isLoading { ProgressView().controlSize(.small) }
                    if let error = store.error {
                        Text(error).font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.dangerInk)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    if photos.isEmpty && !store.isLoading {
                        SkeinLinkEmptyState(symbol: "photo", title: "No photos", detail: "Open the photo library on your Android")
                            .frame(maxWidth: .infinity, minHeight: 150)
                    } else {
                        LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 9), count: 3), spacing: 9) {
                            ForEach(photos) { entry in
                                Button { onPreview(entry) } label: {
                                    FileBrowserThumbnailView(
                                        thumbnail: store.thumbnail(for: entry.entryId), symbol: "photo",
                                        symbolSize: 25, tint: .secondary, cornerRadius: 12
                                    )
                                    .frame(height: 102)
                                    .background(RoundedRectangle(cornerRadius: 12).fill(SkeinLinkPalette.surfaceFill))
                                }
                                .buttonStyle(RedesignButtonStyle(cornerRadius: 12))
                                .accessibilityLabel(entry.name)
                                .onAppear { onThumbnail(entry) }
                            }
                        }
                    }
                    Button(action: onBrowse) {
                        Text("Open photo library").font(.system(size: 12))
                            .frame(maxWidth: .infinity, minHeight: 41)
                            .skeinLinkRowSurface(cornerRadius: 11)
                    }
                    .buttonStyle(RedesignButtonStyle(cornerRadius: 11))
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.bottom, navigationInset)
        }
        .onAppear { store.browserClientOpened(browserClientID) }
        .onDisappear { store.browserClientClosed(browserClientID) }
    }
}

struct RedesignConnectionDot: View {
    let connected: Bool
    @ObservedObject var focus: FocusModeStore
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        ConnectionDotSurface(connected: connected, pulses: connected && !focus.isActive && !reduceMotion)
            .frame(width: 6, height: 6)
            .accessibilityHidden(true)
    }
}

private struct ConnectionDotSurface: NSViewRepresentable {
    let connected: Bool
    let pulses: Bool

    func makeNSView(context: Context) -> ConnectionDotView { ConnectionDotView() }

    func updateNSView(_ view: ConnectionDotView, context: Context) {
        view.configure(connected: connected, pulses: pulses)
    }

    static func dismantleNSView(_ view: ConnectionDotView, coordinator: ()) {
        view.stop()
    }
}

private final class ConnectionDotView: NSView {
    private let dot = CALayer()
    private var connected = false
    private var pulses = false
    private var windowObservers: [NSObjectProtocol] = []
    private static let pulseKey = "connectionPulse"

    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        wantsLayer = true
        layer?.masksToBounds = false
        dot.bounds = CGRect(x: 0, y: 0, width: 6, height: 6)
        dot.cornerRadius = 3
        dot.shadowOffset = .zero
        dot.shadowPath = CGPath(ellipseIn: dot.bounds, transform: nil)
        layer?.addSublayer(dot)
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    deinit { windowObservers.forEach(NotificationCenter.default.removeObserver) }

    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    override func layout() {
        super.layout()
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        dot.position = CGPoint(x: bounds.midX, y: bounds.midY)
        dot.contentsScale = window?.backingScaleFactor ?? 2
        CATransaction.commit()
    }

    func configure(connected: Bool, pulses: Bool) {
        self.connected = connected
        self.pulses = pulses
        updateAppearance()
        updatePulse()
    }

    override func viewDidChangeEffectiveAppearance() {
        super.viewDidChangeEffectiveAppearance()
        updateAppearance()
    }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        windowObservers.forEach(NotificationCenter.default.removeObserver)
        windowObservers.removeAll()
        if let window {
            for name in [NSWindow.didChangeOcclusionStateNotification,
                         NSWindow.didMiniaturizeNotification, NSWindow.didDeminiaturizeNotification] {
                windowObservers.append(NotificationCenter.default.addObserver(
                    forName: name, object: window, queue: .main
                ) { [weak self] _ in self?.updatePulse() })
            }
        }
        updateAppearance()
        updatePulse()
    }

    override func viewDidHide() { super.viewDidHide(); updatePulse() }
    override func viewDidUnhide() { super.viewDidUnhide(); updatePulse() }

    func stop() {
        dot.removeAllAnimations()
        windowObservers.forEach(NotificationCenter.default.removeObserver)
        windowObservers.removeAll()
    }

    private func updateAppearance() {
        effectiveAppearance.performAsCurrentDrawingAppearance {
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            dot.backgroundColor = NSColor(connected ? SkeinLinkPalette.brandInk : SkeinLinkPalette.onSurface.opacity(0.4)).cgColor
            dot.shadowColor = NSColor(SkeinLinkBrand.gradientStart).cgColor
            CATransaction.commit()
        }
    }

    private func updatePulse() {
        let visible = window.map { $0.isVisible && !$0.isMiniaturized && $0.occlusionState.contains(.visible) } ?? false
        let animated = pulses && visible && !isHiddenOrHasHiddenAncestor
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        dot.opacity = animated ? 0.8 : 1
        dot.shadowOpacity = animated ? 0.145098 : (connected ? 0.188235 : 0)
        dot.shadowRadius = animated ? 1.5 : 4.5
        CATransaction.commit()
        guard animated else { dot.removeAnimation(forKey: Self.pulseKey); return }
        guard dot.animation(forKey: Self.pulseKey) == nil else { return }

        let glow = (0...120).map { (1 - cos(Double($0) / 120 * 2 * .pi)) / 2 }
        let animations: [CAAnimation] = [
            ("opacity", glow.map { 0.8 + 0.2 * $0 }),
            ("shadowOpacity", glow.map { 0.145098 + (0.270588 - 0.145098) * $0 }),
            ("shadowRadius", glow.map { 1.5 + 3 * $0 })
        ].map { key, values in
            let animation = CAKeyframeAnimation(keyPath: key)
            animation.values = values
            animation.duration = 5
            animation.calculationMode = .linear
            return animation
        }
        let pulse = CAAnimationGroup()
        pulse.animations = animations
        pulse.duration = 5
        pulse.repeatCount = .infinity
        dot.add(pulse, forKey: Self.pulseKey)
    }
}

struct HomeTransferCard: View {
    let item: FileTransferItem
    let onPause: () -> Void
    let onResume: () -> Void
    let onCancel: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 13) {
            HStack(alignment: .top, spacing: 10) {
                Image(systemName: "doc").font(.system(size: 22)).frame(width: 22)
                VStack(alignment: .leading, spacing: 4) {
                    Text(item.fileName).font(.system(size: 12, weight: .semibold)).lineLimit(2).truncationMode(.middle)
                    HStack(spacing: 4) {
                        Text(LocalizedStringKey(item.state.rawValue.capitalized))
                        if item.state == .inProgress { Text("· \(Int(item.progress * 100))%") }
                    }.font(.system(size: 10)).foregroundStyle(.secondary)
                }.frame(maxWidth: .infinity, alignment: .leading)
                if item.state == .waiting || item.state == .inProgress || item.state == .queued || item.state == .paused {
                    Button(action: item.state == .paused ? onResume : onPause) {
                        Image(systemName: item.state == .paused ? "play" : "pause").frame(width: 30, height: 32)
                    }.buttonStyle(RedesignButtonStyle(cornerRadius: 8))
                        .accessibilityLabel(Text(item.state == .paused ? "Resume" : "Pause"))
                }
                Button(action: onCancel) {
                    Text("Cancel").font(.system(size: 11))
                        .padding(.horizontal, 9).frame(minHeight: 32)
                }.buttonStyle(RedesignButtonStyle(cornerRadius: 8))
            }
            HomeTaskProgress(waiting: item.state == .preparing || item.state == .waiting,
                             value: item.progress)
        }.padding(12).frame(maxWidth: .infinity, alignment: .leading).skeinLinkRowSurface(cornerRadius: 15)
    }
}

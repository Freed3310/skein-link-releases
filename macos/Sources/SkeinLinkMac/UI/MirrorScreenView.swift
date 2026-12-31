import AppKit
import SwiftUI

struct MirrorScreenView: View {
    @ObservedObject var session: ScreenMirrorSession
    let deviceName: String
    let onRemoteControlEnabledChanged: (Bool) -> Void
    let onRemoteControlGesture: (RemoteControlGesture) -> Void
    let onStartStreaming: () -> Void
    let onStopStreaming: () -> Void
    let onSendFiles: ([URL]) -> Void
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.locale) private var locale
    @State private var snapshotURL: URL?
    @State private var snapshotError: String?
    @State private var isFileDropTarget = false
    @State private var showsUnlockInput = false
    @State private var controlsHeight: CGFloat = 160

    var body: some View {
        GeometryReader { geometry in
            let scale: CGFloat = 1
            let portrait = previewAspectRatio < 1
            let availableWidth = max(0, geometry.size.width - (portrait ? 560 : 56))
            let availableHeight = max(0, geometry.size.height - (portrait ? 24 : controlsHeight + 90))
            let height = min(availableHeight, availableWidth / previewAspectRatio)
            ZStack {
                mirrorSurface(previewWidth: height * previewAspectRatio)
                    .frame(width: height * previewAspectRatio, height: height)
                    .position(x: geometry.size.width / 2,
                              y: portrait ? geometry.size.height / 2 : 62 + height / 2)
                toolbar(scale: scale, stacksVertically: false)
                    .padding(.horizontal, 28)
                    .padding(.vertical, 12)
                    .frame(maxHeight: .infinity, alignment: .top)
                playbackControls(scale: scale)
                    .frame(width: portrait ? 260 : nil)
                    .background {
                        GeometryReader { controls in
                            Color.clear.preference(key: MirrorPlaybackHeight.self, value: controls.size.height)
                        }
                    }
                    .padding(.trailing, portrait ? 12 : 0)
                    .padding(.bottom, 16)
                    .frame(maxWidth: .infinity, maxHeight: .infinity,
                           alignment: portrait ? .bottomTrailing : .bottom)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        .animation(reduceMotion ? nil : RedesignMotion.page, value: session.remoteControlEnabled)
        .animation(reduceMotion ? nil : RedesignMotion.page, value: session.state)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .onPreferenceChange(MirrorPlaybackHeight.self) { controlsHeight = $0 }
        .onChange(of: session.state) { _ in showsUnlockInput = false }
        .onChange(of: session.remoteControlEnabled) { enabled in
            if !enabled { showsUnlockInput = false }
        }
        .onChange(of: session.remoteControlError) { error in
            if error == "phone_already_unlocked" { showsUnlockInput = false }
        }
    }

    private func playbackControls(scale: CGFloat) -> some View {
        VStack(spacing: 12) {
            if session.remoteControlEnabled {
                androidNavigationBar(scale: scale)
                    .transition(.opacity.combined(with: .move(edge: .top)))
            }
            if session.state == .streaming {
                stopStreamingButton(scale: scale)
                    .transition(.opacity)
            } else {
                RedesignActionButton(title: "Start streaming", primary: true, action: onStartStreaming)
                    .frame(width: 200)
                    .transition(.opacity)
            }
            status(scale: scale)
        }
    }

    private func stopStreamingButton(scale: CGFloat) -> some View {
        Button(action: onStopStreaming) {
            HStack(spacing: 7 * scale) {
                Image(systemName: "stop.fill")
                    .font(.system(size: 11 * scale, weight: .semibold))
                Text("Stop streaming")
                    .font(.system(size: 12.5 * scale, weight: .semibold))
            }
            .padding(.horizontal, 16 * scale)
            .padding(.vertical, 8 * scale)
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 11))
        .foregroundStyle(SkeinLinkPalette.dangerInk)
        .skeinLinkRowSurface(cornerRadius: 11)
        .help("Stop screen streaming")
    }

    private func androidNavigationBar(scale: CGFloat) -> some View {
        HStack(spacing: 12 * scale) {
            mirrorButton(symbol: "chevron.left", help: "Android back", scale: scale) {
                onRemoteControlGesture(RemoteControlGesture(action: .globalBack))
            }
            mirrorButton(symbol: "circle", help: "Android home", scale: scale) {
                onRemoteControlGesture(RemoteControlGesture(action: .globalHome))
            }
            mirrorButton(symbol: "square.on.square", help: "Android recent apps", scale: scale) {
                onRemoteControlGesture(RemoteControlGesture(action: .globalRecents))
            }
        }
    }

    @ViewBuilder
    private func toolbar(scale: CGFloat, stacksVertically: Bool) -> some View {
        if stacksVertically {
            VStack(spacing: 8) {
                toolbarButtons(scale: scale)
            }
        } else {
            HStack(spacing: 10) {
                Spacer()
                toolbarButtons(scale: scale)
            }
        }
    }

    @ViewBuilder
    private func toolbarButtons(scale: CGFloat) -> some View {
        mirrorButton(
            symbol: "cursorarrow.rays",
            help: "Remote control",
            scale: scale,
            isActive: session.remoteControlEnabled,
            isEnabled: session.state == .streaming
        ) {
            onRemoteControlEnabledChanged(!session.remoteControlEnabled)
        }
        mirrorButton(symbol: "lock.open", help: "Enter Android PIN or password", scale: scale,
                     isEnabled: session.state == .streaming) {
            if !session.remoteControlEnabled { onRemoteControlEnabledChanged(true) }
            onRemoteControlGesture(RemoteControlGesture(action: .showUnlock))
            showsUnlockInput = true
        }
        .popover(isPresented: $showsUnlockInput, arrowEdge: .bottom) {
            AndroidUnlockInput(onSend: { secret in
                onRemoteControlGesture(RemoteControlGesture(action: .secureText, text: secret))
                showsUnlockInput = false
            }, onCancel: { showsUnlockInput = false })
        }
        mirrorButton(symbol: "rotate.right", help: "Rotate", scale: scale) {
            session.rotateClockwise()
        }
        mirrorButton(symbol: "photo", help: "Save screenshot", scale: scale) {
            do {
                let url = try session.saveSnapshot()
                snapshotURL = url
                snapshotError = nil
            } catch {
                snapshotURL = nil
                snapshotError = SkeinLinkUILocalization.string("Couldn't save the screenshot", locale: locale)
            }
        }
        mirrorButton(symbol: "arrow.up.left.and.arrow.down.right", help: "Full screen", scale: scale) {
            NSApp.keyWindow?.toggleFullScreen(nil)
        }
    }

    private func mirrorButton(
        symbol: String,
        help: LocalizedStringKey,
        scale: CGFloat,
        isActive: Bool = false,
        isEnabled: Bool = true,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 15 * scale, weight: .medium))
                .frame(width: 38 * scale, height: 38 * scale)
                .foregroundStyle(SkeinLinkPalette.onSurface)
                .skeinLinkRowSurface(cornerRadius: 10)
                .overlay {
                    RoundedRectangle(cornerRadius: 10, style: .continuous)
                        .fill(SkeinLinkPalette.onSurface.opacity(isActive ? 0.08 : 0))
                        .allowsHitTesting(false)
                }
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
        .disabled(!isEnabled)
        .accessibilityLabel(Text(help))
        .help(help)
    }

    private func mirrorSurface(previewWidth: CGFloat) -> some View {
        ZStack {
            RoundedRectangle(cornerRadius: 20, style: .continuous)
                .fill(SkeinLinkPalette.surfaceFill)
                .overlay {
                    RoundedRectangle(cornerRadius: 20, style: .continuous)
                        .stroke(SkeinLinkPalette.surfaceStroke, lineWidth: 1)
                }
            if session.state == .streaming {
                MirrorVideoView(
                    renderer: session.renderer,
                    rotationDegrees: session.displayRotationDegrees,
                    sourceSize: CGSize(width: session.width, height: session.height),
                    remoteControlEnabled: session.remoteControlEnabled,
                    onRemoteControlGesture: onRemoteControlGesture
                )
                    .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
                    .padding(6)
            } else {
                VStack(spacing: 12) {
                    Image(systemName: "display")
                        .font(.system(size: 30, weight: .light))
                    if previewWidth >= 160 {
                        Text(placeholderText)
                            .font(.system(size: 12))
                            .multilineTextAlignment(.center)
                            .padding(.horizontal, 16)
                    }
                }
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.55))
            }
        }
        .aspectRatio(previewAspectRatio, contentMode: .fit)
        .overlay {
            if isFileDropTarget {
                RoundedRectangle(cornerRadius: 20, style: .continuous)
                    .stroke(SkeinLinkPalette.brandInk, style: StrokeStyle(lineWidth: 3, dash: [8]))
                    .allowsHitTesting(false)
            }
        }
        .dropDestination(for: URL.self) { urls, _ in
            guard session.state == .streaming else { return false }
            let files = urls.filter(\.isFileURL)
            guard !files.isEmpty else { return false }
            onSendFiles(files)
            return true
        } isTargeted: { isFileDropTarget = $0 }
    }

    private func status(scale: CGFloat) -> some View {
        VStack(spacing: 6) {
            Text(titleText)
                .font(.system(size: 19 * scale, weight: .semibold))
            TimelineView(.periodic(from: .now, by: 1)) { context in
                Text(connectionText(at: context.date))
                    .font(.system(size: 11 * scale)).monospacedDigit()
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.62))
            }
            if let snapshotURL {
                Button {
                    NSWorkspace.shared.activateFileViewerSelecting([snapshotURL])
                } label: {
                    Text(
                        String(
                            format: SkeinLinkUILocalization.string("Saved to %@", locale: locale),
                            snapshotURL.lastPathComponent
                        )
                    )
                    .padding(.horizontal, 10)
                    .padding(.vertical, 8)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
                .font(.system(size: 11 * scale))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.65))
                .help("Show in Finder")
            } else if let snapshotError {
                Text(snapshotError)
                    .font(.system(size: 11 * scale))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.55))
            } else if let remoteControlErrorText {
                Text(remoteControlErrorText)
                    .font(.system(size: 11 * scale))
                    .foregroundStyle(SkeinLinkPalette.dangerInk)
            }
        }
        .multilineTextAlignment(.center)
                .padding(.horizontal, 12)
    }

    private var previewAspectRatio: CGFloat {
        guard session.width > 0, session.height > 0 else { return 9 / 16 }
        let rotated = session.displayRotationDegrees % 180 != 0
        let width = rotated ? session.height : session.width
        let height = rotated ? session.width : session.height
        return CGFloat(width) / CGFloat(height)
    }

    private var placeholderText: String {
        if case .failed = session.state { return SkeinLinkUILocalization.string("Screen streaming is unavailable", locale: locale) }
        return SkeinLinkUILocalization.string("Live preview appears here", locale: locale)
    }

    private var titleText: String {
        String(
            format: SkeinLinkUILocalization.string(session.state == .streaming ? "Streaming from %@" : "Waiting for %@", locale: locale),
            deviceName
        )
    }

    private func connectionText(at date: Date) -> String {
        guard session.state == .streaming, let startedAt = session.startedAt else {
            return SkeinLinkUILocalization.string("Start streaming here or on your Android", locale: locale)
        }
        let total = max(0, Int(date.timeIntervalSince(startedAt)))
        return String(
            format: SkeinLinkUILocalization.string("Connected · INTERNET · %@", locale: locale),
            String(format: "%02d:%02d:%02d", total / 3_600, total / 60 % 60, total % 60)
        )
    }

    private var remoteControlErrorText: String? {
        switch session.remoteControlError {
        case "accessibility_disabled":
            return SkeinLinkUILocalization.string("Enable Skein Link remote control in Android accessibility settings", locale: locale)
        case "mirror_inactive":
            return SkeinLinkUILocalization.string("Remote control is available only during screen streaming", locale: locale)
        case "device_disconnected":
            return SkeinLinkUILocalization.string("Remote control requires an active connection", locale: locale)
        case "no_input_focus":
            return SkeinLinkUILocalization.string("Select a text field on Android before typing", locale: locale)
        case "secure_input_unsupported":
            return SkeinLinkUILocalization.string("Android hides password fields from remote input", locale: locale)
        case "phone_already_unlocked":
            return SkeinLinkUILocalization.string("Android is already unlocked", locale: locale)
        case "unlock_input_invalid":
            return SkeinLinkUILocalization.string("Check your Android's PIN or password and try again", locale: locale)
        case "unlock_input_unavailable":
            return SkeinLinkUILocalization.string("Couldn't enter the password on this Android. Unlock it on Android.", locale: locale)
        case "unsupported_action":
            return SkeinLinkUILocalization.string("Update Skein Link on Android to use this command", locale: locale)
        case "text_input_unsupported":
            return SkeinLinkUILocalization.string("This Android field does not support remote text input", locale: locale)
        case "global_action_rejected":
            return SkeinLinkUILocalization.string("Android rejected the system navigation action", locale: locale)
        case .some:
            return SkeinLinkUILocalization.string("Android rejected the remote control gesture", locale: locale)
        case nil:
            return nil
        }
    }
}

private struct MirrorPlaybackHeight: PreferenceKey {
    static var defaultValue: CGFloat = 160
    static func reduce(value: inout CGFloat, nextValue: () -> CGFloat) { value = nextValue() }
}

enum MirrorCoordinateMapper {
    static let coordinateMaximum = 10_000

    static func sourceCoordinates(
        for displayedPoint: CGPoint,
        in size: CGSize,
        sourceSize: CGSize,
        rotationDegrees: Int
    ) -> (x: Int, y: Int)? {
        guard
            size.width > 0,
            size.height > 0,
            sourceSize.width > 0,
            sourceSize.height > 0
        else { return nil }
        let rotation = ((rotationDegrees % 360) + 360) % 360
        let rotatedSourceSize = rotation % 180 == 0
            ? sourceSize
            : CGSize(width: sourceSize.height, height: sourceSize.width)
        let aspectFillScale = max(
            size.width / rotatedSourceSize.width,
            size.height / rotatedSourceSize.height
        )
        let renderedSize = CGSize(
            width: rotatedSourceSize.width * aspectFillScale,
            height: rotatedSourceSize.height * aspectFillScale
        )
        let horizontalCrop = (renderedSize.width - size.width) / 2
        let verticalCrop = (renderedSize.height - size.height) / 2
        let displayedX = min(max((displayedPoint.x + horizontalCrop) / renderedSize.width, 0), 1)
        let displayedY = min(max((size.height - displayedPoint.y + verticalCrop) / renderedSize.height, 0), 1)
        let source: CGPoint
        switch rotation {
        case 90:
            source = CGPoint(x: displayedY, y: 1 - displayedX)
        case 180:
            source = CGPoint(x: 1 - displayedX, y: 1 - displayedY)
        case 270:
            source = CGPoint(x: 1 - displayedY, y: displayedX)
        default:
            source = CGPoint(x: displayedX, y: displayedY)
        }
        return (
            Int((source.x * CGFloat(coordinateMaximum)).rounded()),
            Int((source.y * CGFloat(coordinateMaximum)).rounded())
        )
    }
}

private let longPressDelay: TimeInterval = 0.45
private let longPressDurationMs = 600
private let pointerMoveTolerance: CGFloat = 6

private final class MirrorRenderView: NSView {
    let contentLayer = CALayer()
    var remoteControlEnabled = false {
        didSet { window?.invalidateCursorRects(for: self) }
    }
    var onRemoteControlGesture: ((RemoteControlGesture) -> Void)?
    var sourceSize = CGSize.zero
    var rotationDegrees = 0 {
        didSet { needsLayout = true }
    }
    private var pointerStart: (point: CGPoint, date: Date)?
    private var lastScrollDispatch = Date.distantPast
    private var longPressWorkItem: DispatchWorkItem?
    private var longPressFired = false

    override var acceptsFirstResponder: Bool { true }

    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        wantsLayer = true
        layer?.backgroundColor = NSColor.clear.cgColor
        layer?.addSublayer(contentLayer)
        contentLayer.contentsGravity = .resizeAspectFill
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    override func layout() {
        super.layout()
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        let normalizedRotation = ((rotationDegrees % 360) + 360) % 360
        let swapsAxes = normalizedRotation % 180 != 0
        contentLayer.bounds = CGRect(
            origin: .zero,
            size: swapsAxes
                ? CGSize(width: bounds.height, height: bounds.width)
                : bounds.size
        )
        contentLayer.position = CGPoint(x: bounds.midX, y: bounds.midY)
        contentLayer.setAffineTransform(
            CGAffineTransform(rotationAngle: CGFloat(normalizedRotation) * .pi / 180)
        )
        CATransaction.commit()
    }

    override func resetCursorRects() {
        addCursorRect(bounds, cursor: remoteControlEnabled ? .pointingHand : .arrow)
    }

    override func mouseDown(with event: NSEvent) {
        guard remoteControlEnabled else { return super.mouseDown(with: event) }
        window?.makeFirstResponder(self)
        let point = convert(event.locationInWindow, from: nil)
        pointerStart = (point, Date())
        longPressFired = false
        scheduleLongPress(at: point)
    }

    override func mouseDragged(with event: NSEvent) {
        guard remoteControlEnabled, let pointerStart else { return super.mouseDragged(with: event) }
        let point = convert(event.locationInWindow, from: nil)
        if hypot(point.x - pointerStart.point.x, point.y - pointerStart.point.y) >= pointerMoveTolerance {
            cancelLongPress()
        }
    }

    override func mouseUp(with event: NSEvent) {
        guard remoteControlEnabled, let pointerStart else { return super.mouseUp(with: event) }
        self.pointerStart = nil
        cancelLongPress()
        guard !longPressFired else {
            longPressFired = false
            return
        }
        let endPoint = convert(event.locationInWindow, from: nil)
        let distance = hypot(endPoint.x - pointerStart.point.x, endPoint.y - pointerStart.point.y)
        sendPointerGesture(
            from: pointerStart.point,
            to: endPoint,
            action: distance < pointerMoveTolerance ? .tap : .swipe,
            durationMs: Int(Date().timeIntervalSince(pointerStart.date) * 1_000)
        )
    }

    private func scheduleLongPress(at point: CGPoint) {
        longPressWorkItem?.cancel()
        let item = DispatchWorkItem { [weak self] in
            guard let self, self.pointerStart != nil, !self.longPressFired else { return }
            self.longPressFired = true
            self.sendPointerGesture(
                from: point,
                to: point,
                action: .tap,
                durationMs: longPressDurationMs
            )
        }
        longPressWorkItem = item
        DispatchQueue.main.asyncAfter(deadline: .now() + longPressDelay, execute: item)
    }

    private func cancelLongPress() {
        longPressWorkItem?.cancel()
        longPressWorkItem = nil
    }

    override func scrollWheel(with event: NSEvent) {
        guard remoteControlEnabled else { return super.scrollWheel(with: event) }
        let delta = event.scrollingDeltaY
        guard abs(delta) >= 0.1 else { return }
        let now = Date()
        guard now.timeIntervalSince(lastScrollDispatch) >= 0.08 else { return }
        lastScrollDispatch = now
        window?.makeFirstResponder(self)
        let travel = min(max(abs(delta) * 10, bounds.height * 0.14), bounds.height * 0.36)
        let start = CGPoint(x: bounds.midX, y: bounds.midY)
        let end = CGPoint(
            x: bounds.midX,
            y: bounds.midY + (delta > 0 ? -travel : travel)
        )
        sendPointerGesture(from: start, to: end, action: .swipe, durationMs: 160)
    }

    override func keyDown(with event: NSEvent) {
        guard remoteControlEnabled else { return super.keyDown(with: event) }
        let modifiers = event.modifierFlags.intersection(.deviceIndependentFlagsMask)
        if modifiers.contains(.command) {
            if handleCommandShortcut(event) { return }
            super.keyDown(with: event)
            return
        }
        if modifiers.contains(.control) { return super.keyDown(with: event) }
        switch event.keyCode {
        case 36, 76:
            if modifiers.contains(.shift) {
                onRemoteControlGesture?(RemoteControlGesture(action: .text, text: "\n"))
            } else {
                onRemoteControlGesture?(RemoteControlGesture(action: .enter))
            }
        case 51:
            onRemoteControlGesture?(RemoteControlGesture(action: .deleteBackward))
        case 117:
            onRemoteControlGesture?(RemoteControlGesture(action: .deleteForward))
        default:
            guard let characters = event.characters else { return super.keyDown(with: event) }
            let text = characters.filter { character in
                character.unicodeScalars.allSatisfy { !CharacterSet.controlCharacters.contains($0) }
            }
            guard !text.isEmpty else { return super.keyDown(with: event) }
            onRemoteControlGesture?(RemoteControlGesture(action: .text, text: text))
        }
    }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        guard remoteControlEnabled,
              event.modifierFlags.intersection(.deviceIndependentFlagsMask).contains(.command) else {
            return super.performKeyEquivalent(with: event)
        }
        return handleCommandShortcut(event) || super.performKeyEquivalent(with: event)
    }

    private func handleCommandShortcut(_ event: NSEvent) -> Bool {
        let action: RemoteControlGesture.Action?
        switch event.charactersIgnoringModifiers?.lowercased() {
        case "a": action = .selectAll
        case "c": action = .copy
        case "x": action = .cut
        case "v": action = .paste
        default: action = nil
        }
        guard let action else { return false }
        onRemoteControlGesture?(RemoteControlGesture(action: action))
        return true
    }

    private func sendPointerGesture(
        from startPoint: CGPoint,
        to endPoint: CGPoint,
        action: RemoteControlGesture.Action,
        durationMs: Int
    ) {
        guard
            let start = MirrorCoordinateMapper.sourceCoordinates(
                for: startPoint,
                in: bounds.size,
                sourceSize: sourceSize,
                rotationDegrees: rotationDegrees
            ),
            let end = MirrorCoordinateMapper.sourceCoordinates(
                for: endPoint,
                in: bounds.size,
                sourceSize: sourceSize,
                rotationDegrees: rotationDegrees
            )
        else { return }
        onRemoteControlGesture?(
            RemoteControlGesture(
                action: action,
                startX: start.x,
                startY: start.y,
                endX: action == .tap ? start.x : end.x,
                endY: action == .tap ? start.y : end.y,
                durationMs: min(max(durationMs, 0), 2_000)
            )
        )
    }
}

private struct MirrorVideoView: NSViewRepresentable {
    let renderer: H264FrameRenderer
    let rotationDegrees: Int
    let sourceSize: CGSize
    let remoteControlEnabled: Bool
    let onRemoteControlGesture: (RemoteControlGesture) -> Void

    func makeNSView(context: Context) -> MirrorRenderView {
        let view = MirrorRenderView(frame: .zero)
        view.rotationDegrees = rotationDegrees
        view.sourceSize = sourceSize
        view.remoteControlEnabled = remoteControlEnabled
        view.onRemoteControlGesture = onRemoteControlGesture
        renderer.attach(layer: view.contentLayer)
        return view
    }

    func updateNSView(_ nsView: MirrorRenderView, context: Context) {
        nsView.rotationDegrees = rotationDegrees
        nsView.sourceSize = sourceSize
        nsView.remoteControlEnabled = remoteControlEnabled
        nsView.onRemoteControlGesture = onRemoteControlGesture
        renderer.attach(layer: nsView.contentLayer)
    }

    static func dismantleNSView(_ nsView: MirrorRenderView, coordinator: Void) {
        nsView.onRemoteControlGesture = nil
        nsView.contentLayer.contents = nil
    }
}

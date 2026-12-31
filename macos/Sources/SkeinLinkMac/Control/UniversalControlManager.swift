import ApplicationServices
import AppKit
import Combine
import Foundation

enum UniversalControlPhoneSide: String, CaseIterable, Identifiable {
    case left
    case right

    var id: String { rawValue }
}

struct UniversalControlEdgeGate {
    private(set) var outwardDistance: CGFloat = 0
    let threshold: CGFloat
    let edgeTolerance: CGFloat

    init(threshold: CGFloat = 24, edgeTolerance: CGFloat = 1.5) {
        self.threshold = threshold
        self.edgeTolerance = edgeTolerance
    }

    mutating func observe(
        pointerX: CGFloat,
        frame: CGRect,
        deltaX: CGFloat,
        side: UniversalControlPhoneSide,
        isExternalEdge: Bool
    ) -> Bool {
        let atEdge: Bool
        let outward: Bool
        switch side {
        case .left:
            atEdge = pointerX <= frame.minX + edgeTolerance
            outward = deltaX < 0
        case .right:
            atEdge = pointerX >= frame.maxX - edgeTolerance
            outward = deltaX > 0
        }
        guard isExternalEdge, atEdge, outward else {
            outwardDistance = 0
            return false
        }
        outwardDistance += abs(deltaX)
        guard outwardDistance >= threshold else { return false }
        outwardDistance = 0
        return true
    }

    mutating func reset() {
        outwardDistance = 0
    }
}

struct UniversalControlExitShortcut: Equatable {
    enum ValidationError: String, Equatable {
        case needsModifier
        case conflictsWithUniversalControl
        case unsupportedKey
    }

    let keyCode: Int
    let control: Bool
    let option: Bool
    let shift: Bool
    let command: Bool

    static let defaultShortcut = UniversalControlExitShortcut(
        keyCode: 53,
        control: true,
        option: true,
        shift: false,
        command: true
    )

    static let keyNames: [Int: String] = [
        0: "A", 1: "S", 2: "D", 3: "F", 4: "H", 5: "G", 6: "Z", 7: "X", 8: "C", 9: "V",
        11: "B", 12: "Q", 13: "W", 14: "E", 15: "R", 16: "Y", 17: "T", 18: "1", 19: "2",
        20: "3", 21: "4", 22: "6", 23: "5", 24: "=", 25: "9", 26: "7", 27: "-", 28: "8",
        29: "0", 30: "]", 31: "O", 32: "U", 33: "[", 34: "I", 35: "P", 36: "↩", 37: "L",
        38: "J", 39: "'", 40: "K", 41: ";", 42: "\\", 43: ",", 44: "/", 45: "N", 46: "M",
        47: ".", 48: "Tab", 49: "Space", 50: "`", 51: "⌫", 53: "⎋", 76: "↩",
        96: "F5", 97: "F6", 98: "F7", 99: "F3", 100: "F8", 101: "F9", 103: "F11",
        105: "F13", 109: "F10", 111: "F12", 117: "⌦", 118: "F4", 120: "F2", 122: "F1",
        123: "←", 124: "→", 125: "↓", 126: "↑"
    ]

    var displayName: String {
        var result = ""
        if control { result += "⌃" }
        if option { result += "⌥" }
        if shift { result += "⇧" }
        if command { result += "⌘" }
        result += Self.keyNames[keyCode] ?? "?\(keyCode)"
        return result
    }

    var storageString: String {
        var mods: [String] = []
        if control { mods.append("ctrl") }
        if option { mods.append("opt") }
        if shift { mods.append("shift") }
        if command { mods.append("cmd") }
        return "\(mods.joined(separator: "+")):\(keyCode)"
    }

    static func parse(_ raw: String?) -> UniversalControlExitShortcut? {
        guard let raw = raw?.trimmingCharacters(in: .whitespacesAndNewlines), !raw.isEmpty else {
            return nil
        }
        let parts = raw.split(separator: ":", maxSplits: 1, omittingEmptySubsequences: false)
        guard parts.count == 2, let code = Int(parts[1]) else { return nil }
        let modTokens = parts[0].split(separator: "+").map { $0.lowercased() }
        let shortcut = UniversalControlExitShortcut(
            keyCode: code,
            control: modTokens.contains("ctrl") || modTokens.contains("control"),
            option: modTokens.contains("opt") || modTokens.contains("option") || modTokens.contains("alt"),
            shift: modTokens.contains("shift"),
            command: modTokens.contains("cmd") || modTokens.contains("command")
        )
        return shortcut.validate() == nil ? shortcut : nil
    }

    func validate() -> ValidationError? {
        guard Self.keyNames[keyCode] != nil else { return .unsupportedKey }
        guard control || option || command else { return .needsModifier }
        if command && !control && !option && !shift && [0, 7, 8, 9].contains(keyCode) {
            return .conflictsWithUniversalControl
        }
        if control && !option && !shift && !command && keyCode == 49 {
            return .conflictsWithUniversalControl
        }
        return nil
    }

    func matches(keyCode: Int, flags: CGEventFlags) -> Bool {
        self.keyCode == keyCode &&
            flags.contains(.maskControl) == control &&
            flags.contains(.maskAlternate) == option &&
            flags.contains(.maskShift) == shift &&
            flags.contains(.maskCommand) == command
    }
}

struct UniversalControlReturnGate {
    private(set) var returnDistance: CGFloat = 0
    private var lastPushDate: Date?
    private var armedAt: Date?
    private var movedAwayFromEdge = false

    let threshold: CGFloat
    let maxIdleGap: TimeInterval
    let awayFromEdgeDistance: Int
    let entryGrace: TimeInterval

    init(
        threshold: CGFloat = 48,
        maxIdleGap: TimeInterval = 0.35,
        awayFromEdgeDistance: Int = 800,
        entryGrace: TimeInterval = 0.8
    ) {
        self.threshold = threshold
        self.maxIdleGap = maxIdleGap
        self.awayFromEdgeDistance = awayFromEdgeDistance
        self.entryGrace = entryGrace
    }

    mutating func arm(now: Date = Date()) {
        returnDistance = 0
        lastPushDate = nil
        armedAt = now
        movedAwayFromEdge = false
    }

    mutating func reset() {
        returnDistance = 0
        lastPushDate = nil
        armedAt = nil
        movedAwayFromEdge = false
    }

    mutating func observe(
        remotePointerX: Int,
        deltaX: CGFloat,
        side: UniversalControlPhoneSide,
        anyButtonDown: Bool,
        now: Date = Date()
    ) -> Bool {
        if anyButtonDown {
            returnDistance = 0
            lastPushDate = nil
            return false
        }

        let isAway: Bool = switch side {
        case .right: remotePointerX >= awayFromEdgeDistance
        case .left: remotePointerX <= 10_000 - awayFromEdgeDistance
        }
        if isAway { movedAwayFromEdge = true }

        if !movedAwayFromEdge, let armedAt, now.timeIntervalSince(armedAt) < entryGrace {
            returnDistance = 0
            lastPushDate = nil
            return false
        }

        let atReturnEdge: Bool
        let pushingBack: Bool
        switch side {
        case .right:
            atReturnEdge = remotePointerX <= 0
            pushingBack = deltaX < 0
        case .left:
            atReturnEdge = remotePointerX >= 10_000
            pushingBack = deltaX > 0
        }

        guard atReturnEdge, pushingBack else {
            returnDistance = 0
            lastPushDate = nil
            return false
        }

        if let lastPushDate, now.timeIntervalSince(lastPushDate) > maxIdleGap {
            returnDistance = 0
        }
        lastPushDate = now
        returnDistance += abs(deltaX)

        guard returnDistance >= threshold else { return false }
        reset()
        return true
    }
}

@MainActor
private final class UniversalControlExitHud {
    private var panel: NSPanel?
    private var label: NSTextField?
    private var hideWorkItem: DispatchWorkItem?

    func show(message: String, on screenFrame: CGRect?) {
        hideWorkItem?.cancel()
        let panel = ensurePanel()
        guard let label else { return }
        label.stringValue = message
        label.sizeToFit()
        let width = max(220, label.frame.width + 36)
        let height: CGFloat = 38
        label.frame = NSRect(x: 18, y: (height - label.frame.height) / 2, width: label.frame.width, height: label.frame.height)

        let screen = NSScreen.screens.first(where: { frame in
            guard let screenFrame else { return false }
            return frame.frame.intersects(screenFrame)
        }) ?? NSScreen.main
        let visible = screen?.visibleFrame ?? CGRect(x: 0, y: 0, width: 1_280, height: 800)
        let x = visible.midX - width / 2
        let y = visible.minY + 42
        panel.setFrame(NSRect(x: x, y: y, width: width, height: height), display: true)
        panel.alphaValue = 1
        panel.orderFrontRegardless()

        let work = DispatchWorkItem { [weak self] in
            self?.hide()
        }
        hideWorkItem = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 3.8, execute: work)
    }

    func hide() {
        hideWorkItem?.cancel()
        hideWorkItem = nil
        panel?.orderOut(nil)
    }

    private func ensurePanel() -> NSPanel {
        if let panel { return panel }
        let p = NSPanel(
            contentRect: NSRect(x: 0, y: 0, width: 320, height: 38),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        p.isOpaque = false
        p.backgroundColor = .clear
        p.hasShadow = true
        p.ignoresMouseEvents = true
        p.level = .statusBar
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient]

        let fx = NSVisualEffectView(frame: NSRect(x: 0, y: 0, width: 320, height: 38))
        fx.material = .hudWindow
        fx.state = .active
        fx.blendingMode = .behindWindow
        fx.wantsLayer = true
        fx.layer?.cornerRadius = 19
        fx.layer?.masksToBounds = true
        fx.autoresizingMask = [.width, .height]

        let text = NSTextField(labelWithString: "")
        text.font = .systemFont(ofSize: 12.5, weight: .medium)
        text.textColor = .labelColor
        text.alignment = .center
        text.lineBreakMode = .byTruncatingTail
        fx.addSubview(text)

        p.contentView = fx
        self.panel = p
        self.label = text
        return p
    }
}

struct UniversalControlRemotePointer: Equatable {
    private(set) var x: Int
    private(set) var y: Int
    private var remainderX: CGFloat = 0
    private var remainderY: CGFloat = 0

    init(side: UniversalControlPhoneSide, y: Int) {
        x = side == .right ? 0 : 10_000
        self.y = Self.clamp(y)
    }

    mutating func move(deltaX: CGFloat, deltaY: CGFloat, sensitivity: CGFloat = 18) {
        let totalX = remainderX + deltaX * sensitivity
        let totalY = remainderY + deltaY * sensitivity
        let stepX = Int(totalX.rounded())
        let stepY = Int(totalY.rounded())
        remainderX = totalX - CGFloat(stepX)
        remainderY = totalY - CGFloat(stepY)

        let nextX = x + stepX
        let nextY = y + stepY
        x = Self.clamp(nextX)
        y = Self.clamp(nextY)
        if x != nextX { remainderX = 0 }
        if y != nextY { remainderY = 0 }
    }

    static func == (lhs: Self, rhs: Self) -> Bool {
        lhs.x == rhs.x && lhs.y == rhs.y
    }

    private static func clamp(_ value: Int) -> Int { min(max(value, 0), 10_000) }
}

struct UniversalControlSendQueue {
    private var pendingMove: Message?
    private var pendingCommands: [Message] = []

    var isEmpty: Bool { pendingMove == nil && pendingCommands.isEmpty }

    mutating func enqueue(_ message: Message) {
        if case let .remoteControl(_, action, _, _, _, _, _, _) = message {
            switch action {
            case RemoteControlGesture.Action.universalMove.rawValue:
                pendingMove = message
            case RemoteControlGesture.Action.universalExit.rawValue:
                pendingMove = nil
                pendingCommands.append(message)
            default:
                pendingCommands.append(message)
            }
        } else {
            pendingCommands.append(message)
        }
    }

    mutating func next() -> Message? {
        if let first = pendingCommands.first {
            if let move = pendingMove, Self.requiresLatestMoveFirst(first) {
                pendingMove = nil
                return move
            }
            return pendingCommands.removeFirst()
        }
        if let move = pendingMove {
            pendingMove = nil
            return move
        }
        return nil
    }

    mutating func clear() {
        pendingMove = nil
        pendingCommands.removeAll()
    }

    private static func requiresLatestMoveFirst(_ message: Message) -> Bool {
        guard case let .remoteControl(_, action, _, _, _, _, _, _) = message else { return false }
        return [
            RemoteControlGesture.Action.universalTap.rawValue,
            RemoteControlGesture.Action.universalLongPress.rawValue,
            RemoteControlGesture.Action.universalSwipe.rawValue,
            RemoteControlGesture.Action.universalScroll.rawValue,
        ].contains(action)
    }
}

@MainActor
final class UniversalControlManager: ObservableObject {
    static let dragMoveThreshold = 150
    @Published private(set) var isEnabled: Bool
    @Published private(set) var phoneSide: UniversalControlPhoneSide
    @Published private(set) var exitShortcut: UniversalControlExitShortcut
    @Published var isRecordingExitShortcut = false
    @Published private(set) var peerConnected = false
    @Published private(set) var isActivating = false
    @Published private(set) var isSessionActive = false
    @Published private(set) var accessibilityGranted = AXIsProcessTrusted()
    @Published private(set) var lastError: String?

    var onSend: ((RemoteControlGesture, String) -> Void)?

    private let defaults: UserDefaults
    private var eventTap: CFMachPort?
    private var runLoopSource: CFRunLoopSource?
    private var edgeGate = UniversalControlEdgeGate()
    private var returnGate = UniversalControlReturnGate()
    private let exitHud = UniversalControlExitHud()
    private var entryScreenFrame: CGRect?
    private var remotePointer = UniversalControlRemotePointer(side: .right, y: 5_000)
    private var pendingEnterRequestID: String?
    private var activationTimeout: DispatchWorkItem?
    private var heartbeatTimer: Timer?
    private var pointerDown: (point: UniversalControlRemotePointer, date: Date)?
    private var suppressClickUntil = Date.distantPast
    private var inputSourceSpaceKeyIsLocal = false
    private var activationCooldownUntil = Date.distantPast
    private var cursorHidden = false

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        isEnabled = defaults.bool(forKey: "universalControlEnabled")
        phoneSide = defaults.string(forKey: "universalControlPhoneSide")
            .flatMap(UniversalControlPhoneSide.init(rawValue:)) ?? .right
        exitShortcut = UniversalControlExitShortcut.parse(defaults.string(forKey: "universalControlExitShortcut"))
            ?? .defaultShortcut
        if isEnabled { installEventTap() }
    }

    deinit {
        heartbeatTimer?.invalidate()
        activationTimeout?.cancel()
        if cursorHidden { CGDisplayShowCursor(CGMainDisplayID()) }
    }

    func setEnabled(_ enabled: Bool) {
        guard enabled != isEnabled else { return }
        isEnabled = enabled
        defaults.set(enabled, forKey: "universalControlEnabled")
        lastError = nil
        if enabled {
            refreshAccessibilityPermission(prompt: true)
            installEventTap()
        } else {
            finishSession(sendExit: true)
            removeEventTap()
        }
    }

    func setPhoneSide(_ side: UniversalControlPhoneSide) {
        guard side != phoneSide else { return }
        phoneSide = side
        defaults.set(side.rawValue, forKey: "universalControlPhoneSide")
        edgeGate.reset()
        returnGate.reset()
        if isSessionActive || isActivating { finishSession(sendExit: true) }
    }

    @discardableResult
    func setExitShortcut(_ shortcut: UniversalControlExitShortcut) -> UniversalControlExitShortcut.ValidationError? {
        if let error = shortcut.validate() { return error }
        exitShortcut = shortcut
        defaults.set(shortcut.storageString, forKey: "universalControlExitShortcut")
        return nil
    }

    func resetExitShortcut() {
        exitShortcut = .defaultShortcut
        defaults.removeObject(forKey: "universalControlExitShortcut")
    }

    func peerConnectionChanged(_ connected: Bool) {
        peerConnected = connected
        if !connected { finishSession(sendExit: false) }
    }

    func refreshAccessibilityPermission(prompt: Bool = false) {
        let options = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: prompt] as CFDictionary
        accessibilityGranted = AXIsProcessTrustedWithOptions(options)
        if isEnabled, accessibilityGranted {
            if lastError == "mac_accessibility_required" { lastError = nil }
            installEventTap()
        } else if isEnabled {
            lastError = "mac_accessibility_required"
        }
    }

    @discardableResult
    func applyRemoteControlResult(requestID: String, accepted: Bool, error: String?) -> Bool {
        guard requestID == pendingEnterRequestID else { return false }
        pendingEnterRequestID = nil
        activationTimeout?.cancel()
        activationTimeout = nil
        guard accepted else {
            lastError = error ?? "universal_control_rejected"
            finishSession(sendExit: false)
            return true
        }
        isActivating = false
        isSessionActive = true
        lastError = nil
        edgeGate.reset()
        returnGate.arm(now: Date())
        let locale: Locale = switch AppLanguage(rawValue: defaults.string(forKey: "appLanguage") ?? "system") {
        case .russian: Locale(identifier: "ru")
        case .english: Locale(identifier: "en")
        case .system, .none: .autoupdatingCurrent
        }
        let hudMessage = String(
            format: SkeinLinkUILocalization.string("Controlling Android · Exit: %@ or screen edge", locale: locale),
            exitShortcut.displayName
        )
        exitHud.show(message: hudMessage, on: entryScreenFrame)
        startHeartbeat()
        return true
    }

    private func installEventTap() {
        guard eventTap == nil else { return }
        let events: [CGEventType] = [
            .mouseMoved, .leftMouseDown, .leftMouseUp, .leftMouseDragged,
            .rightMouseDown, .rightMouseUp, .rightMouseDragged, .scrollWheel,
            .keyDown, .keyUp, .flagsChanged,
        ]
        let mask = events.reduce(CGEventMask(0)) { $0 | (CGEventMask(1) << $1.rawValue) }
        let callback: CGEventTapCallBack = { _, type, event, userInfo in
            guard let userInfo else { return Unmanaged.passUnretained(event) }
            let manager = Unmanaged<UniversalControlManager>.fromOpaque(userInfo).takeUnretainedValue()
            return MainActor.assumeIsolated { manager.handle(type: type, event: event) }
        }
        guard let tap = CGEvent.tapCreate(
            tap: .cgSessionEventTap,
            place: .headInsertEventTap,
            options: .defaultTap,
            eventsOfInterest: mask,
            callback: callback,
            userInfo: Unmanaged.passUnretained(self).toOpaque()
        ) else {
            lastError = "mac_accessibility_required"
            accessibilityGranted = false
            return
        }
        let source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tap, 0)
        eventTap = tap
        runLoopSource = source
        CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)
        CGEvent.tapEnable(tap: tap, enable: true)
    }

    private func removeEventTap() {
        if let source = runLoopSource { CFRunLoopRemoveSource(CFRunLoopGetMain(), source, .commonModes) }
        if let tap = eventTap { CGEvent.tapEnable(tap: tap, enable: false) }
        runLoopSource = nil
        eventTap = nil
    }

    private func handle(type: CGEventType, event: CGEvent) -> Unmanaged<CGEvent>? {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            if let eventTap { CGEvent.tapEnable(tap: eventTap, enable: true) }
            return Unmanaged.passUnretained(event)
        }
        guard isEnabled, peerConnected, accessibilityGranted, !isRecordingExitShortcut else {
            return Unmanaged.passUnretained(event)
        }
        if !isSessionActive, !isActivating {
            observeEdge(type: type, event: event)
            return Unmanaged.passUnretained(event)
        }
        if shouldKeepKeyboardEventOnMac(type: type, event: event) {
            return Unmanaged.passUnretained(event)
        }
        handleRemoteInput(type: type, event: event)
        return nil
    }

    private func shouldKeepKeyboardEventOnMac(type: CGEventType, event: CGEvent) -> Bool {
        guard type == .keyDown || type == .keyUp || type == .flagsChanged else { return false }
        if type == .flagsChanged { return true }
        let keyCode = Int(event.getIntegerValueField(.keyboardEventKeycode))

        if keyCode == 63 { return true }

        if type == .keyDown, keyCode == 49, event.flags.contains(.maskControl) {
            inputSourceSpaceKeyIsLocal = true
            return true
        }
        if type == .keyUp, keyCode == 49, inputSourceSpaceKeyIsLocal {
            inputSourceSpaceKeyIsLocal = false
            return true
        }
        return false
    }

    private func observeEdge(type: CGEventType, event: CGEvent) {
        guard type == .mouseMoved, Date() >= activationCooldownUntil else { return }
        let point = NSEvent.mouseLocation
        guard let screen = NSScreen.screens.first(where: { $0.frame.insetBy(dx: -1, dy: -1).contains(point) }) else {
            edgeGate.reset()
            return
        }
        let deltaX = CGFloat(event.getDoubleValueField(.mouseEventDeltaX))
        guard edgeGate.observe(
            pointerX: point.x,
            frame: screen.frame,
            deltaX: deltaX,
            side: phoneSide,
            isExternalEdge: isExternalEdge(of: screen, atY: point.y)
        ) else { return }
        entryScreenFrame = screen.frame
        let fraction = (point.y - screen.frame.minY) / max(screen.frame.height, 1)
        let androidY = Int(((1 - fraction) * 10_000).rounded())
        beginActivation(y: androidY)
    }

    private func isExternalEdge(of screen: NSScreen, atY y: CGFloat) -> Bool {
        !NSScreen.screens.contains { other in
            guard other !== screen, other.frame.minY <= y, y <= other.frame.maxY else { return false }
            switch phoneSide {
            case .left: return abs(other.frame.maxX - screen.frame.minX) <= 2
            case .right: return abs(other.frame.minX - screen.frame.maxX) <= 2
            }
        }
    }

    private func beginActivation(y: Int) {
        remotePointer = UniversalControlRemotePointer(side: phoneSide, y: y)
        isActivating = true
        hideCursor()
        let requestID = UUID().uuidString
        pendingEnterRequestID = requestID
        onSend?(
            RemoteControlGesture(
                action: .universalEnter,
                startX: remotePointer.x,
                startY: remotePointer.y
            ),
            requestID
        )
        let timeout = DispatchWorkItem { [weak self] in
            guard let self, self.pendingEnterRequestID == requestID else { return }
            self.pendingEnterRequestID = nil
            self.lastError = "universal_control_timeout"
            self.finishSession(sendExit: false)
        }
        activationTimeout = timeout
        DispatchQueue.main.asyncAfter(deadline: .now() + 3, execute: timeout)
    }

    private func handleRemoteInput(type: CGEventType, event: CGEvent) {
        if type == .keyDown, isExitShortcut(event) {
            finishSession(sendExit: true)
            return
        }
        guard isSessionActive else { return }
        switch type {
        case .mouseMoved, .leftMouseDragged, .rightMouseDragged:
            let dx = CGFloat(event.getDoubleValueField(.mouseEventDeltaX))
            let dy = CGFloat(event.getDoubleValueField(.mouseEventDeltaY))
            guard dx != 0 || dy != 0 else { return }
            let anyButtonDown = type == .leftMouseDragged || type == .rightMouseDragged || pointerDown != nil
            if returnGate.observe(
                remotePointerX: remotePointer.x,
                deltaX: dx,
                side: phoneSide,
                anyButtonDown: anyButtonDown,
                now: Date()
            ) {
                finishSession(sendExit: true, returnToEdge: true)
                return
            }
            let previous = remotePointer
            remotePointer.move(deltaX: dx, deltaY: dy)
            if remotePointer != previous {
                send(.universalMove, x: remotePointer.x, y: remotePointer.y, acknowledged: false)
            }
        case .leftMouseDown:
            guard Date() >= suppressClickUntil else { return }
            pointerDown = (remotePointer, Date())
        case .leftMouseUp:
            guard Date() >= suppressClickUntil else {
                pointerDown = nil
                return
            }
            if let down = pointerDown {
                let moved = abs(remotePointer.x - down.point.x) >= Self.dragMoveThreshold ||
                    abs(remotePointer.y - down.point.y) >= Self.dragMoveThreshold
                let duration = Int(Date().timeIntervalSince(down.date) * 1_000)
                if moved {
                    onSend?(
                        RemoteControlGesture(
                            action: .universalSwipe,
                            startX: down.point.x,
                            startY: down.point.y,
                            endX: remotePointer.x,
                            endY: remotePointer.y,
                            durationMs: max(duration, 80)
                        ),
                        ""
                    )
                } else {
                    send(.universalTap, acknowledged: false)
                }
            }
            pointerDown = nil
        case .rightMouseUp:
            send(.universalLongPress, acknowledged: false)
        case .scrollWheel:
            let vertical = event.getDoubleValueField(.scrollWheelEventPointDeltaAxis1)
            let horizontal = event.getDoubleValueField(.scrollWheelEventPointDeltaAxis2)
            pointerDown = nil
            suppressClickUntil = Date().addingTimeInterval(0.5)
            onSend?(
                RemoteControlGesture(
                    action: .universalScroll,
                    endX: Int((horizontal * 90).rounded()),
                    endY: Int((vertical * 90).rounded())
                ),
                ""
            )
        case .keyDown:
            sendKeyboardEvent(event)
        default:
            break
        }
    }

    private func sendKeyboardEvent(_ event: CGEvent) {
        let modifiers = NSEvent.ModifierFlags(rawValue: UInt(event.flags.rawValue))
        let keyCode = Int(event.getIntegerValueField(.keyboardEventKeycode))
        if modifiers.contains(.command) {
            let action: RemoteControlGesture.Action? = switch keyCode {
            case 0: .universalSelectAll
            case 8: .universalCopy
            case 7: .universalCut
            case 9: .universalPaste
            default: nil
            }
            if let action { send(action, acknowledged: false) }
            return
        }
        switch keyCode {
        case 51: send(.universalDeleteBackward, acknowledged: false)
        case 117: send(.universalDeleteForward, acknowledged: false)
        case 36, 76: send(.universalEnterKey, acknowledged: false)
        case 53: send(.universalBack, acknowledged: false)
        default:
            guard !modifiers.contains(.control), let text = NSEvent(cgEvent: event)?.characters, !text.isEmpty else {
                return
            }
            onSend?(RemoteControlGesture(action: .universalText, text: text), "")
        }
    }

    private func isExitShortcut(_ event: CGEvent) -> Bool {
        let keyCode = Int(event.getIntegerValueField(.keyboardEventKeycode))
        return exitShortcut.matches(keyCode: keyCode, flags: event.flags)
    }

    private func send(
        _ action: RemoteControlGesture.Action,
        x: Int = 0,
        y: Int = 0,
        acknowledged: Bool
    ) {
        onSend?(
            RemoteControlGesture(action: action, startX: x, startY: y),
            acknowledged ? UUID().uuidString : ""
        )
    }

    private func startHeartbeat() {
        heartbeatTimer?.invalidate()
        heartbeatTimer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.send(.universalHeartbeat, acknowledged: false) }
        }
    }

    private func finishSession(sendExit: Bool, returnToEdge: Bool = false) {
        if sendExit, isSessionActive || isActivating { send(.universalExit, acknowledged: false) }
        exitHud.hide()
        heartbeatTimer?.invalidate()
        heartbeatTimer = nil
        activationTimeout?.cancel()
        activationTimeout = nil
        pendingEnterRequestID = nil
        pointerDown = nil
        suppressClickUntil = .distantPast
        inputSourceSpaceKeyIsLocal = false
        isActivating = false
        isSessionActive = false
        edgeGate.reset()
        returnGate.reset()
        activationCooldownUntil = Date().addingTimeInterval(1)
        if returnToEdge, let frame = entryScreenFrame {
            let mainHeight = CGDisplayBounds(CGMainDisplayID()).height
            let appKitY = frame.maxY - (CGFloat(remotePointer.y) / 10_000.0) * frame.height
            let cgY = mainHeight - appKitY
            let cgX = phoneSide == .right ? frame.maxX - 6 : frame.minX + 6
            CGWarpMouseCursorPosition(CGPoint(x: cgX, y: cgY))
            CGAssociateMouseAndMouseCursorPosition(1)
        }
        showCursor()
    }

    private func hideCursor() {
        guard !cursorHidden else { return }
        CGDisplayHideCursor(CGMainDisplayID())
        cursorHidden = true
    }

    private func showCursor() {
        guard cursorHidden else { return }
        CGDisplayShowCursor(CGMainDisplayID())
        cursorHidden = false
    }
}

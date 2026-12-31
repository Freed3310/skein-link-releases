import ApplicationServices
import AppKit
import Carbon.HIToolbox
import CoreGraphics
import Foundation
import IOKit

struct MacRemoteControlResult: Equatable {
    let accepted: Bool
    let error: String?

    static let accepted = MacRemoteControlResult(accepted: true, error: nil)
    static let systemEventFailure = MacRemoteControlResult(accepted: false, error: "system_event_failed")
}

struct MacRemoteCommandReplayGuard {
    private struct Entry {
        let result: MacRemoteControlResult
        let receivedAt: Date
    }

    private var entries: [String: Entry] = [:]
    private let ttl: TimeInterval
    private let limit: Int

    init(ttl: TimeInterval = 300, limit: Int = 256) {
        self.ttl = ttl
        self.limit = limit
    }

    mutating func cachedResult(for requestID: String, now: Date = Date()) -> MacRemoteControlResult? {
        guard !requestID.isEmpty else { return nil }
        removeExpired(now: now)
        return entries[requestID]?.result
    }

    mutating func record(
        _ result: MacRemoteControlResult,
        for requestID: String,
        now: Date = Date()
    ) {
        guard !requestID.isEmpty else { return }
        removeExpired(now: now)
        if entries.count >= limit,
           let oldest = entries.min(by: { $0.value.receivedAt < $1.value.receivedAt })?.key {
            entries.removeValue(forKey: oldest)
        }
        entries[requestID] = Entry(result: result, receivedAt: now)
    }

    private mutating func removeExpired(now: Date) {
        entries = entries.filter { now.timeIntervalSince($0.value.receivedAt) <= ttl }
    }
}

enum MacRemoteCommandTarget: Equatable {
    case lock
    case unlock
    case input

    init(action: String) {
        switch action {
        case "mac_lock": self = .lock
        case "mac_unlock": self = .unlock
        default: self = .input
        }
    }
}

@MainActor
final class MacRemoteControlDispatcher {
    private var leftButtonDown = false
    private let postSystemKey: @MainActor (Int32) -> Bool
    private let accessibilityTrusted: @MainActor (Bool) -> Bool

    private static let arrowShortcut: CGEventFlags = [.maskControl, .maskSecondaryFn]

    private static let eventSource = CGEventSource(stateID: .privateState)

    init(
        postSystemKey: @escaping @MainActor (Int32) -> Bool = MacRemoteControlDispatcher.postSystemKeyEvent,
        accessibilityTrusted: @escaping @MainActor (Bool) -> Bool = MacRemoteControlDispatcher.isAccessibilityTrusted
    ) {
        self.postSystemKey = postSystemKey
        self.accessibilityTrusted = accessibilityTrusted
    }

    func dispatch(
        action: String,
        modifierMask: Int,
        deltaX: Int,
        deltaY: Int,
        text: String
    ) -> MacRemoteControlResult {
        if action == "mac_probe" {
            return accessibilityTrusted(true)
                ? .accepted
                : MacRemoteControlResult(accepted: false, error: "accessibility_required")
        }
        guard action.hasPrefix("mac_") else {
            return MacRemoteControlResult(accepted: false, error: "unsupported_direction")
        }
        guard accessibilityTrusted(false) else {
            return MacRemoteControlResult(accepted: false, error: "accessibility_required")
        }

        switch action {
        case "mac_pointer_move":
            movePointer(deltaX: deltaX, deltaY: deltaY)
        case "mac_pointer_down":
            leftButtonDown = true
            postMouse(type: .leftMouseDown, button: .left)
        case "mac_pointer_up":
            postMouse(type: .leftMouseUp, button: .left)
            leftButtonDown = false
        case "mac_right_down":
            postMouse(type: .rightMouseDown, button: .right)
        case "mac_right_up":
            postMouse(type: .rightMouseUp, button: .right)
        case "mac_left_click":
            click(button: .left, count: 1)
        case "mac_double_click":
            click(button: .left, count: 2)
        case "mac_right_click":
            click(button: .right, count: 1)
        case "mac_scroll":
            scroll(deltaX: deltaX, deltaY: deltaY)
        case "mac_text":
            postText(text)
        case "mac_key":
            guard let keyCode = keyCode(for: text) else {
                return MacRemoteControlResult(accepted: false, error: "unsupported_key")
            }
            postKey(keyCode, flags: flags(for: modifierMask))
        case "mac_mission_control":
            postKey(126, flags: Self.arrowShortcut) // Fn + Control + Up
        case "mac_app_expose":
            postKey(125, flags: Self.arrowShortcut) // Fn + Control + Down
        case "mac_space_left":
            postKey(123, flags: Self.arrowShortcut) // Fn + Control + Left
        case "mac_space_right":
            postKey(124, flags: Self.arrowShortcut) // Fn + Control + Right
        case "mac_show_desktop":
            postKey(103, flags: .maskSecondaryFn) // Fn + F11
        case "mac_globe":
            guard Self.selectNextInputSource() else {
                return MacRemoteControlResult(accepted: false, error: "no_other_input_source")
            }
        case "mac_zoom_in":
            postKey(24, flags: .maskCommand) // Command + =
        case "mac_zoom_out":
            postKey(27, flags: .maskCommand) // Command + -
        case "mac_brightness_down":
            guard postSystemKey(NX_KEYTYPE_BRIGHTNESS_DOWN) else { return .systemEventFailure }
        case "mac_brightness_up":
            guard postSystemKey(NX_KEYTYPE_BRIGHTNESS_UP) else { return .systemEventFailure }
        case "mac_volume_down":
            guard postSystemKey(NX_KEYTYPE_SOUND_DOWN) else { return .systemEventFailure }
        case "mac_volume_up":
            guard postSystemKey(NX_KEYTYPE_SOUND_UP) else { return .systemEventFailure }
        case "mac_media_previous":
            guard postSystemKey(NX_KEYTYPE_PREVIOUS) else { return .systemEventFailure }
        case "mac_media_play_pause":
            guard postSystemKey(NX_KEYTYPE_PLAY) else { return .systemEventFailure }
        case "mac_media_next":
            guard postSystemKey(NX_KEYTYPE_NEXT) else { return .systemEventFailure }
        case "mac_presentation_previous":
            postKey(123, flags: [])
        case "mac_presentation_next":
            postKey(124, flags: [])
        default:
            return MacRemoteControlResult(accepted: false, error: "unsupported_action")
        }
        return .accepted
    }

    private static func postSystemKeyEvent(_ key: Int32) -> Bool {
        let keyCode = Int(key) << 16
        let keyDownFlags = NSEvent.ModifierFlags(rawValue: 0xA00)
        let keyUpFlags = NSEvent.ModifierFlags(rawValue: 0xB00)
        guard
            let down = NSEvent.otherEvent(
                with: .systemDefined,
                location: .zero,
                modifierFlags: keyDownFlags,
                timestamp: 0,
                windowNumber: 0,
                context: nil,
                subtype: 8,
                data1: keyCode | (0xA << 8),
                data2: -1
            )?.cgEvent,
            let up = NSEvent.otherEvent(
                with: .systemDefined,
                location: .zero,
                modifierFlags: keyUpFlags,
                timestamp: 0,
                windowNumber: 0,
                context: nil,
                subtype: 8,
                data1: keyCode | (0xB << 8),
                data2: -1
            )?.cgEvent
        else { return false }
        down.post(tap: .cghidEventTap)
        up.post(tap: .cghidEventTap)
        return true
    }

    static func selectNextInputSource() -> Bool {
        let filter = [kTISPropertyInputSourceCategory as String: kTISCategoryKeyboardInputSource as String]
        guard let sources = TISCreateInputSourceList(filter as CFDictionary, false)?
            .takeRetainedValue() as? [TISInputSource]
        else { return false }

        let selectable = sources.filter { source in
            Self.boolProperty(source, kTISPropertyInputSourceIsEnabled) &&
                Self.boolProperty(source, kTISPropertyInputSourceIsSelectCapable)
        }
        guard selectable.count > 1 else { return false }

        let current = TISCopyCurrentKeyboardInputSource()?.takeRetainedValue()
        let currentID = current.flatMap { Self.stringProperty($0, kTISPropertyInputSourceID) }
        let index = selectable.firstIndex { Self.stringProperty($0, kTISPropertyInputSourceID) == currentID } ?? -1
        let next = selectable[(index + 1) % selectable.count]
        return TISSelectInputSource(next) == noErr
    }

    private static func boolProperty(_ source: TISInputSource, _ key: CFString) -> Bool {
        guard let raw = TISGetInputSourceProperty(source, key) else { return false }
        return unsafeBitCast(raw, to: CFBoolean.self) == kCFBooleanTrue
    }

    private static func stringProperty(_ source: TISInputSource, _ key: CFString) -> String? {
        guard let raw = TISGetInputSourceProperty(source, key) else { return nil }
        return unsafeBitCast(raw, to: CFString.self) as String
    }

    static func isAccessibilityTrusted(prompt: Bool = false) -> Bool {
        let options = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: prompt] as CFDictionary
        return AXIsProcessTrustedWithOptions(options)
    }

    private func currentPointerLocation() -> CGPoint {
        CGEvent(source: nil)?.location ?? .zero
    }

    private func movePointer(deltaX: Int, deltaY: Int) {
        let current = currentPointerLocation()
        let bounds = activeDisplayBounds()
        let next = CGPoint(
            x: min(max(current.x + CGFloat(deltaX), bounds.minX), bounds.maxX - 1),
            y: min(max(current.y + CGFloat(deltaY), bounds.minY), bounds.maxY - 1)
        )
        postMouse(
            type: leftButtonDown ? .leftMouseDragged : .mouseMoved,
            button: .left,
            location: next
        )
    }

    private func activeDisplayBounds() -> CGRect {
        var count: UInt32 = 0
        guard CGGetActiveDisplayList(0, nil, &count) == .success, count > 0 else {
            return CGDisplayBounds(CGMainDisplayID())
        }
        var displays = [CGDirectDisplayID](repeating: 0, count: Int(count))
        guard CGGetActiveDisplayList(count, &displays, &count) == .success else {
            return CGDisplayBounds(CGMainDisplayID())
        }
        return displays.prefix(Int(count)).reduce(CGRect.null) { $0.union(CGDisplayBounds($1)) }
    }

    private func postMouse(
        type: CGEventType,
        button: CGMouseButton,
        location: CGPoint? = nil,
        clickCount: Int64 = 1
    ) {
        guard let event = CGEvent(
            mouseEventSource: Self.eventSource,
            mouseType: type,
            mouseCursorPosition: location ?? currentPointerLocation(),
            mouseButton: button
        ) else { return }
        event.setIntegerValueField(.mouseEventClickState, value: clickCount)
        event.post(tap: .cghidEventTap)
    }

    private func click(button: CGMouseButton, count: Int64) {
        let down: CGEventType = button == .right ? .rightMouseDown : .leftMouseDown
        let up: CGEventType = button == .right ? .rightMouseUp : .leftMouseUp
        postMouse(type: down, button: button, clickCount: count)
        postMouse(type: up, button: button, clickCount: count)
    }

    private func scroll(deltaX: Int, deltaY: Int) {
        CGEvent(
            scrollWheelEvent2Source: Self.eventSource,
            units: .pixel,
            wheelCount: 2,
            wheel1: Int32(clamping: -deltaY),
            wheel2: Int32(clamping: -deltaX),
            wheel3: 0
        )?.post(tap: .cghidEventTap)
    }

    private func postText(_ text: String) {
        guard !text.isEmpty,
              let down = CGEvent(keyboardEventSource: Self.eventSource, virtualKey: 0, keyDown: true),
              let up = CGEvent(keyboardEventSource: Self.eventSource, virtualKey: 0, keyDown: false)
        else { return }
        down.flags = []
        up.flags = []
        let characters = Array(text.utf16)
        down.keyboardSetUnicodeString(stringLength: characters.count, unicodeString: characters)
        up.keyboardSetUnicodeString(stringLength: characters.count, unicodeString: characters)
        down.post(tap: .cghidEventTap)
        up.post(tap: .cghidEventTap)
    }

    private static let modifierKeyCodes: [(CGEventFlags, CGKeyCode)] = [
        (.maskCommand, 55),
        (.maskShift, 56),
        (.maskAlternate, 58),
        (.maskControl, 59),
    ]

    private func postKey(_ keyCode: CGKeyCode, flags: CGEventFlags) {
        let modifiers = Self.modifierKeyCodes.filter { flags.contains($0.0) }
        var accumulated: CGEventFlags = flags.contains(.maskSecondaryFn) ? [.maskSecondaryFn] : []

        for (flag, code) in modifiers {
            accumulated.insert(flag)
            postRawKey(code, keyDown: true, flags: accumulated)
        }
        postRawKey(keyCode, keyDown: true, flags: flags)
        postRawKey(keyCode, keyDown: false, flags: flags)
        for (flag, code) in modifiers.reversed() {
            accumulated.remove(flag)
            postRawKey(code, keyDown: false, flags: accumulated)
        }
    }

    private func postRawKey(_ keyCode: CGKeyCode, keyDown: Bool, flags: CGEventFlags) {
        guard let event = CGEvent(keyboardEventSource: Self.eventSource, virtualKey: keyCode, keyDown: keyDown)
        else { return }
        event.flags = flags
        event.post(tap: .cghidEventTap)
    }

    private func flags(for mask: Int) -> CGEventFlags {
        var result: CGEventFlags = []
        if mask & 1 != 0 { result.insert(.maskCommand) }
        if mask & 2 != 0 { result.insert(.maskAlternate) }
        if mask & 4 != 0 { result.insert(.maskControl) }
        if mask & 8 != 0 { result.insert(.maskShift) }
        if mask & 16 != 0 { result.insert(.maskSecondaryFn) }
        return result
    }

    private func keyCode(for key: String) -> CGKeyCode? {
        let codes: [String: CGKeyCode] = [
            "a": 0, "s": 1, "d": 2, "f": 3, "h": 4, "g": 5, "z": 6, "x": 7,
            "c": 8, "v": 9, "b": 11, "q": 12, "w": 13, "e": 14, "r": 15,
            "y": 16, "t": 17, "=": 24, "-": 27, "o": 31, "u": 32, "i": 34,
            "p": 35, "enter": 36, "l": 37, "j": 38, "k": 40, "tab": 48,
            "space": 49, "delete": 51, "escape": 53, "left": 123, "right": 124,
            "down": 125, "up": 126
        ]
        return codes[key.lowercased()]
    }
}

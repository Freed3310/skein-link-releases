import AppKit
import SwiftUI

enum AppTheme: String, CaseIterable, Identifiable {
    case system
    case light
    case dark

    var id: String { rawValue }

    var title: String {
        switch self {
        case .system: "System"
        case .light: "Light"
        case .dark: "Dark"
        }
    }

    var appearance: NSAppearance? {
        switch self {
        case .system: nil
        case .light: NSAppearance(named: .aqua)
        case .dark: NSAppearance(named: .darkAqua)
        }
    }
}

@MainActor
final class AppThemeStore: ObservableObject {
    @Published var selection: AppTheme {
        didSet {
            UserDefaults.standard.set(selection.rawValue, forKey: Self.key)
            apply()
        }
    }

    private static let key = "appTheme"

    init() {
        selection = UserDefaults.standard.string(forKey: Self.key)
            .flatMap(AppTheme.init(rawValue:)) ?? .system
    }

    var applyToExtras: ((NSAppearance?) -> Void)?

    static func shouldApplyTheme(to window: NSWindow) -> Bool {
        !window.className.contains("StatusBar")
    }

    func apply() {
        NSApp.appearance = nil
        for window in NSApp.windows where Self.shouldApplyTheme(to: window) {
            window.appearance = selection.appearance
        }
        applyToExtras?(selection.appearance)
    }
}

enum SkeinLinkPalette {
    static func dynamic(light: NSColor, dark: NSColor) -> Color {
        Color(nsColor: dynamicNS(light: light, dark: dark))
    }

    static func dynamicNS(light: NSColor, dark: NSColor) -> NSColor {
        NSColor(name: nil) { appearance in
            appearance.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua ? dark : light
        }
    }

    static let windowFrame = dynamicNS(light: rgb(0xF7, 0xF8, 0xFB), dark: rgb(33, 20, 41))

    private static func rgb(_ red: Int, _ green: Int, _ blue: Int, _ alpha: CGFloat = 1) -> NSColor {
        NSColor(
            srgbRed: CGFloat(red) / 255,
            green: CGFloat(green) / 255,
            blue: CGFloat(blue) / 255,
            alpha: alpha
        )
    }


    static let backdropTop = dynamic(light: rgb(0xF7, 0xF8, 0xFB), dark: rgb(33, 20, 41))
    static let backdropMiddle = dynamic(light: rgb(0xEE, 0xF2, 0xF7), dark: rgb(13, 43, 59))
    static let backdropBottom = dynamic(light: rgb(0xE8, 0xED, 0xF5), dark: rgb(15, 20, 51))

    static let backdropGlowStart = dynamic(
        light: rgb(45, 212, 191, 0.16),
        dark: rgb(0x5E, 0xEA, 0xD4, 0.18)
    )

    static let backdropGlowEnd = dynamic(
        light: rgb(129, 140, 248, 0.14),
        dark: rgb(0x81, 0x8C, 0xF8, 0.24)
    )


    static let glassBorder = dynamic(
        light: rgb(15, 23, 42, 0.138),
        dark: rgb(255, 255, 255, 0.25)
    )

    static let surfaceFill = dynamic(
        light: rgb(15, 23, 42, 0.033),
        dark: rgb(255, 255, 255, 0.07)
    )

    static let surfaceStroke = dynamic(
        light: rgb(15, 23, 42, 0.05),
        dark: rgb(255, 255, 255, 0.12)
    )

    static let onSurface = dynamic(light: rgb(15, 23, 42), dark: rgb(255, 255, 255))

    static let primaryActionFill = onSurface
    static let primaryActionLabel = dynamic(light: rgb(255, 255, 255), dark: rgb(20, 23, 38))

    static let selectionInk = dynamic(
        light: rgb(0x4A, 0x78, 0xC8),
        dark: rgb(0x5E, 0xEA, 0xD4)
    )

    static let dangerInk = dynamic(
        light: rgb(0xC6, 0x28, 0x28),
        dark: rgb(255, 158, 166)
    )

    static let brandInk = dynamic(
        light: rgb(0x25, 0x63, 0xEB),
        dark: rgb(0x5E, 0xEA, 0xD4)
    )
}

import AppKit
import XCTest
@testable import SkeinLinkMac

@MainActor
final class AppThemeStoreTests: XCTestCase {
    func testThemeAppliesToRegularWindowWithoutOverridingNSAppOrStatusBarWindow() {
        let key = "appTheme"
        let previousValue = UserDefaults.standard.object(forKey: key)
        let previousAppAppearance = NSApp.appearance
        let statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        let regularWindow = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 200, height: 120),
            styleMask: [.titled],
            backing: .buffered,
            defer: false
        )
        regularWindow.isReleasedWhenClosed = false

        defer {
            regularWindow.close()
            NSStatusBar.system.removeStatusItem(statusItem)
            if let previousValue {
                UserDefaults.standard.set(previousValue, forKey: key)
            } else {
                UserDefaults.standard.removeObject(forKey: key)
            }
            NSApp.appearance = previousAppAppearance
        }

        XCTAssertTrue(AppThemeStore.shouldApplyTheme(to: regularWindow))

        let store = AppThemeStore()
        for theme in [AppTheme.light, .dark, .system] {
            store.selection = theme
            XCTAssertNil(NSApp.appearance, "NSApp.appearance must stay nil for \(theme)")
            XCTAssertEqual(regularWindow.appearance?.name, theme.appearance?.name)
            if let statusWindow = statusItem.button?.window {
                XCTAssertFalse(AppThemeStore.shouldApplyTheme(to: statusWindow))
                XCTAssertNil(statusWindow.appearance)
            }
        }
    }
}

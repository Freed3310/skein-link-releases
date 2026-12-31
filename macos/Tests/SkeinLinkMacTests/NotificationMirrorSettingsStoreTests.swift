import XCTest
@testable import SkeinLinkMac

@MainActor
final class NotificationMirrorSettingsStoreTests: XCTestCase {
    private let apps = [
        InstalledMacApplication(
            bundleIdentifier: "ru.keepcoder.Telegram",
            name: "Telegram",
            bundleURL: URL(fileURLWithPath: "/Applications/Telegram.app")
        ),
        InstalledMacApplication(
            bundleIdentifier: "com.example.notes",
            name: "Simple Notes",
            bundleURL: URL(fileURLWithPath: "/Applications/Simple Notes.app")
        ),
    ]

    func testKnownAndroidPackageMatchesMacBundleIdentifier() {
        let match = NotificationMirrorSettingsStore.matchAndroidApp(
            appId: "org.telegram.messenger",
            appName: "Telegram Android",
            in: apps
        )

        XCTAssertEqual(match?.bundleIdentifier, "ru.keepcoder.Telegram")
    }

    func testUnknownPackageFallsBackToNormalizedApplicationName() {
        let match = NotificationMirrorSettingsStore.matchAndroidApp(
            appId: "com.example.android.notes",
            appName: "Simple Notes",
            in: apps
        )

        XCTAssertEqual(match?.bundleIdentifier, "com.example.notes")
    }

    func testUnrelatedApplicationDoesNotMatch() {
        let match = NotificationMirrorSettingsStore.matchAndroidApp(
            appId: "com.example.weather",
            appName: "Weather",
            in: apps
        )

        XCTAssertNil(match)
    }

    func testDisableAllAppsSyncsOnceAndKeepsPerAppChoices() {
        let suite = "NotificationMirrorSettingsStoreTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite)!
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = NotificationMirrorSettingsStore(defaults: defaults)
        store.recordSeen(appId: "a", appName: "Alpha")
        store.recordSeen(appId: "b", appName: "Beta")
        store.setEnabled(appId: "previous", false)
        store.setDeduplicationEnabled(appId: "b", false)
        var changes = 0
        store.onSettingsChanged = { changes += 1 }
        XCTAssertTrue(store.allAppsEnabled)
        store.setAllAppsEnabled(false)
        store.setAllAppsEnabled(false)
        XCTAssertFalse(store.allAppsEnabled)
        XCTAssertEqual(changes, 1)
        XCTAssertEqual(store.disabledAppIds, ["a", "b", "previous"])
        store.setEnabled(appId: "b", true)
        let saved = NotificationMirrorSettingsStore(defaults: defaults)
        XCTAssertEqual(saved.disabledAppIds, ["a", "previous"])
        XCTAssertFalse(saved.isDeduplicationEnabled(appId: "b"))
        XCTAssertTrue(saved.isDeduplicationEnabled(appId: "a"))
        XCTAssertFalse(store.allAppsEnabled)
        store.setAllAppsEnabled(true)
        XCTAssertTrue(store.allAppsEnabled)
        XCTAssertEqual(store.disabledAppIds, ["previous"])
        XCTAssertFalse(store.isDeduplicationEnabled(appId: "b"))
    }

    func testSourceAppIconDefaultsOnAndPersists() {
        let suite = "NotificationMirrorSettingsStoreTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite)!
        defer { defaults.removePersistentDomain(forName: suite) }

        let initial = NotificationMirrorSettingsStore(defaults: defaults)
        XCTAssertTrue(initial.showsSourceAppIcon)
        initial.showsSourceAppIcon = false

        XCTAssertFalse(NotificationMirrorSettingsStore(defaults: defaults).showsSourceAppIcon)
    }

    func testNotificationSoundDefaultsOnAndPersists() {
        let suite = "NotificationMirrorSettingsStoreTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite)!
        defer { defaults.removePersistentDomain(forName: suite) }

        let initial = NotificationMirrorSettingsStore(defaults: defaults)
        XCTAssertTrue(initial.playsNotificationSound)
        initial.playsNotificationSound = false

        XCTAssertFalse(NotificationMirrorSettingsStore(defaults: defaults).playsNotificationSound)
    }
}

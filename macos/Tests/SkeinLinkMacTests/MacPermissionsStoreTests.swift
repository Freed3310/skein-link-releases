import CoreBluetooth
import CoreLocation
import EventKit
import Photos
import UserNotifications
import XCTest
@testable import SkeinLinkMac

@MainActor
final class MacPermissionsStoreTests: XCTestCase {
    func testSettingsTabIncludesPermissionsWithNonEmptyMetadata() {
        XCTAssertTrue(SettingsTab.allCases.contains(.permissions))
        XCTAssertFalse(SettingsTab.permissions.title.isEmpty)
        XCTAssertFalse(SettingsTab.permissions.detail.isEmpty)
        XCTAssertFalse(SettingsTab.permissions.symbol.isEmpty)
    }

    func testEveryPermissionHasValidSettingsURL() {
        for kind in MacPermissionKind.allCases {
            XCTAssertNotNil(kind.settingsURL, "Missing settingsURL for \(kind)")
            XCTAssertFalse(kind.title.isEmpty)
            XCTAssertFalse(kind.detail.isEmpty)
        }
    }

    func testPermissionStatusMappers() {
        XCTAssertEqual(MacPermissionStatus.status(notificationStatus: .authorized), .granted)
        XCTAssertEqual(MacPermissionStatus.status(notificationStatus: .provisional), .granted)
        XCTAssertEqual(MacPermissionStatus.status(notificationStatus: .notDetermined), .notDetermined)
        XCTAssertEqual(MacPermissionStatus.status(notificationStatus: .denied), .denied)

        XCTAssertEqual(
            MacPermissionStatus.status(localNetworkListening: true, startupIssue: nil),
            .granted
        )
        XCTAssertEqual(
            MacPermissionStatus.status(localNetworkListening: false, startupIssue: nil),
            .denied
        )
        XCTAssertEqual(
            MacPermissionStatus.status(localNetworkListening: true, startupIssue: .localNetworkUnavailable),
            .denied
        )

        XCTAssertEqual(MacPermissionStatus.status(bluetoothAuthorization: .allowedAlways), .granted)
        XCTAssertEqual(MacPermissionStatus.status(bluetoothAuthorization: .notDetermined), .notDetermined)
        XCTAssertEqual(MacPermissionStatus.status(bluetoothAuthorization: .denied), .denied)
        XCTAssertEqual(MacPermissionStatus.status(bluetoothAuthorization: .restricted), .denied)

        XCTAssertEqual(MacPermissionStatus.status(accessibilityTrusted: true), .granted)
        XCTAssertEqual(MacPermissionStatus.status(accessibilityTrusted: false), .notDetermined)

        XCTAssertEqual(MacPermissionStatus.status(photoStatus: .authorized), .granted)
        XCTAssertEqual(MacPermissionStatus.status(photoStatus: .notDetermined), .notDetermined)
        XCTAssertEqual(MacPermissionStatus.status(photoStatus: .denied), .denied)
        XCTAssertEqual(MacPermissionStatus.status(photoStatus: .restricted), .denied)
        XCTAssertEqual(MacPermissionStatus.status(photoStatus: .limited), .denied)

        if #available(macOS 14.0, *) {
            XCTAssertEqual(MacPermissionStatus.status(eventKitStatus: .fullAccess), .granted)
            XCTAssertEqual(MacPermissionStatus.status(eventKitStatus: .writeOnly), .denied)
        } else {
            XCTAssertEqual(MacPermissionStatus.status(eventKitStatus: .authorized), .granted)
        }
        XCTAssertEqual(MacPermissionStatus.status(eventKitStatus: .notDetermined), .notDetermined)
        XCTAssertEqual(MacPermissionStatus.status(eventKitStatus: .denied), .denied)
        XCTAssertEqual(MacPermissionStatus.status(eventKitStatus: .restricted), .denied)

        XCTAssertEqual(MacPermissionStatus.status(locationStatus: .authorizedAlways), .granted)
        XCTAssertEqual(MacPermissionStatus.status(locationStatus: .authorized), .granted)
        XCTAssertEqual(MacPermissionStatus.status(locationStatus: .notDetermined), .notDetermined)
        XCTAssertEqual(MacPermissionStatus.status(locationStatus: .denied), .denied)
        XCTAssertEqual(MacPermissionStatus.status(locationStatus: .restricted), .denied)
    }

    func testTapRequestsWhenNotDeterminedAndOpensSettingsOtherwise() async {
        let provider = FakePermissionSystemProvider()
        provider.notificationStatus = .notDetermined
        provider.syncStatuses = [
            .localNetwork: .denied,
            .bluetooth: .notDetermined,
            .accessibility: .notDetermined,
            .photos: .notDetermined,
            .calendar: .notDetermined,
            .reminders: .notDetermined,
            .location: .notDetermined,
        ]
        let store = MacPermissionsStore(provider: provider)
        store.refresh(localNetworkListening: false, startupIssue: .localNetworkUnavailable)
        try? await Task.sleep(nanoseconds: 30_000_000)

        store.handleTap(kind: .localNetwork, localNetworkListening: false, startupIssue: .localNetworkUnavailable)
        XCTAssertEqual(provider.openedSettings, [.localNetwork])

        store.handleTap(kind: .bluetooth, localNetworkListening: false, startupIssue: nil)
        XCTAssertEqual(provider.requested, [.bluetooth])

        store.handleTap(kind: .accessibility, localNetworkListening: false, startupIssue: nil)
        XCTAssertEqual(provider.requested, [.bluetooth, .accessibility])
        XCTAssertTrue(store.isGranted(.accessibility))

        store.handleTap(kind: .photos, localNetworkListening: false, startupIssue: nil)
        store.handleTap(kind: .calendar, localNetworkListening: false, startupIssue: nil)
        store.handleTap(kind: .reminders, localNetworkListening: false, startupIssue: nil)
        store.handleTap(kind: .location, localNetworkListening: false, startupIssue: nil)
        try? await Task.sleep(nanoseconds: 50_000_000)
        XCTAssertEqual(
            Set(provider.requested),
            Set([.bluetooth, .accessibility, .photos, .calendar, .reminders, .location])
        )
        XCTAssertEqual(provider.openedSettings, [.localNetwork])

        provider.notificationRequestResult = false
        provider.notificationStatus = .denied
        store.handleTap(kind: .notifications, localNetworkListening: false, startupIssue: nil)
        try? await Task.sleep(nanoseconds: 50_000_000)
        XCTAssertTrue(provider.requested.contains(.notifications))
        XCTAssertEqual(provider.openedSettings, [.localNetwork, .notifications])

        let requestCountBeforeSecondTap = provider.requested.count
        provider.syncStatuses[.photos] = .granted
        provider.syncStatuses[.calendar] = .denied
        store.refresh(localNetworkListening: true, startupIssue: nil)
        try? await Task.sleep(nanoseconds: 30_000_000)

        store.handleTap(kind: .photos, localNetworkListening: true, startupIssue: nil)
        store.handleTap(kind: .calendar, localNetworkListening: true, startupIssue: nil)
        store.handleTap(kind: .accessibility, localNetworkListening: true, startupIssue: nil)
        XCTAssertEqual(provider.requested.count, requestCountBeforeSecondTap)
        XCTAssertEqual(
            provider.openedSettings,
            [.localNetwork, .notifications, .photos, .calendar, .accessibility]
        )
    }
}

@MainActor
private final class FakePermissionSystemProvider: MacPermissionSystemProvider {
    var syncStatuses: [MacPermissionKind: MacPermissionStatus] = [:]
    var notificationStatus: MacPermissionStatus = .notDetermined
    var notificationRequestResult = true
    var requested: [MacPermissionKind] = []
    var openedSettings: [MacPermissionKind] = []

    func readSyncStatuses(
        localNetworkListening: Bool,
        startupIssue: ServerStartupIssue?
    ) -> [MacPermissionKind: MacPermissionStatus] {
        syncStatuses
    }

    func readNotificationStatus() async -> MacPermissionStatus {
        notificationStatus
    }

    func requestNotifications() async -> Bool {
        requested.append(.notifications)
        if notificationRequestResult {
            notificationStatus = .granted
        }
        return notificationRequestResult
    }

    func requestBluetooth(onChange: @escaping @MainActor () -> Void) {
        requested.append(.bluetooth)
        syncStatuses[.bluetooth] = .granted
        onChange()
    }

    func requestAccessibility() -> Bool {
        requested.append(.accessibility)
        syncStatuses[.accessibility] = .granted
        return true
    }

    func requestPhotos() async {
        requested.append(.photos)
        syncStatuses[.photos] = .granted
    }

    func requestCalendar() async {
        requested.append(.calendar)
        syncStatuses[.calendar] = .granted
    }

    func requestReminders() async {
        requested.append(.reminders)
        syncStatuses[.reminders] = .granted
    }

    func requestLocation(onChange: @escaping @MainActor () -> Void) {
        requested.append(.location)
        syncStatuses[.location] = .granted
        onChange()
    }

    func openSystemSettings(for kind: MacPermissionKind) {
        openedSettings.append(kind)
    }
}

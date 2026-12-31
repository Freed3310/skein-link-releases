import AppKit
import SwiftUI
import UniformTypeIdentifiers

enum SettingsTab: String, CaseIterable, Identifiable {
    case connection, sync, notifications, files, calls, screenMirroring
    case security, permissions, appearance, music, general, about

    var id: String { rawValue }

    var title: String {
        switch self {
        case .connection: "Devices and connection"
        case .files: "Files and media"
        case .calls: "Calls"
        case .security: "Locking and control"
        case .permissions: "Permissions"
        case .appearance: "Appearance and language"
        case .general: "App behavior"
        case .screenMirroring: "Screen Streaming"
        case .sync: "Sync"
        case .music: "Music"
        case .notifications: "Notifications"
        case .about: "About"
        }
    }

    var symbol: String {
        switch self {
        case .connection: "wifi"
        case .files: "folder"
        case .calls: "phone"
        case .security: "lock"
        case .permissions: "checkmark.shield"
        case .appearance: "sun.max"
        case .general: "gearshape"
        case .screenMirroring: "display"
        case .sync: "arrow.triangle.2.circlepath"
        case .music: "music.note"
        case .notifications: "bell"
        case .about: "info.circle"
        }
    }

    var detail: String {
        switch self {
        case .connection: "Pairing, transports and mobile internet"
        case .sync: "Clipboard, calendar and reminders"
        case .notifications: "Apps, sound and duplicates"
        case .files: "Folders, photos and videos"
        case .calls: "Ringtone and call widget"
        case .screenMirroring: "Screenshots and remote control"
        case .security: "Mac unlock and Universal Control"
        case .permissions: "Access to macOS features"
        case .appearance: "Theme and app language"
        case .music: "Playback controls on your Android"
        case .general: "Launch at login and menu bar icon"
        case .about: "Skein Link"
        }
    }
}

private struct SettingsTabIcon: View {
    let tab: SettingsTab

    var body: some View {
        Image(systemName: tab.symbol)
    }
}

enum AppLanguage: String, CaseIterable, Identifiable {
    case system
    case russian
    case english

    var id: String { rawValue }

    var title: String {
        switch self {
        case .system: "System"
        case .russian: "Русский"
        case .english: "English"
        }
    }
}

@MainActor
final class AppLanguageStore: ObservableObject {
    @Published var selection: AppLanguage {
        didSet { UserDefaults.standard.set(selection.rawValue, forKey: "appLanguage") }
    }

    init() {
        selection = UserDefaults.standard.string(forKey: "appLanguage")
            .flatMap(AppLanguage.init(rawValue:)) ?? .system
    }

    var locale: Locale {
        switch selection {
        case .system: .autoupdatingCurrent
        case .russian: Locale(identifier: "ru")
        case .english: Locale(identifier: "en")
        }
    }
}

@MainActor
final class SettingsNavigation: ObservableObject {
    @Published var selectedTab: SettingsTab = .general
}

struct SettingsView: View {
    @Environment(\.floatingNavigationInset) private var navigationInset
    @ObservedObject var server: SkeinLinkServer
    @ObservedObject var navigation: SettingsNavigation
    @ObservedObject var languageStore: AppLanguageStore
    @ObservedObject var themeStore: AppThemeStore
    var presentation: ContentPresentation = .window

    var embeddedInPanel = false
    var startAtOverview = true
    @State private var query = ""
    @State private var showingOverview = true
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.locale) private var locale

    var body: some View {
        Group {
            if embeddedInPanel { page }
            else { ScrollView { page.padding(18).padding(.bottom, navigationInset) } }
        }
        .environment(\.skeinLinkSettingsUI, true)
        .preference(key: RedesignPanelPage.self, value: showingOverview ? "settings-overview" : "settings-" + navigation.selectedTab.rawValue)
        .onAppear { showingOverview = startAtOverview }
        .onChange(of: navigation.selectedTab) { _ in showingOverview = false }
        .animation(reduceMotion ? nil : RedesignMotion.page, value: showingOverview)
    }

    private var page: some View {
        VStack(alignment: .leading, spacing: 16) {
            if showingOverview {
                if !embeddedInPanel { Text("Settings").font(.system(size: 19, weight: .semibold)).skeinLinkHeadingInset() }
                Text("Everything that connects your devices.").font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
                RedesignSearchField(title: "Find settings", query: $query)
                let matching = SettingsTab.allCases.filter { tab in
                    query.isEmpty || (String(localized: String.LocalizationValue(tab.title), bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale) + " " +
                                      String(localized: String.LocalizationValue(tab.detail), bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale))
                        .localizedCaseInsensitiveContains(query)
                }
                RedesignList {
                    ForEach(Array(matching.enumerated()), id: \.element.id) { index, tab in
                        if index > 0 { Divider().opacity(0.2) }
                        RedesignRow(symbol: tab.symbol, title: tab.title, detail: tab.detail) {
                            navigation.selectedTab = tab
                            showingOverview = false
                        }
                    }
                }
                if matching.isEmpty {
                    SkeinLinkEmptyState(symbol: "magnifyingglass", title: "No matches", detail: "Try a different search")
                }
            } else {
                Button { showingOverview = true } label: {
                    Label("All settings", systemImage: "chevron.left")
                        .padding(.horizontal, 10).padding(.vertical, 8)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 8))
                .padding(.leading, -6)
                content
                    .id(navigation.selectedTab)
                    .transition(.opacity)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .foregroundStyle(SkeinLinkPalette.onSurface)
    }

    @ViewBuilder
    private var content: some View {
        switch navigation.selectedTab {
        case .general, .connection, .security, .appearance:
            GeneralSettingsView(
                server: server,
                languageStore: languageStore,
                themeStore: themeStore,
                section: navigation.selectedTab
            )
        case .files:
            GeneralSettingsView(server: server, languageStore: languageStore, themeStore: themeStore, section: .files)
            SyncSettingsView(server: server, presentation: .popover, section: .files)
        case .calls:
            PersonalSettingsView(settings: server.callRingtoneSettings, deviceName: server.androidDeviceName)
        case .screenMirroring:
            ScreenMirroringSettingsView(session: server.screenMirrorSession)
        case .sync:
            SyncSettingsView(server: server, presentation: .popover, section: .sync)
        case .music:
            MusicSettingsView(server: server)
        case .notifications:
            NotificationsPickerView(
                store: server.notificationMirrorStore,
                notificationsEnabled: Binding(
                    get: { server.notificationsEnabled },
                    set: { server.notificationsEnabled = $0 }
                ),
                suppressDuringAndroidDoNotDisturb: Binding(
                    get: { server.suppressNotificationsDuringAndroidDoNotDisturb },
                    set: { server.suppressNotificationsDuringAndroidDoNotDisturb = $0 }
                ),
                androidDeviceName: server.androidDeviceName,
                permissionRequired: server.macNotificationPermissionRequired,
                presentation: presentation,
                embeddedInSettings: true,
                onRefreshPermission: server.refreshNotificationPermission,
                onBack: {}
            )
        case .about:
            AboutSettingsView()
        case .permissions:
            PermissionsSettingsView(server: server)
        }
    }
}

private struct MusicSettingsView: View {
    @ObservedObject var server: SkeinLinkServer

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            Text("Music")
                .font(.system(size: 19, weight: .semibold))
                .skeinLinkHeadingInset()
            SettingsCard {
                SettingsRow(
                    title: "Show music controls on Mac",
                    subtitle: "Control music playing on your Android"
                ) {
                    Toggle("", isOn: $server.showsAndroidMusicWidget)
                        .labelsHidden()
                        .toggleStyle(RedesignToggleStyle(showsLabel: false))
                }
            }
        }
    }
}

struct PersonalSettingsView: View {
    @Environment(\.locale) private var locale
    @ObservedObject var settings: CallRingtoneSettings
    let deviceName: String
    var showsHeader: Bool = true

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            if showsHeader {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Calls")
                        .font(.system(size: 19, weight: .semibold))
                    Text("Call and message behavior on this Mac")
                        .font(.system(size: 12))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                }
                .skeinLinkHeadingInset()
            }
            SettingsCard {
                VStack(spacing: 0) {
                    SettingsRow(title: "Play a ringtone for incoming calls", subtitle: nil) {
                        Toggle("", isOn: $settings.isEnabled)
                            .labelsHidden()
                            .toggleStyle(RedesignToggleStyle(showsLabel: false))
                    }
                    SettingsDivider()
                    SettingsRow(title: "Show active call widget", subtitle: nil) {
                        Toggle("", isOn: $settings.showsActiveCallWidget)
                            .labelsHidden()
                            .toggleStyle(RedesignToggleStyle(showsLabel: false))
                    }
                    SettingsDivider()
                    SettingsRow(
                        title: "Respect Do Not Disturb",
                        subtitle: String(
                            format: SkeinLinkUILocalization.string("Don't show the call widget or play the ringtone while Do Not Disturb is active on %@", locale: locale),
                            deviceName
                        )
                    ) {
                        Toggle("", isOn: $settings.respectsDoNotDisturb)
                            .labelsHidden()
                            .toggleStyle(RedesignToggleStyle(showsLabel: false))
                    }
                    SettingsDivider()
                    HStack(spacing: 14) {
                        VStack(alignment: .leading, spacing: 4) {
                            Text("Ringtone")
                                .font(.system(size: 12, weight: .semibold))
                            Text(settings.customRingtoneName ?? SkeinLinkUILocalization.string("System ringtone", locale: locale))
                                .font(.system(size: 11))
                                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                                .lineLimit(1)
                        }
                        .skeinLinkHeadingInset()
                        Spacer()
                        if settings.customRingtonePath != nil {
                            SettingsActionButton(title: "Reset") { settings.clearCustomRingtone() }
                        }
                        SettingsActionButton(title: "Choose…", action: chooseRingtone)
                    }
                    .padding(.horizontal, 14)
                    .padding(.vertical, 10)
                    .frame(minHeight: 58)
                }
            }
        }
    }

    private func chooseRingtone() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.allowedContentTypes = [.audio]
        panel.prompt = String(localized: "Choose")
        if panel.runModal() == .OK, let url = panel.url {
            settings.selectCustomRingtone(url)
        }
    }
}

struct ScreenMirroringSettingsView: View {
    @ObservedObject private var storageSettings: ScreenshotStorageSettingsStore
    @State private var accessibilityGranted = MacRemoteControlDispatcher.isAccessibilityTrusted()

    init(session: ScreenMirrorSession) {
        _storageSettings = ObservedObject(wrappedValue: session.screenshotStorageSettings)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            VStack(alignment: .leading, spacing: 4) {
                Text("Screen Streaming").font(.system(size: 19, weight: .semibold))
                Text("Choose where screenshots from your Android screen are saved")
                    .font(.system(size: 12))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
            }
            .skeinLinkHeadingInset()

            if !accessibilityGranted {
                MacAccessibilityNotice(granted: $accessibilityGranted, embeddedInSettings: true)
            }

            VStack(alignment: .leading, spacing: 8) {
                SettingsCaption(title: "SCREENSHOTS")
                SettingsCard {
                    Button(action: chooseDirectory) {
                        HStack(spacing: 12) {
                            VStack(alignment: .leading, spacing: 4) {
                                Text("Save screenshots to")
                                    .font(.system(size: 12, weight: .semibold))
                                Text(storageSettings.displayPath)
                                    .font(.system(size: 11))
                                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                                    .lineLimit(1)
                                    .truncationMode(.middle)
                            }
                            .skeinLinkHeadingInset()
                            Spacer()
                            Text("Choose…")
                                .font(.system(size: 12, weight: .medium))
                                .foregroundStyle(SkeinLinkPalette.brandInk)
                        }
                        .padding(.horizontal, 14)
                        .padding(.vertical, 12)
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(RedesignButtonStyle(cornerRadius: 0))
                    if storageSettings.selectedDirectoryPath != nil {
                        SettingsDivider()
                        SettingsActionButton(title: "Use Pictures", fullWidth: true) {
                            storageSettings.useDefaultDirectory()
                        }
                    }
                }
            }
        }
        .watchingAccessibilityAccess(granted: $accessibilityGranted)
    }

    private func chooseDirectory() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.canCreateDirectories = true
        panel.directoryURL = storageSettings.selectedDirectoryPath.map {
            URL(fileURLWithPath: $0, isDirectory: true)
        }
        guard panel.runModal() == .OK, let url = panel.url else { return }
        storageSettings.selectDirectory(url)
    }
}

private struct DevicesSettingsSection: View {
    @ObservedObject var server: SkeinLinkServer
    @Environment(\.locale) private var locale

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            SettingsCaption(title: "DEVICES")

            if server.isPaired {
                HStack(spacing: 14) {
                    ZStack {
                        RoundedRectangle(cornerRadius: 13, style: .continuous)
                            .fill(SkeinLinkPalette.brandInk.opacity(0.14))
                            .frame(width: 46, height: 46)
                        Image(systemName: "iphone")
                            .font(.system(size: 21))
                    }
                    VStack(alignment: .leading, spacing: 3) {
                        Text(server.androidDeviceName).font(.system(size: 12, weight: .semibold))
                            .fixedSize(horizontal: false, vertical: true)
                        pairingSubtitle
                            .font(.system(size: 12))
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    .skeinLinkHeadingInset()
                    Spacer()
                    SettingsActionButton(title: "Unpair", destructive: true) { server.forgetAndroid() }
                }
                .padding(16)
                .skeinLinkRowSurface(cornerRadius: 13)
            } else {
                Text("No device paired.")
                    .skeinLinkHeadingInset()
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                    .padding(16)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .skeinLinkRowSurface(cornerRadius: 13)
            }
        }
    }

    private var pairingSubtitle: Text {
        if let pairedAt = server.androidPairedAt {
            let date = pairedAt.formatted(.dateTime.year().month(.abbreviated).day().locale(locale))
            return Text("Paired \(date) · \(connectionText)")
        }
        return Text("Paired · \(connectionText)")
    }

    private var connectionText: String {
        let connected = server.connectionState == .connected
            || server.bleConnectionState == .connected
            || server.cloudConnectionState == .connected
            || server.usbConnectionState == .connected
        let connecting = server.bleConnectionState == .connecting
            || server.bleConnectionState == .handshaking
            || server.cloudConnectionState == .connecting
        return String(
            localized: connected ? "Connected" : connecting ? "Connecting" : "Disconnected",
            bundle: SkeinLinkUILocalization.bundle(for: locale),
            locale: locale
        )
    }
}

struct CalendarSettingsView: View {
    @ObservedObject var server: SkeinLinkServer
    @ObservedObject private var calendarCoordinator: CalendarSyncCoordinator
    @ObservedObject private var reminderCoordinator: ReminderSyncCoordinator

    private let showsHeader: Bool

    init(server: SkeinLinkServer, showsHeader: Bool = true) {
        self.server = server
        self.showsHeader = showsHeader
        _calendarCoordinator = ObservedObject(wrappedValue: server.calendarSync)
        _reminderCoordinator = ObservedObject(wrappedValue: server.reminderSync)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            if showsHeader {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Calendar").font(.system(size: 19, weight: .semibold))
                    Text("Calendar and reminder synchronization")
                        .font(.system(size: 12))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                }
                .skeinLinkHeadingInset()
            }
            SettingsCard {
                SettingsRow(title: "Sync calendar", subtitle: nil) {
                    Toggle("", isOn: $calendarCoordinator.isEnabled)
                        .labelsHidden()
                        .toggleStyle(RedesignToggleStyle(showsLabel: false))
                }
                SettingsDivider()
                SettingsRow(
                    title: "Sync reminders",
                    subtitle: "Send reminders from this Mac to Android"
                ) {
                    Toggle("", isOn: $reminderCoordinator.isEnabled)
                        .labelsHidden()
                        .toggleStyle(RedesignToggleStyle(showsLabel: false))
                }
                if calendarCoordinator.isEnabled || reminderCoordinator.isEnabled {
                    SettingsDivider()
                    InlineCalendarInterval(selection: $server.calendarSyncIntervalMinutes,
                                           enabled: calendarCoordinator.isEnabled || reminderCoordinator.isEnabled)
                        .padding(14)
                    SettingsDivider()
                    HStack {
                        Text("Next sync in")
                            .lineLimit(1)
                            .skeinLinkHeadingInset()
                        Spacer()
                        if let nextSyncDate = server.nextCalendarSyncDate, nextSyncDate > Date() {
                            Text(timerInterval: Date()...nextSyncDate, countsDown: true)
                                .monospacedDigit()
                                .lineLimit(1)
                                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                        } else if server.nextCalendarSyncDate != nil {
                            Text("Syncing…")
                                .lineLimit(1)
                                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                        } else {
                            Image(systemName: "slash.circle")
                                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                                .accessibilityLabel(Text("Not scheduled"))
                        }
                    }
                    .font(.system(size: 12))
                    .padding(.horizontal, 14)
                    .frame(minHeight: 42)
                }
            }
            CalendarSetupGuide()
        }
    }
}

struct GeneralSettingsView: View {
    @Environment(\.locale) private var locale
    @ObservedObject var server: SkeinLinkServer
    @ObservedObject private var priorityStore: TransportPriorityStore
    @ObservedObject private var hotspot: HotspotCoordinator
    @ObservedObject private var macUnlock: MacUnlockManager
    @ObservedObject private var universalControl: UniversalControlManager
    @ObservedObject var languageStore: AppLanguageStore
    @ObservedObject var themeStore: AppThemeStore
    @ObservedObject private var fileStorageSettings: FileStorageSettingsStore
    @StateObject private var launchAtLogin = LaunchAtLoginStore()
    @AppStorage("showInMenuBar") private var showInMenuBar = true
    let section: SettingsTab

    init(
        server: SkeinLinkServer,
        languageStore: AppLanguageStore,
        themeStore: AppThemeStore,
        section: SettingsTab = .general
    ) {
        self.section = section
        self.server = server
        self.languageStore = languageStore
        self.themeStore = themeStore
        _fileStorageSettings = ObservedObject(wrappedValue: server.fileStorageSettings)
        _priorityStore = ObservedObject(wrappedValue: server.transportPriorityStore)
        _hotspot = ObservedObject(wrappedValue: server.hotspotCoordinator)
        _macUnlock = ObservedObject(wrappedValue: server.macUnlockManager)
        _universalControl = ObservedObject(wrappedValue: server.universalControlManager)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            Text(LocalizedStringKey(section.title)).font(.system(size: 19, weight: .semibold)).skeinLinkHeadingInset()

            if section == .connection { DevicesSettingsSection(server: server) }

            if section == .general {
                Text("How Skein Link runs on this Mac")
                    .font(.system(size: 12))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                    .skeinLinkHeadingInset()

                SettingsCard {
                    SettingsRow(title: "Launch at login", subtitle: nil) {
                        Toggle("", isOn: Binding(
                            get: { launchAtLogin.isEnabled },
                            set: { launchAtLogin.setEnabled($0) }
                        ))
                        .labelsHidden()
                        .toggleStyle(RedesignToggleStyle(showsLabel: false))
                    }
                    SettingsDivider()
                    SettingsRow(title: "Show in menu bar", subtitle: nil) {
                        Toggle("", isOn: Binding(
                            get: { showInMenuBar },
                            set: { value in
                                showInMenuBar = value
                                (NSApp.delegate as? AppDelegate)?.setMenuBarVisible(value)
                            }
                        ))
                        .labelsHidden()
                        .toggleStyle(RedesignToggleStyle(showsLabel: false))
                    }
                }

            }
            if section == .security {
                MacUnlockSettingsSection(manager: macUnlock)

                UniversalControlSettingsSection(manager: universalControl)

            }
            if section == .connection {
                VStack(alignment: .leading, spacing: 8) {
                    SettingsCaption(title: "TRANSPORT PRIORITY")
                    SettingsCard {
                        TransportPriorityList(
                            priorityStore: priorityStore,
                            usbState: server.usbConnectionState
                        )
                        SettingsDivider()
                        SettingsRow(
                            title: "Sync over mobile internet when no shared Wi-Fi is available",
                            subtitle: "Your carrier may charge extra for mobile data."
                        ) {
                            Toggle("", isOn: Binding(
                                get: { priorityStore.cloudFallbackEnabled },
                                set: { priorityStore.setCloudFallbackEnabled($0) }
                            ))
                            .labelsHidden()
                            .toggleStyle(RedesignToggleStyle(showsLabel: false))
                        }
                        if priorityStore.cloudFallbackEnabled {
                            SettingsDivider()
                            RelayAddressSettings(priorityStore: priorityStore)
                        }
                    }
                    HotspotHintSlot(
                        hotspot: hotspot,
                        priorityStore: priorityStore,
                        activeTransportId: server.activeTransportId,
                        onTurnOn: { server.startHotspotSession() },
                        onDismiss: nil
                    )
                    Text("Drag the rows to change the order. The app tries the first connection it can use.")
                        .font(.system(size: 11))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                        .skeinLinkHeadingInset()
                }

            }
            if section == .files {
                VStack(alignment: .leading, spacing: 8) {
                    SettingsCaption(title: "FILE STORAGE")
                    SettingsCard {
                        Button(action: chooseFileDirectory) {
                            HStack(spacing: 12) {
                                VStack(alignment: .leading, spacing: 4) {
                                    Text("Save received files to")
                                        .font(.system(size: 12, weight: .semibold))
                                    Text(fileStorageSettings.displayPath)
                                        .font(.system(size: 11))
                                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                                        .lineLimit(1)
                                        .truncationMode(.middle)
                                }
                                .skeinLinkHeadingInset()
                                Spacer()
                                Text("Choose…")
                                    .font(.system(size: 12, weight: .medium))
                                    .foregroundStyle(SkeinLinkPalette.brandInk)
                            }
                            .padding(.horizontal, 14)
                            .padding(.vertical, 12)
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(RedesignButtonStyle(cornerRadius: 0))
                        SettingsDivider()
                        Button {
                            fileStorageSettings.setCreateSkeinLinkFolder(!fileStorageSettings.createSkeinLinkFolder)
                        } label: {
                            HStack(spacing: 12) {
                                VStack(alignment: .leading, spacing: 4) {
                                    Text("Create a Skein Link folder")
                                        .font(.system(size: 12, weight: .semibold))
                                    Text("Keep received files in a separate folder")
                                        .font(.system(size: 11))
                                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                                }
                                .skeinLinkHeadingInset()
                                Spacer()
                                Toggle("", isOn: Binding(
                                    get: { fileStorageSettings.createSkeinLinkFolder },
                                    set: fileStorageSettings.setCreateSkeinLinkFolder
                                ))
                                .labelsHidden()
                                .toggleStyle(RedesignToggleStyle(showsLabel: false))
                                .allowsHitTesting(false)
                            }
                            .padding(.horizontal, 14)
                            .padding(.vertical, 12)
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(RedesignButtonStyle(cornerRadius: 0))
                        if fileStorageSettings.selectedDirectoryPath != nil {
                            SettingsDivider()
                            SettingsActionButton(title: "Use Downloads", fullWidth: true) {
                                fileStorageSettings.useDefaultDirectory()
                            }
                        }
                    }
                }

            }
            if section == .appearance {
                VStack(alignment: .leading, spacing: 8) {
                    SettingsCaption(title: "APPEARANCE")
                    SettingsCard {
                        SettingsChoiceRow(title: "App theme") {
                            RedesignChoice(selection: $themeStore.selection, options: AppTheme.allCases) { theme in
                                LocalizedStringKey(theme.title)
                            }
                        }
                    }
                }

                VStack(alignment: .leading, spacing: 8) {
                    SettingsCaption(title: "LANGUAGE")
                    SettingsCard {
                        SettingsChoiceRow(title: "App language") {
                            RedesignChoice(selection: $languageStore.selection, options: AppLanguage.allCases) { language in
                                LocalizedStringKey(language.title)
                            }
                        }
                    }
                }
            }
        }
    }

    private func chooseFileDirectory() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.canCreateDirectories = true
        panel.directoryURL = fileStorageSettings.selectedDirectoryPath.map {
            URL(fileURLWithPath: $0, isDirectory: true)
        }
        guard panel.runModal() == .OK, let url = panel.url else { return }
        fileStorageSettings.selectDirectory(url)
    }
}

private struct MacUnlockSettingsSection: View {
    @ObservedObject var manager: MacUnlockManager
    @State private var password = ""
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            SettingsCaption(title: "MAC UNLOCK")

            SettingsCard {
                SettingsRow(
                    title: "Unlock Mac automatically",
                    subtitle: "When Android returns within Bluetooth range, Skein Link types the locally stored password"
                ) {
                    Toggle("", isOn: Binding(
                        get: { manager.isEnabled },
                        set: manager.setEnabled
                    ))
                    .labelsHidden()
                    .toggleStyle(RedesignToggleStyle(showsLabel: false))
                    .disabled(!manager.isEnabled && (!manager.isPasswordSet || !manager.hasAccessibilityPermission))
                }

                if manager.isEnabled {
                    SettingsDivider()
                    distanceSlider("Unlock distance", manager.autoUnlockDistance, manager.setAutoUnlockDistance)
                    if manager.effectiveUnlockDistance != manager.autoUnlockDistance {
                        Text("Unlock range is limited by the lock distance.")
                            .font(.system(size: 12))
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                            .padding(.horizontal, 14)
                            .padding(.bottom, 11)
                    }
                }

                SettingsDivider()

                SettingsRow(
                    title: "Lock Mac automatically",
                    subtitle: "When the paired Android leaves Bluetooth range"
                ) {
                    Toggle("", isOn: Binding(
                        get: { manager.isAutoLockEnabled },
                        set: manager.setAutoLockEnabled
                    ))
                    .labelsHidden()
                    .toggleStyle(RedesignToggleStyle(showsLabel: false))
                    .disabled(!manager.isAutoLockEnabled && !manager.hasAccessibilityPermission)
                }

                if manager.isAutoLockEnabled {
                    SettingsDivider()

                    distanceSlider("Lock distance", manager.autoLockDistance, manager.setAutoLockDistance)

                    SettingsDivider()

                    SettingsChoiceRow(title: "Lock after Android leaves") {
                        RedesignChoice(selection: Binding(
                            get: { manager.autoLockDelaySeconds },
                            set: manager.setAutoLockDelaySeconds
                        ), options: [15, 30, 60]) { seconds in
                            switch seconds {
                            case 15: "15 seconds"
                            case 30: "30 seconds"
                            default: "60 seconds"
                            }
                        }
                    }
                    .transition(.opacity)
                }

                SettingsDivider()

                if manager.isPasswordSet {
                    SettingsRow(title: "Login password saved", subtitle: nil, labelsTrailing: false) {
                        SettingsActionButton(title: "Remove", destructive: true) { manager.removePassword() }
                    }
                } else {
                    VStack(alignment: .leading, spacing: 9) {
                        SettingsSecureField(text: $password, onSubmit: savePassword)
                        SettingsActionButton(title: "Verify & Save", fullWidth: true, action: savePassword)
                            .disabled(password.isEmpty)
                    }
                    .padding(.horizontal, 14)
                    .padding(.vertical, 12)
                }

                SettingsDivider()

                SettingsRow(
                    title: manager.hasAccessibilityPermission
                        ? "Accessibility access granted"
                        : "Accessibility access is required",
                    subtitle: nil,
                    stacksTrailing: !manager.hasAccessibilityPermission,
                    labelsTrailing: false
                ) {
                    if manager.hasAccessibilityPermission {
                        Image(systemName: "checkmark.circle.fill")
                            .foregroundStyle(SkeinLinkPalette.brandInk)
                    } else {
                        SettingsActionButton(title: "Allow Accessibility", fullWidth: true) {
                            manager.requestAccessibilityPermission()
                        }
                    }
                }

                if let statusKey {
                    SettingsDivider()
                    Text(LocalizedStringKey(statusKey))
                        .font(.system(size: 11))
                        .skeinLinkHeadingInset()
                        .foregroundStyle(statusKey == "Password saved" ? SkeinLinkPalette.brandInk : SkeinLinkPalette.dangerInk)
                        .padding(.horizontal, 14)
                        .padding(.vertical, 10)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
            }
        }
        .animation(reduceMotion ? nil : RedesignMotion.page, value: manager.isEnabled)
        .animation(reduceMotion ? nil : RedesignMotion.page, value: manager.isAutoLockEnabled)
        .onAppear { manager.refreshAccessibilityPermission() }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            manager.refreshAccessibilityPermission()
        }
    }

    private var statusKey: String? {
        switch manager.status {
        case "password_saved": return "Password saved"
        case "password_verification_failed": return "Password verification failed"
        case "password_storage_failed": return "Password could not be stored"
        default: return nil
        }
    }

    private func distanceSlider(
        _ title: LocalizedStringKey,
        _ selection: MacAutoLockDistance,
        _ setDistance: @escaping (MacAutoLockDistance) -> Void
    ) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text(title)
                    .font(.system(size: 12, weight: .semibold))
                    .skeinLinkHeadingInset()
                Spacer()
                Text(autoLockDistanceTitle(selection))
                    .font(.system(size: 12))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
            }

            Slider(
                value: Binding(
                    get: { Double(selection.rawValue) },
                    set: { value in
                        let level = Int(value.rounded())
                        guard let distance = MacAutoLockDistance(rawValue: level) else { return }
                        setDistance(distance)
                    }
                ),
                in: 0 ... Double(MacAutoLockDistance.allCases.count - 1),
                step: 1
            )
            .accessibilityLabel(Text(title))
            .accessibilityValue(Text(autoLockDistanceTitle(selection)))

            HStack(alignment: .top, spacing: 0) {
                ForEach(MacAutoLockDistance.allCases) { distance in
                    Text(autoLockDistanceTitle(distance))
                        .font(.system(size: 9.5))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                        .multilineTextAlignment(.center)
                        .frame(maxWidth: .infinity)
                }
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 11)
        .transition(.opacity)
    }

    private func autoLockDistanceTitle(_ distance: MacAutoLockDistance) -> LocalizedStringKey {
        switch distance {
        case .veryClose: "Very close"
        case .close: "Close range"
        case .far: "Far"
        case .veryFar: "Very far"
        }
    }

    private func savePassword() {
        guard manager.verifyAndSavePassword(password) else { return }
        password = ""
    }
}

private struct UniversalControlSettingsSection: View {
    @ObservedObject var manager: UniversalControlManager
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.locale) private var locale

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            SettingsCaption(title: "UNIVERSAL CONTROL")

            SettingsCard {
                SettingsRow(
                    title: "Use Mac mouse and keyboard on Android",
                    subtitle: "Push the pointer through the selected outer edge of the Mac screen"
                ) {
                    Toggle("", isOn: Binding(
                        get: { manager.isEnabled },
                        set: manager.setEnabled
                    ))
                    .labelsHidden()
                    .toggleStyle(RedesignToggleStyle(showsLabel: false))
                }

                if manager.isEnabled {
                    SettingsDivider()

                    SettingsChoiceRow(title: "Android position") {
                        RedesignChoice(selection: Binding(
                            get: { manager.phoneSide },
                            set: manager.setPhoneSide
                        ), options: [UniversalControlPhoneSide.left, .right]) { side in
                            side == .left ? "Left" : "Right"
                        }
                    }

                    SettingsDivider()

                    UniversalControlExitShortcutRow(manager: manager)

                    SettingsDivider()

                    SettingsRow(
                        title: statusTitle,
                        subtitle: statusSubtitle,
                        stacksTrailing: !manager.accessibilityGranted,
                        labelsTrailing: false,
                        localizeSubtitle: false
                    ) {
                        if !manager.accessibilityGranted {
                            SettingsActionButton(title: "Allow Accessibility", fullWidth: true) {
                                manager.refreshAccessibilityPermission(prompt: true)
                            }
                        } else {
                            Image(systemName: statusSymbol)
                                .foregroundStyle(statusColor)
                        }
                    }
                }
            }
        }
        .animation(reduceMotion ? nil : RedesignMotion.page, value: manager.isEnabled)
        .animation(reduceMotion ? nil : RedesignMotion.page, value: manager.isSessionActive)
        .onAppear { manager.refreshAccessibilityPermission() }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            manager.refreshAccessibilityPermission()
        }
    }

    private var statusTitle: String {
        if !manager.accessibilityGranted { return "Accessibility access is required" }
        if manager.isActivating { return "Connecting pointer to Android…" }
        if manager.isSessionActive { return "Controlling Android" }
        if !manager.peerConnected { return "Android is disconnected" }
        if manager.lastError != nil { return "Could not start Universal Control" }
        return "Ready for Universal Control"
    }

    private var statusSubtitle: String? {
        if manager.isSessionActive || manager.isActivating {
            return String(
                format: SkeinLinkUILocalization.string(
                    "Press %@ or move the pointer back across the edge to return to Mac",
                    locale: locale
                ),
                manager.exitShortcut.displayName
            )
        }
        if let error = manager.lastError {
            return SkeinLinkUILocalization.string(errorTitle(error), locale: locale)
        }
        if manager.peerConnected, manager.accessibilityGranted {
            return String(
                format: SkeinLinkUILocalization.string(
                    "Move the pointer through the selected edge to start. Exit: %@ or screen edge",
                    locale: locale
                ),
                manager.exitShortcut.displayName
            )
        }
        return nil
    }

    private var statusSymbol: String {
        if manager.isSessionActive { return "cursorarrow.motionlines" }
        if manager.peerConnected, manager.lastError == nil { return "checkmark.circle.fill" }
        return "exclamationmark.circle.fill"
    }

    private var statusColor: Color {
        if manager.isSessionActive || (manager.peerConnected && manager.lastError == nil) { return SkeinLinkPalette.brandInk }
        return SkeinLinkPalette.onSurface.opacity(0.74)
    }

    private func errorTitle(_ error: String) -> String {
        switch error {
        case "mac_accessibility_required": "Allow Accessibility on this Mac"
        case "accessibility_disabled": "Enable Skein Link in Android Accessibility settings"
        case "android_screen_off": "Turn on the Android screen"
        case "android_locked": "Unlock Android before moving the pointer"
        case "cursor_overlay_unavailable": "Android could not show the pointer"
        case "universal_control_timeout": "Android did not answer in time"
        case "universal_control_inactive": "The Android control session ended"
        default: "Android rejected the control request"
        }
    }
}

private struct UniversalControlExitShortcutRow: View {
    @ObservedObject var manager: UniversalControlManager
    @Environment(\.locale) private var locale
    @State private var isRecording = false
    @State private var validationError: UniversalControlExitShortcut.ValidationError?
    @State private var keyMonitor: Any?

    var body: some View {
        VStack(alignment: .leading, spacing: 9) {
            VStack(alignment: .leading, spacing: 4) {
                Text("Exit shortcut")
                    .font(.system(size: 12, weight: .semibold))
                    .fixedSize(horizontal: false, vertical: true)
                Text(verbatim: subtitleText)
                    .font(.system(size: 11))
                    .foregroundStyle(validationError != nil ? SkeinLinkPalette.dangerInk : SkeinLinkPalette.onSurface.opacity(0.74))
                    .fixedSize(horizontal: false, vertical: true)
            }
            .skeinLinkHeadingInset()

            HStack(spacing: 8) {
                Button {
                    if isRecording { stopRecording() } else { startRecording() }
                } label: {
                    HStack(spacing: 8) {
                        Text(verbatim: isRecording
                             ? SkeinLinkUILocalization.string("Press keys…", locale: locale)
                             : manager.exitShortcut.displayName)
                            .font(.system(size: 12.5, weight: .semibold))
                            .foregroundStyle(SkeinLinkPalette.onSurface)
                        Spacer(minLength: 4)
                        Text(isRecording ? "Cancel" : "Change")
                            .font(.system(size: 11, weight: .medium))
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.68))
                    }
                    .padding(.horizontal, 12)
                    .frame(maxWidth: .infinity, minHeight: 40)
                    .background(SkeinLinkPalette.surfaceFill, in: RoundedRectangle(cornerRadius: 11, style: .continuous))
                    .overlay {
                        RoundedRectangle(cornerRadius: 11, style: .continuous)
                            .strokeBorder(
                                isRecording ? SkeinLinkPalette.selectionInk : SkeinLinkPalette.surfaceStroke,
                                lineWidth: isRecording ? 2 : 1
                            )
                    }
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 11))

                if !isRecording && manager.exitShortcut != .defaultShortcut {
                    Button {
                        validationError = nil
                        manager.resetExitShortcut()
                    } label: {
                        Text("Reset")
                            .font(.system(size: 12, weight: .medium))
                            .padding(.horizontal, 12)
                            .frame(minHeight: 40)
                            .foregroundStyle(SkeinLinkPalette.onSurface)
                            .background(SkeinLinkPalette.surfaceFill, in: RoundedRectangle(cornerRadius: 11, style: .continuous))
                            .overlay {
                                RoundedRectangle(cornerRadius: 11, style: .continuous)
                                    .strokeBorder(SkeinLinkPalette.surfaceStroke, lineWidth: 1)
                            }
                    }
                    .buttonStyle(RedesignButtonStyle(cornerRadius: 11))
                }
            }
        }
        .padding(13)
        .onDisappear { stopRecording() }
    }

    private var subtitleText: String {
        if isRecording {
            return SkeinLinkUILocalization.string("Press a new shortcut (Esc to cancel)", locale: locale)
        }
        if let validationError {
            return switch validationError {
            case .needsModifier:
                SkeinLinkUILocalization.string("Include Control, Option, or Command", locale: locale)
            case .conflictsWithUniversalControl:
                SkeinLinkUILocalization.string("This shortcut is used while controlling Android", locale: locale)
            case .unsupportedKey:
                SkeinLinkUILocalization.string("Unsupported key", locale: locale)
            }
        }
        return SkeinLinkUILocalization.string("Press to return the pointer to Mac", locale: locale)
    }

    private func startRecording() {
        stopRecording()
        validationError = nil
        isRecording = true
        manager.isRecordingExitShortcut = true
        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { event in
            let flags = event.modifierFlags.intersection([.control, .option, .shift, .command])
            let keyCode = Int(event.keyCode)
            if keyCode == 53 && flags.isEmpty {
                stopRecording()
                return nil
            }
            let shortcut = UniversalControlExitShortcut(
                keyCode: keyCode,
                control: flags.contains(.control),
                option: flags.contains(.option),
                shift: flags.contains(.shift),
                command: flags.contains(.command)
            )
            if let error = manager.setExitShortcut(shortcut) {
                validationError = error
            } else {
                validationError = nil
            }
            stopRecording()
            return nil
        }
    }

    private func stopRecording() {
        if let keyMonitor {
            NSEvent.removeMonitor(keyMonitor)
            self.keyMonitor = nil
        }
        isRecording = false
        manager.isRecordingExitShortcut = false
    }
}

struct SyncSettingsView: View {
    @Environment(\.locale) private var locale
    @ObservedObject var server: SkeinLinkServer
    @ObservedObject private var fileStorageSettings: FileStorageSettingsStore
    @ObservedObject private var syncFolderManager: SyncFolderManager
    @ObservedObject private var mediaImportSettings: MediaImportSettingsStore
    private let presentation: ContentPresentation
    private let section: SettingsTab

    init(server: SkeinLinkServer, presentation: ContentPresentation = .window, section: SettingsTab = .sync) {
        self.section = section
        self.server = server
        self.presentation = presentation
        _fileStorageSettings = ObservedObject(wrappedValue: server.fileStorageSettings)
        _syncFolderManager = ObservedObject(wrappedValue: server.syncFolderManager)
        _mediaImportSettings = ObservedObject(wrappedValue: server.mediaImportSettings)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            if section == .sync {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Sync").font(.system(size: 19, weight: .semibold))
                    Text("What this Mac shares with your Android")
                        .font(.system(size: 12))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                }
                .skeinLinkHeadingInset()

            }
            if section == .files {
                group("PHOTOS & VIDEOS") {
                    SettingsCard {
                        SettingsRow(
                            title: "Automatically import to Mac",
                            subtitle: "Copies photos and videos from your Android"
                        ) {
                            Toggle("", isOn: Binding(
                                get: { mediaImportSettings.enabled },
                                set: { server.setMediaImportEnabled($0) }
                            ))
                            .labelsHidden()
                            .toggleStyle(RedesignToggleStyle(showsLabel: false))
                        }
                        if mediaImportSettings.enabled {
                            SettingsDivider()
                            SettingsChoiceRow(title: "Import mode") {
                                RedesignChoice(selection: Binding(
                                    get: { mediaImportSettings.mode },
                                    set: { server.setMediaImportMode($0) }
                                ), options: [MediaImportMode.all, .new]) { mode in
                                    mode == .all ? "Entire library" : "Only new photos and videos"
                                }
                            }
                        }
                        SettingsDivider()
                        SettingsChoiceRow(title: "Save photos and videos to") {
                            mediaImportDestinationPicker
                        }
                        if mediaImportSettings.destination == .folder {
                            SettingsDivider()
                            Button(action: chooseMediaImportDirectory) {
                                SettingsRow(title: "Folder", subtitle: mediaImportSettings.displayPath) {
                                    Text("Choose…").foregroundStyle(SkeinLinkPalette.brandInk)
                                }
                            }
                            .buttonStyle(RedesignButtonStyle(cornerRadius: 0))
                        }
                    }
                    if mediaImportSettings.enabled && mediaImportSettings.destination == .photos &&
                        server.photoLibraryHasAddAccess {
                        VStack(alignment: .leading, spacing: 9) {
                            Image(systemName: "info.circle")
                                .font(.system(size: 12))
                            Text("Make sure the open library is the System Photo Library: in Photos, open Settings → General and click Use as System Photo Library.")
                                .font(.system(size: 11))
                                .frame(maxWidth: .infinity, alignment: .leading)
                            SettingsActionButton(title: "Open Photos", fullWidth: true, action: openPhotosApp)
                        }
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                        .skeinLinkHeadingInset()
                    }
                    if let error = mediaImportSettings.lastError {
                        VStack(alignment: .leading, spacing: 9) {
                            Text(error)
                                .font(.system(size: 11))
                                .foregroundStyle(SkeinLinkPalette.dangerInk)
                                .frame(maxWidth: .infinity, alignment: .leading)
                            if mediaImportSettings.destination == .photos {
                                if error == SystemPhotoLibraryImportError.accessNotRequested.localizedDescription {
                                    SettingsActionButton(title: "Allow Access", fullWidth: true, action: server.requestPhotoLibraryAccess)
                                } else if error == SystemPhotoLibraryImportError.accessDenied.localizedDescription {
                                    SettingsActionButton(title: "Open Settings", fullWidth: true, action: openPhotoLibrarySettings)
                                }
                            }
                        }
                        .skeinLinkHeadingInset()
                    } else if mediaImportSettings.isImporting {
                        Text("Importing photos and videos…")
                            .font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
                    }
                }

                group("SKEIN LINK FOLDER") {
                    SettingsCard {
                        Button(action: chooseSyncDirectory) {
                            HStack(spacing: 12) {
                                VStack(alignment: .leading, spacing: 4) {
                                    Text("Synchronized folder")
                                        .font(.system(size: 12, weight: .semibold))
                                    Text(fileStorageSettings.syncDirectoryPath ?? SkeinLinkUILocalization.string("Not selected", locale: locale))
                                        .font(.system(size: 11))
                                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                                        .lineLimit(1)
                                        .truncationMode(.middle)
                                }
                                .skeinLinkHeadingInset()
                                Spacer()
                                Text(fileStorageSettings.syncDirectoryPath == nil ? "Choose…" : "Change…")
                                    .font(.system(size: 12, weight: .medium))
                                    .foregroundStyle(SkeinLinkPalette.brandInk)
                            }
                            .contentShape(Rectangle())
                            .padding(.horizontal, 14)
                            .frame(minHeight: 58)
                        }
                        .buttonStyle(RedesignButtonStyle(cornerRadius: 0))

                        if fileStorageSettings.syncDirectoryPath != nil {
                            SettingsDivider()
                            SettingsRow(title: syncFolderStatus, subtitle: syncFolderManager.lastError, labelsTrailing: false) {
                                SettingsActionButton(title: "Disable", destructive: true) { server.disableSyncDirectory() }
                            }
                        }
                    }
                    Text("New and changed files sync automatically while both devices are reachable. Deleted files are moved to a local trash folder.")
                        .font(.system(size: 11))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                        .skeinLinkHeadingInset()
                }

            }
            if section == .sync {
                group("CLIPBOARD") {
                    ClipboardSettingsView(server: server, showsHeader: false)
                }
                group("CALENDAR") {
                    CalendarSettingsView(server: server, showsHeader: false)
                }
            }
        }
        .onAppear { server.refreshPhotoLibraryAccess() }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            server.refreshPhotoLibraryAccess()
        }
    }

    private var syncFolderStatus: String {
        if syncFolderManager.isSyncing { return SkeinLinkUILocalization.string("Synchronizing…", locale: locale) }
        if syncFolderManager.pendingChanges > 0 {
            return String(format: SkeinLinkUILocalization.string("%lld changes pending", locale: locale), Int64(syncFolderManager.pendingChanges))
        }
        if let date = syncFolderManager.lastSyncedAt {
            return String(format: SkeinLinkUILocalization.string("Last synchronized: %@", locale: locale), date.formatted(date: .abbreviated, time: .shortened))
        }
        return SkeinLinkUILocalization.string("Folder synchronization is enabled", locale: locale)
    }

    private var mediaImportDestinationPicker: some View {
        RedesignChoice(selection: Binding(
            get: { mediaImportSettings.destination },
            set: { server.setMediaImportDestination($0) }
        ), options: [MediaImportDestination.folder, .photos]) { destination in
            destination == .folder ? "Folder" : "Photos (System Library)"
        }
    }

    private func chooseSyncDirectory() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.canCreateDirectories = true
        panel.prompt = String(localized: "Choose")
        guard panel.runModal() == .OK, let url = panel.url else { return }
        server.selectSyncDirectory(url)
    }

    private func chooseMediaImportDirectory() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.canCreateDirectories = true
        panel.prompt = String(localized: "Choose")
        guard panel.runModal() == .OK, let url = panel.url else { return }
        server.selectMediaImportDirectory(url)
    }

    private func openPhotoLibrarySettings() {
        guard let url = URL(
            string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Photos"
        ) else { return }
        if !NSWorkspace.shared.open(url),
           let settingsURL = NSWorkspace.shared.urlForApplication(withBundleIdentifier: "com.apple.systempreferences") {
            NSWorkspace.shared.open(settingsURL)
        }
    }

    private func openPhotosApp() {
        guard let photosURL = NSWorkspace.shared.urlForApplication(withBundleIdentifier: "com.apple.Photos") else {
            return
        }
        NSWorkspace.shared.open(photosURL)
    }

    @ViewBuilder
    private func group<Content: View>(
        _ title: LocalizedStringKey,
        @ViewBuilder content: () -> Content
    ) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            SettingsCaption(title: title)
            content()
        }
    }
}

struct ClipboardSettingsView: View {
    @ObservedObject var server: SkeinLinkServer
    @ObservedObject private var historyStore: ClipboardHistoryStore
    private let showsHeader: Bool
    @State private var showingClearConfirm = false

    init(server: SkeinLinkServer, showsHeader: Bool = true) {
        self.server = server
        self.showsHeader = showsHeader
        _historyStore = ObservedObject(wrappedValue: server.clipboardHistoryStore)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            if showsHeader {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Clipboard").font(.system(size: 19, weight: .semibold))
                    Text("Text synced between this Mac and your Android")
                        .font(.system(size: 12))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                }
                .skeinLinkHeadingInset()
            }

            SettingsCard {
                SettingsRow(title: "Clipboard sync", subtitle: nil) {
                    Toggle("", isOn: $server.clipboardSyncEnabled)
                        .labelsHidden()
                        .toggleStyle(RedesignToggleStyle(showsLabel: false))
                }
            }

            VStack(alignment: .leading, spacing: 8) {
                SettingsCaption(title: "HISTORY LIMIT")
                RedesignChoice(selection: $historyStore.limit, options: ClipboardHistoryStore.allowedLimits) { limit in
                    LocalizedStringKey("\(limit) entries")
                }
                .environment(\.settingsChoiceTitle, "HISTORY LIMIT")
            }

            SettingsActionButton(title: "Clear Clipboard History…", destructive: true, fullWidth: true) {
                showingClearConfirm = true
            }
            .disabled(!historyStore.entries.contains { !$0.isPinned })
            .confirmationDialog(
                "Clear unpinned clipboard history?",
                isPresented: $showingClearConfirm,
                titleVisibility: .visible
            ) {
                Button("Clear History", role: .destructive) {
                    historyStore.clear()
                }
                Button("Cancel", role: .cancel) {}
            }
        }
    }
}

struct AboutSettingsView: View {
    @State private var showsLicenses = false
    @EnvironmentObject private var updates: AppUpdateStore
    @Environment(\.openURL) private var openURL

    private var version: String {
        Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "–"
    }

    var body: some View {
        VStack(spacing: 10) {
            BrandMark(size: 64)
            Text("Skein Link").font(.system(size: 18, weight: .semibold))
            Text("Version \(version)")
                .font(.system(size: 12))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
            VStack(spacing: 8) {
                RedesignActionButton(
                    title: updates.checkingManually ? "Checking for updates…" : "Check for updates",
                    primary: true, action: updates.checkManually
                )
                .disabled(updates.checkingManually)
                RedesignActionButton(title: "Releases on GitHub") { openURL(GitHubReleases.page) }
                RedesignActionButton(title: "Licenses") { showsLicenses = true }
                    .sheet(isPresented: $showsLicenses) { LicenseSheet() }
            }
            .frame(maxWidth: 320)
            .padding(.top, 8)
        }
        .frame(maxWidth: .infinity, minHeight: 220)
    }
}

private struct RelayAddressSettings: View {
    @ObservedObject var priorityStore: TransportPriorityStore
    @Environment(\.locale) private var locale
    @State private var draft = ""
    @State private var checking = false
    @State private var checkedAddress: String?
    @State private var relayAvailable = false
    @FocusState private var fieldFocused: Bool

    var body: some View {
        let normalized = CloudRelayConfiguration.normalizedAddress(draft)
        let endpoint = CloudRelayConfiguration.endpoint(normalized)
        SettingsRow(
            title: "Own relay",
            subtitle: "The address syncs with the paired device. Leave blank to turn off the relay.",
            stacksTrailing: true,
            labelsTrailing: false
        ) {
            VStack(alignment: .leading, spacing: 8) {
                TextField("Own relay", text: $draft, prompt: Text(verbatim: "relay.example.com:58000"))
                    .textFieldStyle(.plain)
                    .font(.system(size: 12))
                    .padding(.horizontal, 12)
                    .frame(minHeight: 50)
                    .background(SkeinLinkPalette.surfaceFill, in: RoundedRectangle(cornerRadius: 15))
                    .focused($fieldFocused)
                    .overlay {
                        RoundedRectangle(cornerRadius: 15)
                            .strokeBorder(fieldBorder(invalid: normalized == nil), lineWidth: 1)
                            .allowsHitTesting(false)
                    }
                    .accessibilityLabel(Text("Own relay"))
                HStack(spacing: 8) {
                    relayButton("Save", primary: true) {
                        priorityStore.setRelayAddress(normalized, enableFallback: true)
                        fieldFocused = false
                    }
                    .disabled(normalized == nil || normalized == (priorityStore.relayAddress ?? ""))
                    relayButton(checking ? "Checking…" : "Check", primary: false) {
                        guard let endpoint else { return }
                        checking = true
                        Task {
                            relayAvailable = await Task.detached(priority: .utility) {
                                (try? CloudRelayConfiguration.check(endpoint)) != nil
                            }.value
                            checkedAddress = normalized
                            checking = false
                        }
                    }
                    .disabled(endpoint == nil || checking)
                }
                if normalized == nil {
                    status("Enter a hostname or IPv4 address, with an optional port.", invalid: true)
                } else if let normalized, normalized == checkedAddress {
                    status(relayAvailable ? "Relay is reachable" : "Could not reach relay. Check the address, port and TLS certificate.")
                }
                Link(destination: guideURL) {
                    Text("How to set up a relay server")
                        .font(.system(size: 12, weight: .medium))
                        .underline()
                        .foregroundStyle(SkeinLinkPalette.brandInk)
                        .padding(.vertical, 8)
                }
            }
        }
        .onAppear { draft = priorityStore.relayAddress ?? "" }
        .onChange(of: priorityStore.relayAddress) { address in
            draft = address ?? ""
        }
    }

    private var guideURL: URL {
        let bundle = SkeinLinkUILocalization.bundle(for: locale)
        var link = URLComponents()
        link.fragment = String(localized: "relay-guide-anchor", bundle: bundle, locale: locale)
        return link.url(relativeTo: GitHubReleases.repository)!.absoluteURL
    }

    private func relayButton(_ title: LocalizedStringKey, primary: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 12, weight: .medium))
                .padding(.horizontal, 16)
                .frame(maxWidth: .infinity, minHeight: 48)
                .foregroundStyle(primary ? SkeinLinkPalette.primaryActionLabel : SkeinLinkPalette.onSurface)
                .background(
                    primary ? SkeinLinkPalette.primaryActionFill : SkeinLinkPalette.surfaceFill,
                    in: RoundedRectangle(cornerRadius: 14)
                )
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 14, primary: primary))
    }

    private func fieldBorder(invalid: Bool) -> Color {
        if invalid { return SkeinLinkPalette.dangerInk }
        return fieldFocused ? SkeinLinkPalette.selectionInk : SkeinLinkPalette.surfaceStroke
    }

    private func status(_ title: LocalizedStringKey, invalid: Bool = false) -> some View {
        Text(title)
            .font(.system(size: 11))
            .foregroundStyle(invalid ? SkeinLinkPalette.dangerInk : SkeinLinkPalette.onSurface.opacity(0.74))
            .fixedSize(horizontal: false, vertical: true)
    }
}

import SwiftUI

private enum ProtectedAndroidSection: String, Identifiable {
    case files
    case photos
    case contacts

    var id: String { rawValue }

    var title: String {
        switch self {
        case .files: String(localized: "Files")
        case .photos: String(localized: "Photos")
        case .contacts: String(localized: "Contacts")
        }
    }
}

enum HomePanel: Hashable { case tools, focus, device, sync, sendFile, settings, call, connection, notifications, contacts, music, phoneFiles, transfer(String) }

private struct MusicSliderPreview {
    let trackKey: String
    let value: Double
    let expiresAt: Date
}

private struct PeerBatteryIcon: View {
    let level: Int
    let charging: Bool
    @Environment(\.locale) private var locale

    var body: some View {
        let color = SkeinLinkPalette.onSurface.opacity(0.72)
        HStack(spacing: 3) {
            Image(systemName: charging ? "battery.100percent.bolt" : batterySymbol)
                .font(.system(size: 12, weight: .regular))
            Text("\(level)%")
                .font(.system(size: 12).monospacedDigit())
        }
        .foregroundStyle(color)
        .accessibilityLabel(charging
                            ? String(localized: "Android battery charging", bundle: SkeinLinkUILocalization.bundle(for: locale)) + " \(level)%"
                            : String(localized: "Android battery", bundle: SkeinLinkUILocalization.bundle(for: locale)) + " \(level)%")
    }

    private var batterySymbol: String {
        switch level {
        case ..<13: "battery.0percent"
        case ..<38: "battery.25percent"
        case ..<63: "battery.50percent"
        case ..<88: "battery.75percent"
        default: "battery.100percent"
        }
    }
}

struct HomeView: View {
    @ObservedObject var server: SkeinLinkServer
    @ObservedObject var mirrorSession: ScreenMirrorSession
    @ObservedObject var macMirrorSession: MacScreenBroadcastSession
    @ObservedObject var calendarSync: CalendarSyncCoordinator
    @ObservedObject var document: DocumentScanStore
    @ObservedObject var transfers: FileTransferStore
    @ObservedObject var navigation: ContentNavigation
    @ObservedObject var settingsNavigation: SettingsNavigation
    @ObservedObject var languageStore: AppLanguageStore
    @ObservedObject var themeStore: AppThemeStore
    var presentation: ContentPresentation = .window
    @Environment(\.locale) private var locale
    @Environment(\.colorScheme) private var colorScheme
    @EnvironmentObject private var updates: AppUpdateStore
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency
    @State private var showingHotspotDismissNotice = false
    @State private var showingFileBrowserLanNotice = false
    @State private var missingAndroidPermission: ProtectedAndroidSection?
    @State private var seekPreview: MusicSliderPreview?
    @State private var volumePreview: MusicSliderPreview?
    @State private var isSeekingMusic = false
    @State private var isChangingPhoneVolume = false
    @State private var showingSendLink = false
    @State private var linkToSend = ""
    @State private var sendLinkError: String?
    @State private var showingConnectionInfo = false
    @State private var panel: HomePanel?
    @State private var toolQuery = ""
    @State private var callNumber = ""
    @State private var floatingNavigationHeight: CGFloat = 68
    @State private var clipboardFeedback: String?
    @State private var clipboardFeedbackTask: Task<Void, Never>?
    @FocusState private var panelFocus: HomePanel?

    var body: some View {
        VStack(spacing: 0) {
            appHeader
            ZStack {
                switch navigation.destination {
                case .home:
                    ScrollView(.vertical) {
                        mainContent
                            .frame(maxWidth: .infinity)
                            .padding(EdgeInsets(top: hasVisibleTask ? 4 : 8, leading: contentInset, bottom: floatingNavigationHeight + 20, trailing: contentInset))
                    }
                    .scrollDisabled(isSeekingMusic || isChangingPhoneVolume)
                    .scrollIndicators(.hidden)
                case .clipboard:
                    ClipboardHistoryView(
                        store: server.clipboardHistoryStore,
                        onCopy: { entry in
                            let previousChangeCount = NSPasteboard.general.changeCount
                            withAnimation(reduceMotion ? nil : .easeInOut(duration: 0.22)) {
                                server.copyHistoryEntry(entry)
                            }
                            if NSPasteboard.general.changeCount != previousChangeCount {
                                showClipboardFeedback(uiString("Entry copied"))
                            }
                        },
                        onClear: { keptPins in
                            dismissClipboardFeedback()
                            if keptPins { showClipboardFeedback(uiString("History cleared. Pinned entries kept.")) }
                        },
                        remoteDeviceName: server.androidDeviceName
                    )
                        .padding(EdgeInsets(top: 8, leading: contentInset, bottom: 0, trailing: contentInset))
                        .frame(maxWidth: presentation == .window ? 600 : .infinity)
                case .settings:
                    SettingsView(
                        server: server,
                        navigation: settingsNavigation,
                        languageStore: languageStore,
                        themeStore: themeStore,
                        presentation: .popover,
                        startAtOverview: settingsNavigation.selectedTab == .general
                    )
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
                        onRefreshPermission: server.refreshNotificationPermission,
                        onBack: navigation.goBack
                    )
                case .more:
                    ScrollView {
                        moreContent
                            .padding(EdgeInsets(top: 8, leading: contentInset, bottom: floatingNavigationHeight + 20, trailing: contentInset))
                    }
                case .photos:
                    PhonePhotoOverview(store: server.fileBrowserStore,
                                       onBrowse: { openProtectedSection(.photos) },
                                       onRefresh: server.refreshFileBrowserPhotos,
                                       canRefresh: server.hasActiveLanConnection,
                                       onPreview: server.previewFileBrowserEntry,
                                       onThumbnail: server.requestFileBrowserThumbnail)
                        .padding(EdgeInsets(top: 8, leading: contentInset, bottom: 0, trailing: contentInset))
                case .files:
                    SendFileView(
                        server: server,
                        presentation: presentation,
                        onBack: navigation.goBack,
                        historyOnly: true,
                        onBrowsePhone: {
                            if server.isBleOnlyConnection { showingFileBrowserLanNotice = true }
                            else { openProtectedSection(.files, embeddedFiles: true) }
                        },
                        onCompose: { panel = .sendFile },
                        onPreview: { panel = .transfer($0.id) },
                        panelFocus: $panelFocus
                    )
                }
            }
            .environment(\.floatingNavigationInset, floatingNavigationHeight + 20)
            .id(navigation.destination)
            .transition(reduceMotion ? .opacity : .opacity.combined(with: .offset(y: 5)))
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .clipped()

        }
        .overlay(alignment: .bottom) {
            LinearGradient(stops: [
                .init(color: SkeinLinkPalette.backdropBottom.opacity(0), location: 0),
                .init(color: SkeinLinkPalette.backdropBottom.opacity(0.22), location: 0.45),
                .init(color: SkeinLinkPalette.backdropBottom.opacity(0.72), location: 0.75),
                .init(color: SkeinLinkPalette.backdropBottom, location: 1)
            ], startPoint: .top, endPoint: .bottom)
            .frame(height: floatingNavigationHeight + 32)
            .allowsHitTesting(false)
            .accessibilityHidden(true)
        }
        .overlay(alignment: .bottom) {
            VStack(spacing: 0) {
                if navigation.destination != .home { FocusModeIndicator(store: server.focusMode) }
                PillNav(selected: selectedPill) { destination in
                    switch destination {
                    case .home: navigation.select(.home)
                    case .clipboard: navigation.select(.clipboard)
                    case .fileBrowser: navigation.select(.files)
                    case .photos:
                        if server.isBleOnlyConnection { showingFileBrowserLanNotice = true }
                        else { openProtectedSection(.photos, embeddedPhotos: true) }
                    case .more: navigation.select(.more)
                    }
                }
                .alert("Oops…", isPresented: $showingFileBrowserLanNotice) {
                    Button("Got it", role: .cancel) {}
                } message: {
                    Text("You're connected over Bluetooth right now. Connect over Wi-Fi or plug in a cable.")
                }
            }
            .background {
                GeometryReader { geometry in
                    Color.clear.preference(key: FloatingNavigationHeightKey.self, value: geometry.size.height)
                }
            }
        }
        .onPreferenceChange(FloatingNavigationHeightKey.self) { floatingNavigationHeight = $0 }
        .padding(.top, presentation == .popover ? 12 : 0)
        .frame(width: presentation == .window ? 560 : 400, height: presentation == .window ? 582 : 612)
        .blur(radius: showsHomeSheet && !reduceTransparency ? 7 : 0)
        .allowsHitTesting(!showsHomeSheet)
        .accessibilityHidden(showsHomeSheet)
        .animation(reduceMotion ? nil : .timingCurve(0.25, 0.1, 0.25, 1, duration: 0.18), value: showsHomeSheet)
        .overlay {
            if showsHomeSheet {
                    (colorScheme == .light ? SkeinLinkPalette.onSurface : SkeinLinkPalette.primaryActionLabel).opacity(0.313725)
                    .contentShape(Rectangle()).onTapGesture(perform: dismissCurrentSheet)
                    .accessibilityHidden(true).transition(.opacity)
                    .animation(reduceMotion ? nil : .timingCurve(0.25, 0.1, 0.25, 1, duration: 0.18), value: showsHomeSheet)
            }
            homeSheet
        }
        .overlay(alignment: .bottom) {
            if let clipboardFeedback {
                ClipboardFeedbackToast(text: clipboardFeedback)
                    .padding(.horizontal, 20).padding(.bottom, 79)
                    .transition(reduceMotion ? .opacity : .opacity.combined(with: .offset(y: 5)))
            }
        }
        .animation(reduceMotion ? nil : .easeOut(duration: 0.2), value: clipboardFeedback)
        .clipped()
        .environment(\.skeinLinkRedesignUI, true)
        .animation(reduceMotion ? nil : RedesignMotion.panel, value: homeSheetIdentity)
        .animation(reduceMotion ? nil : .easeInOut(duration: 0.2), value: hasConnection)
        .onChange(of: hasConnection) { connected in
            if connected { dismissConnectionInfo() }
            else if panel == .connection {
                panel = nil
                showingConnectionInfo = true
            }
        }
        .onChange(of: navigation.destination) { _ in dismissConnectionInfo(); panel = nil; dismissClipboardFeedback() }
        .onDisappear { showingConnectionInfo = false; panel = nil; dismissClipboardFeedback() }
        .alert("Hold on…", isPresented: $showingHotspotDismissNotice) {
            Button("Got it") { server.transportPriorityStore.dismissHotspotHint() }
        } message: {
            Text("You can turn the hotspot on in Settings")
        }
        .alert(item: $missingAndroidPermission) { section in
            Alert(
                title: Text("Access required"),
                message: Text(
                    String(
                        format: String(localized: "Allow access to %@ in Skein Link settings on your Android."),
                        section.title
                    )
                ),
                primaryButton: .default(Text("Open Settings")) {
                    server.openAndroidAppSettings()
                },
                secondaryButton: .cancel(Text("Got it"))
            )
        }
        .alert("Access required", isPresented: microphonePermissionAlert) {
            Button("Open Settings") {
                server.openAndroidAppSettings()
                server.androidMicrophoneError = nil
            }
            Button("Got it", role: .cancel) { server.androidMicrophoneError = nil }
        } message: {
            Text("Allow access to the microphone in Skein Link settings on your Android.")
        }
        .animation(reduceMotion ? nil : RedesignMotion.page, value: navigation.destination)
        .onAppear(perform: server.refreshNotificationPermission)
    }

    private var showsHomeSheet: Bool {
        panel != nil || (showingConnectionInfo && !hasConnection) || showingSendLink || server.remoteScanCard != nil || server.wifiSharePresentation != nil
    }

    private var homeSheetIdentity: String {
        if server.remoteScanCard != nil { return "scan-result" }
        if server.wifiSharePresentation != nil { return "wifi" }
        if showingSendLink { return "link" }
        if showingConnectionInfo && !hasConnection { return "offline" }
        return panel.map { String(describing: $0) } ?? "closed"
    }

    private func dismissCurrentSheet() {
        if server.remoteScanCard != nil { server.dismissRemoteScanCard() }
        else if server.wifiSharePresentation != nil { server.dismissWiFiShare() }
        else if showingSendLink { showingSendLink = false }
        else if showingConnectionInfo && !hasConnection { dismissConnectionInfo() }
        else { closePanel() }
    }

    @ViewBuilder private var homeSheet: some View {
        Group {
            if let card = server.remoteScanCard {
                RedesignPanel(title: uiString("Scan with Android"), onClose: server.dismissRemoteScanCard) {
                    RemoteScanResultSheet(card: card, onInsert: server.insertRemoteScanValue,
                                          onCopy: server.copyRemoteScanValue, onOpen: server.openRemoteScanLink,
                                          onClose: server.dismissRemoteScanCard, embedded: true).id(card.id)
                }
            } else if let wifi = server.wifiSharePresentation {
                RedesignPanel(title: uiString("Share Wi-Fi"), onClose: server.dismissWiFiShare) {
                    WiFiShareSheet(presentation: wifi, onRetry: server.prepareWiFiShare,
                                   onClose: server.dismissWiFiShare, embedded: true)
                }
            } else if showingSendLink {
                RedesignPanel(title: uiString("Send link"), focusCloseOnAppear: false,
                              onClose: { showingSendLink = false }) { sendLinkContent }
            } else if showingConnectionInfo && !hasConnection {
                ConnectionInfoOverlay(server: server, onDismiss: dismissConnectionInfo, embeddedInHomeSheet: true)
            } else if let panel {
                RedesignPanel(title: panelTitle(panel),
                              titleLineLimit: { if case .transfer = panel { return 2 }; return nil }(),
                              focusCloseOnAppear: ![.tools, .settings, .call, .focus].contains(panel),
                              onClose: closePanel) { panelContent(panel) }.id(panel)
            }
        }
        .transition(reduceMotion ? .opacity : .opacity.combined(with: .offset(y: 18)))
    }

    private func uiString(_ key: String) -> String {
        String(localized: String.LocalizationValue(key), bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
    }

    private var sendLinkContent: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text(String(format: uiString("The page will open on %@."), server.androidDeviceName))
                .font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).lineSpacing(4).skeinLinkHeadingInset()
            RedesignTextField(label: "Link", placeholder: "https://example.com", text: $linkToSend, onSubmit: sendEnteredLink)
            if let sendLinkError {
                Text(sendLinkError).font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.dangerInk)
                    .fixedSize(horizontal: false, vertical: true).accessibilityAddTraits(.updatesFrequently)
            }
            RedesignActionButton(title: "Open on Android", primary: true, action: sendEnteredLink)
                .disabled(linkToSend.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
        }
    }

    private var microphonePermissionAlert: Binding<Bool> {
        Binding(
            get: { server.androidMicrophoneError == "permission_required" },
            set: { shown in if !shown { server.androidMicrophoneError = nil } }
        )
    }

    private func openProtectedSection(_ section: ProtectedAndroidSection, embeddedPhotos: Bool = false, embeddedFiles: Bool = false, embeddedContacts: Bool = false) {
        server.requestAndroidDataPermissions { permissions in
            guard let permissions else { return }
            let granted = switch section {
            case .files: permissions.files
            case .photos: permissions.photos
            case .contacts: permissions.contacts
            }
            guard granted else {
                missingAndroidPermission = section
                return
            }
            switch section {
            case .files:
                if embeddedFiles {
                    panel = .phoneFiles
                    server.resetFileBrowserToRoot()
                } else {
                    (NSApp.delegate as? AppDelegate)?.openFileBrowserWindow()
                }
            case .photos:
                if embeddedPhotos {
                    navigation.select(.photos)
                    server.openFileBrowserPhotos()
                } else {
                    (NSApp.delegate as? AppDelegate)?.openPhotoBrowserWindow()
                }
            case .contacts:
                if embeddedContacts {
                    panel = .contacts
                    server.requestContacts()
                } else {
                    (NSApp.delegate as? AppDelegate)?.openPersonalDataWindow(section: .contacts)
                }
            }
        }
    }

    private var selectedPill: PillNavDestination {
        switch navigation.destination {
        case .home: .home
        case .clipboard: .clipboard
        case .files: .fileBrowser
        case .photos: .photos
        case .settings, .notifications, .more: .more
        }
    }

    private func closePanel() {
        let previous = panel
        panel = nil
        if previous == .call, navigation.destination == .more { panelFocus = .contacts }
        else { panelFocus = previous == .call || previous == .connection ? .device : previous }
    }

    private func showClipboardFeedback(_ text: String) {
        clipboardFeedbackTask?.cancel()
        clipboardFeedback = text
        clipboardFeedbackTask = Task { @MainActor in
            do { try await Task.sleep(nanoseconds: 2_600_000_000) }
            catch { return }
            clipboardFeedback = nil
            clipboardFeedbackTask = nil
        }
    }

    private func dismissClipboardFeedback() {
        clipboardFeedbackTask?.cancel()
        clipboardFeedbackTask = nil
        clipboardFeedback = nil
    }

    private func panelTitle(_ panel: HomePanel) -> String {
        switch panel {
        case .tools: String(localized: "Tools", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
        case .focus: uiString("Time for Focus")
        case .device: server.androidDeviceName
        case .sync: String(localized: "Synchronization", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
        case .sendFile: uiString("Send files")
        case .settings: String(localized: "Settings", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
        case .call: uiString("Call from Android")
        case .connection: uiString("Connection information")
        case .notifications: uiString("Notification settings")
        case .contacts: uiString("Contacts")
        case .music: uiString("Music")
        case .phoneFiles: uiString("Files on Android")
        case .transfer(let id): transfers.items.first(where: { $0.id == id })?.fileName ?? uiString("Files")
        }
    }

    @ViewBuilder
    private func panelContent(_ panel: HomePanel) -> some View {
        switch panel {
        case .focus:
            FocusDurationPanel(store: server.focusMode, onClose: closePanel)
        case .tools:
            toolsContent
        case .device:
            phoneContent
        case .sync:
            QuickSyncPanel(server: server, calendar: calendarSync, reminders: server.reminderSync,
                           focus: server.focusMode,
                           onSettings: { settingsNavigation.selectedTab = .sync; self.panel = .settings },
                           onNotifications: { self.panel = .notifications },
                           onStopFocus: { server.focusMode.stop(); closePanel() })
        case .sendFile:
            FileSendPanel(server: server, onSent: closePanel)
        case .phoneFiles:
            PhoneFilesPanel(store: server.fileBrowserStore,
                            onOpen: server.openFileBrowserDirectory,
                            onPreview: server.previewFileBrowserEntry,
                            onBack: server.fileBrowserBack,
                            onReload: server.reloadFileBrowser,
                            onLoadMore: server.loadMoreFileBrowser,
                            onFullBrowser: {
                                closePanel()
                                (NSApp.delegate as? AppDelegate)?.openFileBrowserWindow()
                            })
        case .transfer(let id):
            if let item = transfers.items.first(where: { $0.id == id }) {
                FileHistoryDetailPanel(item: item,
                                       onPause: { server.pauseFileTransfer(id) },
                                       onResume: { server.resumeFileTransfer(id) },
                                       onCancel: { server.cancelFileTransfer(id) })
            } else {
                SkeinLinkEmptyState(symbol: "doc", title: "File no longer in history",
                                   detail: "Choose another file from the list.")
            }
        case .settings:
            SettingsView(server: server, navigation: settingsNavigation,
                         languageStore: languageStore, themeStore: themeStore,
                         presentation: .popover, embeddedInPanel: true,
                         startAtOverview: settingsNavigation.selectedTab == .general)
        case .call:
            VStack(alignment: .leading, spacing: 16) {
                Text(String(format: uiString("The call will be made on %@."), server.androidDeviceName))
                    .font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).lineSpacing(4).skeinLinkHeadingInset()
                RedesignTextField(
                    label: "Number", placeholder: PhoneNumberInput.placeholder, text: $callNumber, onSubmit: placeEnteredCall
                ) { focused in
                    PhoneNumberInput.focusChanged(focused, text: $callNumber)
                }
                .phoneNumberMask($callNumber)
                RedesignActionButton(title: "Call", primary: true, action: placeEnteredCall)
                    .disabled(!hasConnection || !PhoneNumberInput.hasNumber(callNumber))
            }
        case .connection:
            if let transport = presentedTransportId {
                VStack(alignment: .leading, spacing: 16) {
                    Text(String(format: uiString("%@ is available. Clipboard and tools are ready."), server.androidDeviceName))
                        .font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                        .lineSpacing(4).fixedSize(horizontal: false, vertical: true).skeinLinkHeadingInset()
                    VStack(alignment: .leading, spacing: 6) {
                        Text(String(format: uiString("Active channel: %@"), TransportPriority.displayName(for: transport)))
                            .font(.system(size: 14, weight: .semibold))
                        Text(LocalizedStringKey(transport == TransportPriority.ble
                             ? "Pairing is saved. This channel supports text and notifications; files and screens require a data channel."
                             : "Pairing is saved. This channel supports files, PDF and screen streaming."))
                            .font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).lineSpacing(4)
                    }
                    .padding(14).frame(maxWidth: .infinity, alignment: .leading).skeinLinkRowSurface(cornerRadius: 12)
                }
            }
        case .music:
            if let music = server.musicState { musicControls(music) }
            else { SkeinLinkLoadingState(title: "Waiting for music…").frame(height: 315) }
        case .notifications:
            NotificationsPickerView(store: server.notificationMirrorStore,
                                    notificationsEnabled: $server.notificationsEnabled,
                                    suppressDuringAndroidDoNotDisturb: $server.suppressNotificationsDuringAndroidDoNotDisturb,
                                    androidDeviceName: server.androidDeviceName,
                                    permissionRequired: server.macNotificationPermissionRequired,
                                    presentation: presentation, embeddedInSettings: true, embeddedInHomeSheet: true,
                                    onRefreshPermission: server.refreshNotificationPermission, onBack: closePanel)
        case .contacts:
            MoreContactsPanel(store: server.personalDataStore, connected: hasConnection,
                              onCall: { number in callNumber = number; self.panel = .call },
                              onEditor: {
                                  closePanel()
                                  openProtectedSection(.contacts)
                              })
        }
    }

    private func placeEnteredCall() {
        guard hasConnection, PhoneNumberInput.hasNumber(callNumber) else { return }
        server.placeCall(to: callNumber.trimmingCharacters(in: .whitespacesAndNewlines))
        closePanel()
    }

    private var presentedTransportId: String? {
        server.activeTransportId ?? (server.bleConnectionState == .connected ? TransportPriority.ble : nil)
    }

    private var phoneContent: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(statusText + (server.peerBatteryLevel.map { " · " + String(format: uiString("battery %lld%%"), Int64($0)) } ?? ""))
                .font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).lineSpacing(4).skeinLinkHeadingInset()
                .padding(.bottom, 4)
            RedesignList {
                RedesignRow(symbol: server.isFindingPhone ? "stop.fill" : "iphone.radiowaves.left.and.right",
                            title: server.isFindingPhone ? "Stop Android search" : "Find Android",
                            detail: server.isFindingPhone ? "Android is ringing" : "Play a sound on your Android",
                            action: server.toggleFindPhone)
                .disabled(!server.canFindPhone)
                Divider().opacity(0.2)
                RedesignRow(symbol: "phone", title: "Call", detail: "Dial a number on your Android") {
                callNumber = ""; panel = .call
                }.disabled(!hasConnection)
                Divider().opacity(0.2)
                phoneModeRow("Android sound", detail: "Calls and notifications", symbol: "speaker.wave.2",
                             value: Binding(
                get: { server.androidRingerMode == "normal" },
                set: { server.setAndroidPhoneMode("ringer", value: $0 ? "normal" : "vibrate") }
                ))
                .disabled(!hasConnection || server.androidRingerMode == nil)
                Divider().opacity(0.2)
                phoneModeRow("Do Not Disturb", detail: "Android mode", symbol: "moon",
                             value: Binding(
                get: { server.androidDoNotDisturbActive == true },
                set: { server.setAndroidPhoneMode("dnd", value: $0 ? "on" : "off") }
                ))
                .disabled(!hasConnection || server.androidNotificationPolicyAccess != true || server.androidDoNotDisturbActive == nil)
                .help(server.androidNotificationPolicyAccess == true
                  ? String(localized: "Android Do Not Disturb")
                  : String(localized: "Allow Do Not Disturb access in Skein Link settings on Android"))
            }
            Button {
                if hasConnection { panel = .connection }
                else { closePanel(); showingConnectionInfo = true }
            } label: {
                Text("Connection information").font(.system(size: 12, weight: .medium))
                    .frame(maxWidth: .infinity, minHeight: 40)
                    .skeinLinkRowSurface(cornerRadius: 10)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
        }
        .font(.system(size: 12))
    }

    private func phoneModeRow(_ title: LocalizedStringKey, detail: LocalizedStringKey,
                              symbol: String, value: Binding<Bool>) -> some View {
        HStack(spacing: 11) {
            Image(systemName: symbol).font(.system(size: 18)).frame(width: 22)
            VStack(alignment: .leading, spacing: 4) {
                Text(title).font(.system(size: 12, weight: .semibold))
                Text(detail).font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                    .fixedSize(horizontal: false, vertical: true)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            Toggle(title, isOn: value).labelsHidden().toggleStyle(RedesignToggleStyle(showsLabel: false))
                .fixedSize()
        }
        .padding(13).frame(minHeight: 58)
    }

    private var toolsContent: some View {
        VStack(alignment: .leading, spacing: 2) {
            RedesignSearchField(title: "Find a tool…", query: $toolQuery).padding(.bottom, 15)
            if matchesTool("Focus", detail: "Pause notifications, codes and clipboard") {
                toolGroup("Concentrate")
                RedesignToolRow(symbol: "moon", title: "Focus", detail: "Pause notifications, codes and clipboard") { panel = .focus }
            }
            let matching = bottomActions.filter { matchesTool($0.label, detail: $0.detail) }
            let sendMatches = matchesTool("Send File", detail: "From Mac to Android")
            if !matching.isEmpty || sendMatches {
                toolGroup("Send and receive")
                ForEach(matching.filter { $0.id == "document-scan" }) { action in
                    RedesignToolRow(symbol: action.symbol, title: action.label, detail: action.detail,
                                    busy: action.isLoading, action: { closePanel(); action.action() }).disabled(!action.isEnabled)
                }
                if sendMatches {
                    RedesignToolRow(symbol: "paperplane", title: "Send File", detail: "From Mac to Android") {
                        panel = .sendFile
                    }.disabled(!server.isPaired)
                }
                ForEach(matching.filter { $0.id != "document-scan" }) { action in
                    RedesignToolRow(symbol: action.symbol, title: action.label, detail: action.detail,
                                    busy: action.isLoading, action: action.action).disabled(!action.isEnabled)
                }
            }
            if matchesTool("Screen Streaming", detail: "Android → Mac or Mac → Android") || matchesTool("Android microphone", detail: "Use Android as a Mac microphone") {
                toolGroup("Screen and sound")
                if matchesTool("Screen Streaming", detail: "Android → Mac or Mac → Android") {
                    RedesignToolRow(symbol: "display", title: "Screen Streaming", detail: "Android → Mac or Mac → Android") {
                        closePanel()
                        openStreaming()
                    }.disabled(!hasConnection)
                }
                if matchesTool("Android microphone", detail: "Use Android as a Mac microphone") {
                    ToolMicrophoneControl(server: server, installer: server.androidMicrophoneDriverInstaller)
                }
            }
            if !toolQuery.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && matching.isEmpty && !sendMatches &&
                !matchesTool("Focus", detail: "Pause notifications, codes and clipboard") &&
                !matchesTool("Screen Streaming", detail: "Android → Mac or Mac → Android") &&
                !matchesTool("Android microphone", detail: "Use Android as a Mac microphone") {
                VStack(alignment: .leading, spacing: 14) {
                    Text("No tool found. Try document or screen.").font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
                    RedesignActionButton(title: "Show all tools") { toolQuery = "" }
                }.padding(.vertical, 20)
            }
        }
    }

    private func matchesTool(_ title: String, detail: String = "") -> Bool {
        let query = toolQuery.trimmingCharacters(in: .whitespacesAndNewlines)
        return query.isEmpty || (String(localized: String.LocalizationValue(title), bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale) + " " +
                                String(localized: String.LocalizationValue(detail), bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale))
            .localizedCaseInsensitiveContains(query)
    }

    private func toolGroup(_ title: LocalizedStringKey) -> some View {
        Text(title).font(.system(size: 10)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
            .padding(.top, 15).padding(.bottom, 6).accessibilityAddTraits(.isHeader).skeinLinkHeadingInset()
    }

    private var moreContent: some View {
        VStack(alignment: .leading, spacing: 0) {
            RedesignPageHeader(title: "More") { EmptyView() }
            RedesignPageDescription(text: "Communication, settings and useful tools.")
            RedesignList(cornerRadius: 14) {
                RedesignRow(symbol: "iphone", title: "Your Android", detail: server.androidDeviceName, detailFontSize: 10) {
                    panel = .device
                }.focused($panelFocus, equals: .device)
                Divider().opacity(0.2)
                RedesignRow(symbol: "square.grid.2x2", title: "Tools", detail: "Everything Skein Link can do", detailFontSize: 10) {
                    toolQuery = ""; panel = .tools
                }.focused($panelFocus, equals: .tools)
                Divider().opacity(0.2)
                RedesignRow(symbol: "person.2", title: "Contacts", detail: "Android contacts", detailFontSize: 10) {
                    openProtectedSection(.contacts, embeddedContacts: true)
                }.focused($panelFocus, equals: .contacts)
                Divider().opacity(0.2)
                RedesignRow(symbol: "message", title: "Messages", detail: "Communicate from Mac", detailFontSize: 10) {
                    (NSApp.delegate as? AppDelegate)?.openPersonalDataWindow(section: .messages)
                }
                Divider().opacity(0.2)
                RedesignRow(symbol: "bell", title: "Notifications", detail: "Notification settings", detailFontSize: 10) { panel = .notifications }
                    .focused($panelFocus, equals: .notifications)
                Divider().opacity(0.2)
                RedesignRow(symbol: "arrow.triangle.2.circlepath", title: "Synchronization", detail: "Clipboard, notifications and calendar", detailFontSize: 10) {
                    panel = .sync
                }.focused($panelFocus, equals: .sync)
                Divider().opacity(0.2)
                RedesignRow(symbol: "gearshape", title: "Settings", detail: "Connection and synchronization", detailFontSize: 10) {
                    settingsNavigation.selectedTab = .general; panel = .settings
                }.focused($panelFocus, equals: .settings)
            }
        }
    }

    private var contentInset: CGFloat { presentation == .window ? 22 : 18 }

    private var appHeader: some View {
        HStack(spacing: 10) {
                BrandMark(size: 28)
                Text("Skein Link").font(.system(size: 14, weight: .semibold))
                Spacer()
                Button { settingsNavigation.selectedTab = .general; panel = .settings } label: {
                    Image(systemName: "gearshape").font(.system(size: 16)).frame(width: 38, height: 38)
                        .background(SkeinLinkPalette.surfaceFill, in: RoundedRectangle(cornerRadius: 11))
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 11))
                .accessibilityLabel(Text("Settings"))
                .focused($panelFocus, equals: .settings)
        }
        .padding(.horizontal, 22)
        .frame(height: 55)
        .foregroundStyle(SkeinLinkPalette.onSurface)
    }

    private var mainContent: some View {
        VStack(alignment: .leading, spacing: 0) {
            deviceCard
            HomeRedesignSections(
                server: server, focus: server.focusMode, document: server.documentScanStore,
                transfers: server.fileTransferStore, calendar: calendarSync, actions: quickActions,
                onTools: { toolQuery = ""; panel = .tools },
                onFocusDuration: { panel = .focus }, onSync: { panel = .sync }, panelFocus: $panelFocus
            )
            if anyMirrorActive {
                VStack(alignment: .leading, spacing: 10) {
                    HStack(spacing: 10) {
                        Image(systemName: "display").font(.system(size: 22))
                        Button(action: openStreaming) {
                            VStack(alignment: .leading, spacing: 4) {
                                Text("Screen Streaming").font(.system(size: 12, weight: .semibold))
                                Text("Open streaming controls").font(.system(size: 10)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                            }.frame(maxWidth: .infinity, alignment: .leading).padding(6)
                        }.buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                        Button {
                            if mirrorSession.state == .streaming { server.stopScreenMirror() }
                            else { server.stopMacScreenMirror() }
                        } label: {
                            Image(systemName: "stop.fill").font(.system(size: 12)).frame(width: 32, height: 32)
                        }.buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                            .accessibilityLabel(Text("Stop streaming"))
                    }
                }.padding(12).skeinLinkRowSurface(cornerRadius: 15).padding(.top, 12)
            }
            if server.androidMicrophoneEnabled {
                ToolMicrophoneControl(server: server, installer: server.androidMicrophoneDriverInstaller)
                    .skeinLinkRowSurface(cornerRadius: 15)
                    .padding(.top, 12)
            }
            if server.isRemoteScanPending {
                VStack(alignment: .leading, spacing: 10) {
                    HStack(spacing: 10) {
                        Image(systemName: "barcode.viewfinder").font(.system(size: 22))
                        VStack(alignment: .leading, spacing: 4) {
                            Text("Waiting for a code from your Android").font(.system(size: 12, weight: .semibold))
                            Text("QR code, barcode, or NFC tag").font(.system(size: 10)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                        }.frame(maxWidth: .infinity, alignment: .leading)
                        Button(action: server.cancelRemoteScan) {
                            Image(systemName: "xmark").font(.system(size: 13)).frame(width: 32, height: 32)
                        }
                        .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                        .accessibilityLabel(Text("Cancel waiting for code"))
                        .accessibilityIdentifier("remote-scan-cancel")
                    }
                    Text("A QR code, barcode or NFC result will appear here.").font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                }.padding(12).frame(maxWidth: .infinity, alignment: .leading).skeinLinkRowSurface(cornerRadius: 15)
                    .padding(.top, 12)
            }
            if server.shouldShowAndroidMusicWidget, let music = server.musicState {
                musicCard(music).padding(.top, 12).transition(.opacity)
            }
            if !hasConnection && !hasVisibleTask && !server.shouldShowAndroidMusicWidget {
                HStack(spacing: 10) {
                    Image(systemName: "info.circle").font(.system(size: 17))
                    Text("Android is unavailable. Check the connection.").font(.system(size: 10))
                    Spacer(minLength: 0)
                    Button { showingConnectionInfo = true } label: {
                        Text("Details").font(.system(size: 10)).padding(7)
                    }.buttonStyle(RedesignButtonStyle(cornerRadius: 8))
                }.foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).frame(minHeight: 41)
                    .padding(.top, 12)
            }
            HotspotHintSlot(hotspot: server.hotspotCoordinator, priorityStore: server.transportPriorityStore,
                            activeTransportId: server.activeTransportId,
                            onTurnOn: { server.startHotspotSession() },
                            onDismiss: { showingHotspotDismissNotice = true }, topSpacing: 12)
            if let release = updates.available {
                AppUpdateBanner(release: release).padding(.top, 12).transition(.opacity)
            }
        }
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .animation(reduceMotion ? nil : RedesignMotion.page, value: server.shouldShowAndroidMusicWidget)
        .animation(reduceMotion ? nil : RedesignMotion.page, value: updates.available)
    }

    private var hasVisibleTask: Bool {
        document.phase != .idle || transfers.items.contains { $0.state.isUnfinished } || server.isRemoteScanPending || anyMirrorActive
    }

    private var deviceCard: some View {
        HStack(spacing: 10) {
            Button { panel = .device } label: {
                HStack(spacing: 14) {
                    Image(systemName: "iphone").font(.system(size: 35, weight: .light))
                        .frame(width: 56, height: 56)
                        .background(LinearGradient(colors: [SkeinLinkBrand.gradientStart.opacity(0.1333), SkeinLinkBrand.gradientEnd.opacity(0.1333)], startPoint: .topLeading, endPoint: .bottomTrailing), in: RoundedRectangle(cornerRadius: 20))
                    VStack(alignment: .leading, spacing: 8) {
                        Text(server.androidDeviceName)
                            .font(.system(size: presentation == .window ? 21 : 19, weight: .semibold))
                            .lineLimit(2).truncationMode(.tail)
                        HStack(spacing: 6) {
                            RedesignConnectionDot(connected: hasConnection, focus: server.focusMode)
                            Text(statusText).font(.system(size: 11)).foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    Image(systemName: "chevron.right")
                        .font(.system(size: 11, weight: .medium))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.45))
                        .accessibilityHidden(true)
                }
                .padding(.horizontal, 8)
                .padding(.vertical, 7)
                .frame(maxWidth: .infinity, minHeight: 70, alignment: .leading)
            }
            .buttonStyle(RedesignButtonStyle(cornerRadius: 24, highlightBehindContent: true))
            .focused($panelFocus, equals: .device)
            .accessibilityLabel(server.androidDeviceName)
            if hasConnection, let level = server.peerBatteryLevel {
                PeerBatteryIcon(level: level, charging: server.peerBatteryCharging == true)
                    .fixedSize()
            } else if !hasConnection {
                Button { showingConnectionInfo = true } label: {
                    Image(systemName: "info.circle").frame(width: 28, height: 30)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 8))
                .accessibilityLabel(Text("Why isn't there a connection?"))
                .accessibilityIdentifier("connection-info-button")
            }
        }
        .padding(.top, 3)
        .padding(.bottom, hasVisibleTask ? 12 : 18)
        .frame(minHeight: hasVisibleTask ? 70 : 87)
    }

    private func musicCard(_ music: MusicState) -> some View {
        HStack(spacing: 4) {
            Button { panel = .music } label: {
                HStack(spacing: 10) {
                    Group {
                        if let artwork = NSImage(data: music.artworkJpeg) { Image(nsImage: artwork).resizable().scaledToFill() }
                        else { Image(systemName: "music.note").font(.system(size: 17)).frame(maxWidth: .infinity, maxHeight: .infinity) }
                    }.frame(width: 34, height: 34).background(SkeinLinkPalette.surfaceFill).clipShape(RoundedRectangle(cornerRadius: 9))
                    VStack(alignment: .leading, spacing: 4) {
                        Text(music.title).font(.system(size: 12, weight: .semibold)).lineLimit(1)
                        Text(music.artist.isEmpty ? music.appName : music.artist).font(.system(size: 10)).foregroundStyle(.secondary).lineLimit(1)
                    }.frame(maxWidth: .infinity, alignment: .leading)
                }.padding(.vertical, 7).padding(.horizontal, 6)
            }.buttonStyle(RedesignButtonStyle(cornerRadius: 16, highlightBehindContent: true))
                .help("Playback controls")
                .focused($panelFocus, equals: .music)
            musicButton("backward.end.fill", help: "Previous track", enabled: music.canSkipPrevious, size: 26) {
                server.controlAndroidMusic("previous")
            }
            musicButton(music.isPlaying ? "pause.fill" : "play.fill", help: music.isPlaying ? "Pause" : "Play", enabled: music.canPlayPause, size: 26) {
                server.controlAndroidMusic(music.isPlaying ? "pause" : "play")
            }
            musicButton("forward.end.fill", help: "Next track", enabled: music.canSkipNext, size: 26) {
                server.controlAndroidMusic("next")
            }
            musicButton("slider.horizontal.3", help: "Playback controls", enabled: true) { panel = .music }
            Button(action: server.dismissAndroidMusicWidget) {
                Image(systemName: "xmark").font(.system(size: 12)).frame(width: 31, height: 33)
            }.buttonStyle(RedesignButtonStyle(cornerRadius: 9)).accessibilityLabel(Text("Hide music controls"))
        }.frame(minHeight: 41)
    }

    private func musicControls(_ music: MusicState) -> some View {
        VStack(spacing: 18) {
            HStack(spacing: 14) {
                Group {
                    if let artwork = NSImage(data: music.artworkJpeg) {
                        Image(nsImage: artwork).resizable().scaledToFill()
                    } else {
                        Image(systemName: "music.note").font(.system(size: 23, weight: .medium))
                            .frame(maxWidth: .infinity, maxHeight: .infinity)
                            .background(SkeinLinkPalette.surfaceFill)
                    }
                }
                .frame(width: 60, height: 60)
                .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
                .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 5) {
                    Text(music.title).font(.system(size: 16, weight: .semibold)).lineLimit(2)
                    Text(music.artist.isEmpty ? music.appName : music.artist)
                        .font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).lineLimit(2)
                }.frame(maxWidth: .infinity, alignment: .leading)
            }.frame(height: 72)
            Group {
                if music.durationMs > 0 { musicSeekRow(music) }
                else { Text("Live playback").font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)) }
            }.frame(height: 24)
            HStack(spacing: 15) {
                Spacer(minLength: 0)
                if music.canDislike {
                    musicButton(music.isDisliked ? "hand.thumbsdown.fill" : "hand.thumbsdown",
                                help: "Dislike", enabled: true, selected: music.isDisliked) {
                        server.controlAndroidMusic("dislike")
                    }
                } else { Color.clear.frame(width: 30, height: 30).accessibilityHidden(true) }
                musicButton("backward.end.fill", help: "Previous track", enabled: music.canSkipPrevious) {
                    server.controlAndroidMusic("previous")
                }
                musicButton(music.isPlaying ? "pause.fill" : "play.fill",
                            help: music.isPlaying ? "Pause" : "Play", enabled: music.canPlayPause,
                            size: 44, prominent: true) {
                    server.controlAndroidMusic(music.isPlaying ? "pause" : "play")
                }
                musicButton("forward.end.fill", help: "Next track", enabled: music.canSkipNext) {
                    server.controlAndroidMusic("next")
                }
                if music.canLike {
                    musicButton(music.isLiked ? "hand.thumbsup.fill" : "hand.thumbsup",
                                help: "Like", enabled: true, selected: music.isLiked) {
                        server.controlAndroidMusic("like")
                    }
                } else { Color.clear.frame(width: 30, height: 30).accessibilityHidden(true) }
                Spacer(minLength: 0)
            }.frame(height: 44)
            VStack(spacing: 12) {
                Divider().opacity(0.2)
                if music.canSetVolume, music.volumeMax > music.volumeMin {
                    VStack(alignment: .leading, spacing: 8) {
                        Text("Android volume").font(.system(size: 11, weight: .medium))
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
                        HStack(spacing: 12) {
                            Image(systemName: "speaker.fill").font(.system(size: 13)).frame(width: 20)
                                .accessibilityHidden(true)
                            Slider(
                                value: Binding(
                                    get: { phoneVolumeLevel(music, at: Date()) },
                                    set: {
                                        volumePreview = MusicSliderPreview(
                                            trackKey: musicTrackKey(music), value: $0, expiresAt: .distantFuture
                                        )
                                    }
                                ),
                                in: Double(music.volumeMin)...Double(music.volumeMax), step: 1,
                                onEditingChanged: { editing in
                                    isChangingPhoneVolume = editing
                                    if !editing, let preview = volumePreview,
                                       preview.trackKey == musicTrackKey(music) {
                                        let target = Int(preview.value.rounded())
                                        volumePreview = MusicSliderPreview(
                                            trackKey: preview.trackKey, value: Double(target),
                                            expiresAt: Date().addingTimeInterval(3)
                                        )
                                        server.controlAndroidMusic("volume", volumeLevel: target)
                                    }
                                }
                            )
                            .controlSize(.small)
                            .frame(maxWidth: .infinity)
                            .accessibilityLabel(Text("Android volume"))
                            Image(systemName: "speaker.wave.3.fill").font(.system(size: 13)).frame(width: 20)
                                .accessibilityHidden(true)
                        }
                    }
                } else {
                    Text("Volume control is unavailable in this player.")
                        .font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                }
            }.frame(height: 62, alignment: .top)
            RedesignActionButton(title: "Hide music controls") {
                server.dismissAndroidMusicWidget()
                closePanel()
            }
        }
        .frame(height: 315, alignment: .top)
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .tint(SkeinLinkPalette.brandInk)
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Android music")
    }

    private func musicSeekRow(_ music: MusicState) -> some View {
        HStack(spacing: 6) {
            TimelineView(.periodic(from: .now, by: 1)) { timeline in
                let position = musicSliderValue(
                    seekPreview, music: music, actual: Double(musicElapsed(music, at: timeline.date)),
                    tolerance: 1_500, editing: isSeekingMusic, at: timeline.date
                )
                Text(musicTime(Int64(position)))
                    .frame(width: 38, alignment: .leading)
            }
            if music.canSeekTo {
                Slider(
                    value: Binding(
                        get: {
                            musicSliderValue(
                                seekPreview, music: music, actual: Double(musicElapsed(music, at: Date())),
                                tolerance: 1_500, editing: isSeekingMusic, at: Date()
                            )
                        },
                        set: {
                            seekPreview = MusicSliderPreview(
                                trackKey: musicTrackKey(music), value: $0, expiresAt: .distantFuture
                            )
                        }
                    ),
                    in: 0...Double(music.durationMs),
                    onEditingChanged: { editing in
                        isSeekingMusic = editing
                        if !editing, let preview = seekPreview,
                           preview.trackKey == musicTrackKey(music) {
                            let target = Int64(preview.value.rounded())
                            seekPreview = MusicSliderPreview(
                                trackKey: preview.trackKey, value: Double(target),
                                expiresAt: Date().addingTimeInterval(3)
                            )
                            server.controlAndroidMusic("seek", positionMs: target)
                        }
                    }
                )
                .controlSize(.mini)
                .accessibilityLabel(Text("Playback position"))
            } else {
                TimelineView(.periodic(from: .now, by: 1)) { timeline in
                    ProgressView(value: Double(musicElapsed(music, at: timeline.date)), total: Double(music.durationMs))
                        .controlSize(.mini)
                }
            }
            Text(musicTime(music.durationMs)).frame(width: 38, alignment: .trailing)
        }
        .font(.system(size: 10.5, weight: .medium).monospacedDigit())
        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.7))
    }

    private var ringerSymbol: String {
        switch server.androidRingerMode {
        case "normal": "speaker.wave.2.fill"
        case "vibrate": "iphone.radiowaves.left.and.right"
        default: "speaker.slash.fill"
        }
    }

    private func musicButton(
        _ symbol: String,
        help: String,
        enabled: Bool,
        selected: Bool = false,
        size: CGFloat = 30,
        prominent: Bool = false,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: prominent ? 18 : 13, weight: .semibold))
                .frame(width: size, height: size)
                .contentShape(Circle())
                .background(Circle().fill(SkeinLinkPalette.surfaceFill.opacity(prominent ? 1 : 0)))
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: size / 2))
        .foregroundStyle(selected ? SkeinLinkPalette.brandInk : SkeinLinkPalette.onSurface.opacity(enabled ? 0.95 : 0.35))
        .disabled(!enabled)
        .help(LocalizedStringKey(help))
        .accessibilityLabel(LocalizedStringKey(help))
    }

    private func musicElapsed(_ music: MusicState, at date: Date) -> Int64 {
        let receivedAt = server.musicStateReceivedAt ?? date
        let advance = music.isPlaying ? max(0, Int64(date.timeIntervalSince(receivedAt) * 1_000)) : 0
        return min(music.durationMs, max(0, music.positionMs + advance))
    }

    private func musicTrackKey(_ music: MusicState) -> String {
        "\(music.sessionId):\(music.title):\(music.artist):\(music.durationMs)"
    }

    private func musicSliderValue(
        _ preview: MusicSliderPreview?, music: MusicState, actual: Double,
        tolerance: Double, editing: Bool, at date: Date
    ) -> Double {
        guard let preview, preview.trackKey == musicTrackKey(music),
              editing || (preview.expiresAt > date && abs(actual - preview.value) > tolerance) else {
            return actual
        }
        return preview.value
    }

    private func phoneVolumeLevel(_ music: MusicState, at date: Date) -> Double {
        let level = musicSliderValue(
            volumePreview, music: music, actual: Double(music.volumeLevel),
            tolerance: 0.5, editing: isChangingPhoneVolume, at: date
        )
        return min(Double(music.volumeMax), max(Double(music.volumeMin), level))
    }

    private func musicTime(_ milliseconds: Int64) -> String {
        let seconds = max(0, milliseconds / 1_000)
        if seconds >= 3_600 {
            return String(format: "%d:%02d:%02d", seconds / 3_600, (seconds / 60) % 60, seconds % 60)
        }
        return String(format: "%d:%02d", seconds / 60, seconds % 60)
    }

    private var statusText: String {
        if let transport = presentedTransportId {
            return connectedStatus(transport: TransportPriority.displayName(for: transport))
        }
        if server.bleConnectionState == .connecting || server.bleConnectionState == .handshaking
            || server.bleConnectionState == .scanning || server.bleConnectionState == .disconnecting {
            return String(localized: "Connecting…", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
        }
        return String(localized: "Disconnected", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
    }

    private var canScanDocument: Bool {
        hasConnection && !server.isRemoteScanPending && !server.documentScanStore.isActive
    }

    private var hasConnection: Bool {
        server.activeTransportId != nil || server.bleConnectionState == .connected
    }

    private func dismissConnectionInfo() {
        withAnimation(.easeInOut(duration: 0.2)) { showingConnectionInfo = false }
    }

    private func connectedStatus(transport: String) -> String {
        let connected = String(localized: "Connected", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
        return "\(connected) · \(transport)"
    }

    private var ringState: ConnectionRingState {
        if server.activeTransportId != nil || server.bleConnectionState == .connected {
            return .connected
        }
        if server.bleConnectionState == .connecting || server.bleConnectionState == .handshaking
            || server.bleConnectionState == .scanning || server.bleConnectionState == .disconnecting {
            return .connecting
        }
        return .disconnected
    }

    private var quickActions: [HomeQuickAction] {
        [
            HomeQuickAction(id: "send-files", symbol: "paperplane", label: "Send File",
                            detail: "From Mac to Android", isEnabled: server.isPaired) {
                panel = .sendFile
            },
            HomeQuickAction(id: "document-scan", symbol: "doc.viewfinder", label: "Scan",
                            detail: "Document as PDF on Mac",
                            isEnabled: canScanDocument,
                            action: { closePanel(); server.requestDocumentScan() }),
        ]
    }

    private func openStreaming() {
        if mirrorSession.state == .streaming {
            (NSApp.delegate as? AppDelegate)?.openMirrorWindow(selection: .android)
        } else if macMirrorSession.state == .streaming || macMirrorSession.state == .selecting {
            (NSApp.delegate as? AppDelegate)?.openMirrorWindow(selection: .mac)
        } else if server.isBleOnlyConnection { showingFileBrowserLanNotice = true }
        else { (NSApp.delegate as? AppDelegate)?.openMirrorWindow() }
    }

    private var anyMirrorActive: Bool {
        mirrorSession.state == .streaming ||
            macMirrorSession.state == .streaming ||
            macMirrorSession.state == .selecting
    }

    private var bottomActions: [HomeBottomAction] {
        [
            HomeBottomAction(
                id: "send-link",
                symbol: "link",
                label: "Send link",
                detail: "Open a page on your Android",
                isEnabled: server.canSendLink,
                action: {
                    linkToSend = NSPasteboard.general.string(forType: .string) ?? ""
                    sendLinkError = nil
                    closePanel()
                    showingSendLink = true
                }
            ),
            HomeBottomAction(
                id: "remote-scan",
                symbol: "barcode.viewfinder",
                label: "QR, barcode or NFC",
                detail: "Read with Android and get result",
                isLoading: server.isRemoteScanPending,
                isEnabled: server.canRemoteScan,
                action: { closePanel(); server.requestRemoteScan() }
            ),
            HomeBottomAction(
                id: "document-scan",
                symbol: "doc.viewfinder",
                label: "Scan document",
                detail: "Scan a document and get a PDF on Mac.",
                isLoading: server.documentScanStore.isActive,
                isEnabled: canScanDocument,
                action: server.requestDocumentScan
            ),
            HomeBottomAction(
                id: "share-wifi",
                symbol: "qrcode",
                label: "Share Wi-Fi",
                detail: "Show network QR code for your Android",
                action: { closePanel(); server.prepareWiFiShare() }
            ),
        ]
    }

    private func sendEnteredLink() {
        if server.sendLink(linkToSend) {
            showingSendLink = false
        } else {
            sendLinkError = server.lastError
        }
    }

    private var notificationStatus: String {
        if server.macNotificationPermissionRequired { return "Requires setup" }
        return server.notificationsEnabled ? "On" : "Off"
    }
}

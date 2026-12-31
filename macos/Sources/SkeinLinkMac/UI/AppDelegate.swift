import AppKit
import Combine
import Network
@preconcurrency import QuickLookUI
import SwiftUI
import UniformTypeIdentifiers

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate, NSPopoverDelegate {
    private var statusItem: NSStatusItem?
    private var popover: NSPopover?
    private let server = SkeinLinkServer()
    private let updates = AppUpdateStore()
    private let settingsNavigation = SettingsNavigation()
    private let languageStore = AppLanguageStore()
    private let themeStore = AppThemeStore()
    private let mainNavigation = ContentNavigation()
    private let popoverNavigation = ContentNavigation()
    private let screenStreamingNavigation = ScreenStreamingNavigation()
    private var mainWindowController: NSWindowController?
    private var mirrorWindowController: NSWindowController?
    private var fileBrowserWindowController: NSWindowController?
    private let fileBrowserWindowClientID = UUID()
    private var personalDataWindowController: NSWindowController?
    private var callPanelController: NSWindowController?
    private let callRingtonePlayer = CallRingtonePlayer()
    private let remoteFilePreviewController = RemoteFilePreviewController()
    private var languageCancellable: AnyCancellable?
    private var updateCancellable: AnyCancellable?
    private var mirrorSessionCancellable: AnyCancellable?
    private var callStateCancellable: AnyCancellable?
    private var ringtoneSettingsCancellable: AnyCancellable?
    private var statusIconCancellable: AnyCancellable?
    private var dismissedCallNumber: String?
    private var globalOutsideClickMonitor: Any?
    private var localOutsideClickMonitor: Any?
    private var outsidePopoverMouseReleaseTimer: Timer?
    private var pendingOutsidePopoverClick = false
    private var outsidePopoverInteractionBecameFileDrag = false
    private var outsidePopoverDragPasteboardChangeCount: Int?
    private var connectivityLifecycleObservers: [NSObjectProtocol] = []
    private var connectivitySuspensionReasons = Set<String>()
    private var connectionPathMonitor: NWPathMonitor?

    @objc func openMainWindow() {
        server.requestConnectionWake()
        NSApp.setActivationPolicy(.regular)
        let controller = mainWindowController ?? makeMainWindowController()
        mainWindowController = controller
        controller.window?.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        popover?.performClose(nil)
    }

    func openMirrorWindow(selection: ScreenStreamingSource? = nil) {
        if let selection { screenStreamingNavigation.selected = selection }
        NSApp.setActivationPolicy(.regular)
        let controller = mirrorWindowController ?? makeMirrorWindowController()
        mirrorWindowController = controller
        controller.window?.title = mirrorWindowTitle
        presentWindow(controller)
    }

    func openFileBrowserWindow() {
        presentFileBrowserWindow()
        server.resetFileBrowserToRoot()
    }

    private func presentFileBrowserWindow() {
        server.fileBrowserStore.browserClientOpened(fileBrowserWindowClientID)
        NSApp.setActivationPolicy(.regular)
        let controller = fileBrowserWindowController ?? makeFileBrowserWindowController()
        fileBrowserWindowController = controller
        presentWindow(controller)
    }

    func openPhotoBrowserWindow() {
        presentFileBrowserWindow()
        server.openFileBrowserPhotos()
    }

    func openPersonalDataWindow(section: PersonalSection) {
        NSApp.setActivationPolicy(.regular)
        server.personalDataStore.section = section
        let controller = personalDataWindowController ?? makePersonalDataWindowController()
        personalDataWindowController = controller
        presentWindow(controller)
        switch section {
        case .messages: server.requestSmsThreads()
        case .contacts: server.requestContacts()
        case .googleMessages: break
        }
    }

    var fileDestinationDisplayPath: String { server.fileStorageSettings.displayPath }

    func selectFileDestination() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.prompt = String(localized: "Choose")
        if panel.runModal() == .OK, let url = panel.url {
            server.fileStorageSettings.selectDirectory(url)
        }
    }

    @objc private func openHome() {
        mainNavigation.select(.home)
        openMainWindow()
    }

    @objc private func openSendFiles() {
        mainNavigation.openFiles()
        openMainWindow()
    }

    @objc private func openScreenStreaming() {
        if server.screenMirrorSession.state == .streaming {
            screenStreamingNavigation.selected = .android
        } else if server.macScreenBroadcastSession.state == .streaming ||
                    server.macScreenBroadcastSession.state == .selecting {
            screenStreamingNavigation.selected = .mac
        } else {
            screenStreamingNavigation.selected = nil
        }
        openMirrorWindow()
    }

    @objc private func openNotificationsFromMenu() {
        openNotificationsPicker()
    }

    @objc private func toggleClipboardSyncFromMenu() {
        server.clipboardSyncEnabled.toggle()
    }

    @objc func openSettings() {
        mainNavigation.select(.settings)
        openMainWindow()
    }

    @objc private func openAbout() {
        settingsNavigation.selectedTab = .about
        openSettings()
    }

    @objc private func focusClipboardSearch() {
        if popover?.isShown == true {
            popoverNavigation.select(.clipboard)
        } else {
            mainNavigation.select(.clipboard)
            if !hasVisibleAppWindow {
                openMainWindow()
            }
        }

        DispatchQueue.main.async {
            NotificationCenter.default.post(name: .focusClipboardHistorySearch, object: nil)
        }
    }

    func openNotificationsPicker() {
        mainNavigation.openNotifications()
        openMainWindow()
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        guard !Self.isRunningUnitTests else { return }
        guard !activateExistingInstanceIfNeeded() else {
            NSApp.terminate(nil)
            return
        }

        themeStore.applyToExtras = { [weak self] appearance in
            guard let self else { return }
            self.popover?.appearance = appearance
            self.popover?.contentViewController?.view.window?.appearance = appearance
            self.dropZonePopover?.appearance = appearance
            self.dropZonePopover?.contentViewController?.view.window?.appearance = appearance
            self.callPanelController?.window?.appearance = appearance
            for window in self.titledAppWindows {
                window.appearance = appearance
                AppDelegate.paintWindowFrame(window)
            }
        }
        themeStore.apply()
        observeLanguageChanges()
        observeMirrorSession()
        observeCallState()
        updateCancellable = updates.$notice.compactMap { $0 }.sink { [weak self] _ in
            guard let self else { return }
            if self.mainWindowController?.window?.isVisible != true || self.popover?.isShown == true {
                self.openMainWindow()
            }
        }
        configureMainMenu()
        configurePopover()
        server.onFileBrowserPreviewReady = { [weak self] url in
            self?.remoteFilePreviewController.show(url: url)
        }
        server.onMacScreenMirrorRequested = { [weak self] in
            self?.openMirrorWindow(selection: .mac)
        }
        if isMenuBarEnabled {
            configureStatusItem()
        }
        observeConnectivityLifecycle()
        server.start()
        openMainWindow()
        updates.checkOnLaunch()
    }

    func application(_ application: NSApplication, open urls: [URL]) {
        guard !urls.isEmpty else { return }
        let sharedURLs = Self.urlsToSendFromShare(urls)
        let webLinks = sharedURLs.filter { ["http", "https"].contains($0.scheme?.lowercased() ?? "") }
        let hasFailedLink = webLinks.contains { !server.sendLink($0.absoluteString) }
        let files = sharedURLs.filter(\.isFileURL)
        if hasFailedLink {
            openMainWindow()
            let alert = NSAlert()
            alert.window.appearance = themeStore.selection.appearance
            alert.messageText = String(localized: "Could not send the link")
            alert.informativeText = server.lastError ?? String(localized: "Connect to Android and try again")
            alert.addButton(withTitle: String(localized: "OK"))
            if let window = mainWindowController?.window { alert.beginSheetModal(for: window) }
        }
        guard !files.isEmpty else { return }
        mainNavigation.openFiles()
        openMainWindow()
        server.sendFiles(files)
    }

    static func urlsToSendFromShare(_ urls: [URL]) -> [URL] {
        let webLinks = urls.filter { ["http", "https"].contains($0.scheme?.lowercased() ?? "") }
        return webLinks.isEmpty ? urls.filter(\.isFileURL) : webLinks
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        if !flag { openMainWindow() }
        return true
    }

    func applicationDidBecomeActive(_ notification: Notification) {
        server.requestConnectionWake()
        server.refreshNotificationPermission()
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        false
    }

    func applicationWillTerminate(_ notification: Notification) {
        let workspaceCenter = NSWorkspace.shared.notificationCenter
        connectivityLifecycleObservers.forEach(workspaceCenter.removeObserver)
        connectivityLifecycleObservers.removeAll()
        connectionPathMonitor?.cancel()
        connectionPathMonitor = nil
        if let globalOutsideClickMonitor {
            NSEvent.removeMonitor(globalOutsideClickMonitor)
        }
        if let localOutsideClickMonitor {
            NSEvent.removeMonitor(localOutsideClickMonitor)
        }
        outsidePopoverMouseReleaseTimer?.invalidate()
        callRingtonePlayer.stop()
        remoteFilePreviewController.close()
        server.stop()
    }

    private func observeConnectivityLifecycle() {
        let monitor = NWPathMonitor()
        monitor.pathUpdateHandler = { [weak self] _ in
            Task { @MainActor in self?.server.requestConnectionWake() }
        }
        connectionPathMonitor = monitor
        monitor.start(queue: DispatchQueue(label: "com.skeinlink.mac.connection-events"))
        let center = NSWorkspace.shared.notificationCenter
        let suspendEvents: [(Notification.Name, String)] = [
            (NSWorkspace.willSleepNotification, "system"),
            (NSWorkspace.screensDidSleepNotification, "screen"),
            (NSWorkspace.sessionDidResignActiveNotification, "session"),
        ]
        let resumeEvents: [(Notification.Name, String)] = [
            (NSWorkspace.didWakeNotification, "system"),
            (NSWorkspace.screensDidWakeNotification, "screen"),
            (NSWorkspace.sessionDidBecomeActiveNotification, "session"),
        ]
        for (name, reason) in suspendEvents {
            connectivityLifecycleObservers.append(
                center.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                    Task { @MainActor in self?.setConnectivitySuspended(true, reason: reason) }
                }
            )
        }
        for (name, reason) in resumeEvents {
            connectivityLifecycleObservers.append(
                center.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                    Task { @MainActor in self?.setConnectivitySuspended(false, reason: reason) }
                }
            )
        }
    }

    private func setConnectivitySuspended(_ suspended: Bool, reason: String) {
        let wasSuspended = !connectivitySuspensionReasons.isEmpty
        if suspended {
            connectivitySuspensionReasons.insert(reason)
        } else {
            connectivitySuspensionReasons.remove(reason)
        }
        let isSuspended = !connectivitySuspensionReasons.isEmpty
        guard wasSuspended != isSuspended else { return }
        if isSuspended {
            server.stop()
        } else {
            server.start()
        }
    }

    func windowWillClose(_ notification: Notification) {
        if let window = notification.object as? NSWindow, window === fileBrowserWindowController?.window {
            server.fileBrowserStore.browserClientClosed(fileBrowserWindowClientID)
        }
        DispatchQueue.main.async { [weak self] in
            guard let self, !self.hasVisibleAppWindow else { return }
            NSApp.setActivationPolicy(.accessory)
        }
    }

    private var titledAppWindows: [NSWindow] {
        [
            mainWindowController?.window,
            mirrorWindowController?.window,
            fileBrowserWindowController?.window,
            personalDataWindowController?.window,
        ].compactMap { $0 }
    }

    private var hasVisibleAppWindow: Bool {
        mainWindowController?.window?.isVisible == true ||
            mirrorWindowController?.window?.isVisible == true ||
            fileBrowserWindowController?.window?.isVisible == true ||
            personalDataWindowController?.window?.isVisible == true
    }

    static func paintWindowFrame(_ window: NSWindow) {
        guard let frameView = window.contentView?.superview else { return }
        window.effectiveAppearance.performAsCurrentDrawingAppearance {
            frameView.layer?.backgroundColor = SkeinLinkPalette.windowFrame.cgColor
        }
    }

    private func makeMainWindowController() -> NSWindowController {
        let content = ContentView(
            server: server,
            updates: updates,
            languageStore: languageStore,
            themeStore: themeStore,
            navigation: mainNavigation,
            settingsNavigation: settingsNavigation,
            presentation: .window
        )
        let window = makeWindow(
            title: "Skein Link",
            rootView: content,
            contentSize: NSSize(width: 560, height: 582)
        )
        return NSWindowController(window: window)
    }

    private func makeMirrorWindowController() -> NSWindowController {
        let content = ScreenStreamingView(
            navigation: screenStreamingNavigation,
            androidSession: server.screenMirrorSession,
            macSession: server.macScreenBroadcastSession,
            deviceName: server.androidDeviceName,
            onStartAndroid: { [weak self] in
                self?.server.requestScreenMirror()
            },
            androidFingerprint: { [weak self] in self?.server.androidCertificateFingerprint },
            onRemoteControlEnabledChanged: { [weak self] enabled in
                self?.server.setRemoteControlEnabled(enabled)
            },
            onRemoteControlGesture: { [weak self] gesture in
                self?.server.sendRemoteControlGesture(gesture)
            },
            onStopAndroid: { [weak self] in
                self?.server.stopScreenMirror()
            },
            onSendFilesToAndroid: { [weak self] urls in
                self?.server.sendFiles(urls)
            },
            onStopMac: { [weak self] in
                self?.server.stopMacScreenMirror()
            }
        )
        let window = makeWindow(
            title: mirrorWindowTitle,
            rootView: content,
            contentSize: NSSize(width: 980, height: 760),
            resizable: true
        )
        let minimumContentSize = NSSize(width: 900, height: 680)
        window.contentMinSize = minimumContentSize
        window.minSize = window.frameRect(
            forContentRect: NSRect(origin: .zero, size: minimumContentSize)
        ).size
        return NSWindowController(window: window)
    }

    private func makeFileBrowserWindowController() -> NSWindowController {
        let content = FileBrowserView(
            server: server,
            store: server.fileBrowserStore,
            transferStore: server.fileTransferStore,
            destinationStore: server.fileStorageSettings,
            onInitialLoad: server.loadFileBrowserRoot,
            onOpen: server.openFileBrowserDirectory,
            onOpenSidebar: server.openFileBrowserSidebarEntry,
            onSelectMediaKind: server.selectFileBrowserMediaKind,
            onClose: { NSApp.keyWindow?.performClose(nil) },
            onBack: server.fileBrowserBack,
            onForward: server.fileBrowserForward,
            onReload: server.reloadFileBrowser,
            onLoadMore: server.loadMoreFileBrowser,
            onBreadcrumb: server.openFileBrowserBreadcrumb,
            onDownload: server.downloadFileBrowserEntry,
            onPreview: server.previewFileBrowserEntry,
            onSelectDestination: { [weak self] in self?.selectFileDestination() },
            onUpload: server.uploadFilesToCurrentBrowserDirectory,
            onThumbnail: server.requestFileBrowserThumbnail,
            onCopy: server.copyFileBrowserSelection,
            onPaste: server.pasteFileBrowserSelection,
            onDuplicate: server.duplicateFileBrowserSelection,
            onRename: server.renameFileBrowserSelection,
            onDelete: server.deleteFileBrowserSelection
        )
        let window = makeWindow(
            title: String(
                format: String(localized: "%@ – Files"),
                server.androidDeviceName
            ),
            rootView: content,
            contentSize: NSSize(width: 980, height: 680),
            resizable: true
        )
        window.minSize = NSSize(width: 760, height: 520)
        return NSWindowController(window: window)
    }

    private func makePersonalDataWindowController() -> NSWindowController {
        let content = PersonalDataView(
            server: server,
            store: server.personalDataStore,
            onBack: { NSApp.keyWindow?.performClose(nil) }
        )
        let window = makeWindow(
            title: String(format: String(localized: "%@ – Messages & Contacts"), server.androidDeviceName),
            rootView: content,
            contentSize: NSSize(width: 1020, height: 680),
            resizable: true
        )
        window.minSize = NSSize(width: 900, height: 600)
        return NSWindowController(window: window)
    }

    private func observeCallState() {
        callStateCancellable = server.personalDataStore.$call
            .removeDuplicates()
            .receive(on: DispatchQueue.main)
            .sink { [weak self] call in
                self?.updateCallPresentation(call)
            }
        ringtoneSettingsCancellable =
            Publishers.CombineLatest3(
                server.callRingtoneSettings.$isEnabled,
                server.callRingtoneSettings.$customRingtonePath,
                server.callRingtoneSettings.$showsActiveCallWidget
            )
            .combineLatest(server.callRingtoneSettings.$respectsDoNotDisturb)
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in
                guard let self else { return }
                self.updateCallPresentation(self.server.personalDataStore.call)
            }
    }

    private func updateCallPresentation(_ call: RemoteCall) {
        let settings = server.callRingtoneSettings
        if call.state == "idle" {
            dismissedCallNumber = nil
            callRingtonePlayer.stop()
            callPanelController?.window?.orderOut(nil)
            return
        }

        let suppressedByDoNotDisturb = settings.respectsDoNotDisturb && call.isDoNotDisturbActive
        if call.state == "ringing", settings.isEnabled, !suppressedByDoNotDisturb {
            callRingtonePlayer.start(customURL: settings.customRingtoneURL)
        } else {
            callRingtonePlayer.stop()
        }

        guard !suppressedByDoNotDisturb,
              settings.showsActiveCallWidget,
              dismissedCallNumber != call.phoneNumber else {
            callPanelController?.window?.orderOut(nil)
            return
        }
        let controller = callPanelController ?? makeCallPanelController()
        callPanelController = controller
        guard let panel = controller.window else { return }
        let wasVisible = panel.isVisible
        resizeCallPanel(
            to: preferredCallPanelHeight(for: controller, callState: call.state),
            anchorTop: wasVisible
        )
        if !wasVisible, let screen = NSScreen.main {
            let frame = panel.frame
            panel.setFrameOrigin(NSPoint(
                x: screen.visibleFrame.maxX - frame.width - 28,
                y: screen.visibleFrame.maxY - frame.height - 28
            ))
        }
        panel.orderFrontRegardless()
    }

    static func resizedCallPanelFrame(currentFrame: NSRect, targetHeight: CGFloat, anchorTop: Bool) -> NSRect {
        let height = ceil(targetHeight)
        let originY = anchorTop ? currentFrame.maxY - height : currentFrame.minY
        return NSRect(x: currentFrame.minX, y: originY, width: CallPopupView.panelWidth, height: height)
    }

    private func preferredCallPanelHeight(for controller: NSWindowController, callState: String) -> CGFloat {
        if let hosting = controller.contentViewController as? NSHostingController<CallPopupView> {
            let measured = hosting.sizeThatFits(in: NSSize(width: CallPopupView.panelWidth, height: 1000)).height
            if measured > 0 { return ceil(measured) }
        }
        return CallPopupView.panelHeight(forCallState: callState)
    }

    private func resizeCallPanel(to height: CGFloat, anchorTop: Bool) {
        guard let panel = callPanelController?.window, height > 0 else { return }
        let targetFrame = Self.resizedCallPanelFrame(
            currentFrame: panel.frame,
            targetHeight: height,
            anchorTop: anchorTop
        )
        guard abs(panel.frame.height - targetFrame.height) > 0.5 ||
                abs(panel.frame.width - targetFrame.width) > 0.5 else {
            return
        }
        panel.setFrame(targetFrame, display: panel.isVisible)
    }

    private func makeCallPanelController() -> NSWindowController {
        let hosting = NSHostingController(rootView: CallPopupView(
            server: server,
            store: server.personalDataStore,
            onClose: { [weak self] in
                guard let self else { return }
                self.dismissedCallNumber = self.server.personalDataStore.call.phoneNumber
                self.callPanelController?.window?.orderOut(nil)
            },
            onHeightChange: { [weak self] height in
                guard let self else { return }
                self.resizeCallPanel(
                    to: height,
                    anchorTop: self.callPanelController?.window?.isVisible == true
                )
            }
        ))
        hosting.sizingOptions = []
        let panel = NSPanel(contentViewController: hosting)
        panel.styleMask = [.borderless, .nonactivatingPanel]
        panel.isFloatingPanel = true
        panel.isMovable = true
        panel.isMovableByWindowBackground = true
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.hidesOnDeactivate = false
        let measuredHeight = hosting.sizeThatFits(in: NSSize(width: CallPopupView.panelWidth, height: 1000)).height
        let initialHeight = measuredHeight > 0
            ? ceil(measuredHeight)
            : CallPopupView.panelHeight(forCallState: server.personalDataStore.call.state)
        panel.setContentSize(NSSize(
            width: CallPopupView.panelWidth,
            height: initialHeight
        ))
        panel.isReleasedWhenClosed = false
        panel.appearance = themeStore.selection.appearance
        return NSWindowController(window: panel)
    }

    private func presentWindow(_ controller: NSWindowController) {
        guard let window = controller.window else { return }
        let wasVisible = window.isVisible
        if !wasVisible {
            let finalFrame = window.frame
            let initialFrame = finalFrame.insetBy(dx: 10, dy: 8)
            window.alphaValue = 0
            window.setFrame(initialFrame, display: false)
            window.makeKeyAndOrderFront(nil)
            NSAnimationContext.runAnimationGroup { context in
                context.duration = 0.24
                context.allowsImplicitAnimation = true
                window.animator().alphaValue = 1
                window.animator().setFrame(finalFrame, display: true)
            }
        } else {
            window.makeKeyAndOrderFront(nil)
        }
        NSApp.activate(ignoringOtherApps: true)
        popover?.performClose(nil)
    }

    private var mirrorWindowTitle: String {
        String(
            format: String(localized: "%@ – Screen Streaming"),
            server.androidDeviceName
        )
    }

    private func makeWindow<Content: View>(
        title: String,
        rootView: Content,
        contentSize: NSSize,
        resizable: Bool = false
    ) -> NSWindow {
        let hostingController = NSHostingController(rootView: rootView)
        hostingController.view.wantsLayer = true
        hostingController.view.layer?.backgroundColor = NSColor.clear.cgColor

        let window = NSWindow(contentViewController: hostingController)
        window.title = title
        window.styleMask = [.titled, .closable, .miniaturizable, .fullSizeContentView]
        if resizable { window.styleMask.insert(.resizable) }
        window.titlebarAppearsTransparent = true
        window.titlebarSeparatorStyle = .none
        window.isOpaque = false
        window.backgroundColor = .clear
        window.isReleasedWhenClosed = false
        window.delegate = self
        window.setContentSize(contentSize)
        if resizable {
            window.minSize = NSSize(width: 560, height: 640)
        } else {
            window.minSize = window.frame.size
            window.maxSize = window.frame.size
        }
        if let frameView = window.contentView?.superview {
            frameView.wantsLayer = true
            frameView.layer?.cornerRadius = 18
            frameView.layer?.cornerCurve = .continuous
            frameView.layer?.masksToBounds = true
        }
        window.appearance = themeStore.selection.appearance
        Self.paintWindowFrame(window)
        window.center()
        return window
    }

    private func observeMirrorSession() {
        mirrorSessionCancellable = server.screenMirrorSession.$state
            .removeDuplicates()
            .receive(on: DispatchQueue.main)
            .sink { [weak self] state in
                guard state == .streaming else { return }
                self?.openMirrorWindow(selection: .android)
            }
    }

    private func configurePopover() {
        let content = ContentView(
            server: server,
            updates: updates,
            languageStore: languageStore,
            themeStore: themeStore,
            navigation: popoverNavigation,
            settingsNavigation: settingsNavigation,
            presentation: .popover
        )
        let hostingController = NSHostingController(rootView: content)
        hostingController.view.wantsLayer = true
        hostingController.view.layer?.backgroundColor = NSColor.clear.cgColor

        let popover = NSPopover()
        popover.contentSize = NSSize(width: 400, height: 612)
        popover.behavior = .applicationDefined
        popover.delegate = self
        popover.contentViewController = hostingController
        popover.appearance = themeStore.selection.appearance
        self.popover = popover
        globalOutsideClickMonitor = NSEvent.addGlobalMonitorForEvents(
            matching: [.leftMouseDown, .leftMouseDragged, .leftMouseUp, .rightMouseDown]
        ) { [weak self] event in
            Task { @MainActor in self?.handleGlobalPopoverEvent(event) }
        }
        localOutsideClickMonitor = NSEvent.addLocalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown]) {
            [weak self] event in
            guard let self, self.popover?.isShown == true else { return event }
            let popoverWindow = self.popover?.contentViewController?.view.window
            if !Self.isPopoverInteractionWindow(
                event.window,
                popoverWindow: popoverWindow,
                modalWindow: NSApp.modalWindow
            ) {
                self.popover?.performClose(nil)
            }
            return event
        }
    }

    static func isPopoverInteractionWindow(
        _ eventWindow: NSWindow?,
        popoverWindow: NSWindow?,
        modalWindow: NSWindow?
    ) -> Bool {
        guard let eventWindow else { return false }
        if let popoverWindow, eventWindow === popoverWindow { return true }
        if let modalWindow, eventWindow === modalWindow { return true }

        var ancestor = eventWindow.sheetParent ?? eventWindow.parent
        while let window = ancestor {
            if let popoverWindow, window === popoverWindow { return true }
            ancestor = window.sheetParent ?? window.parent
        }
        return false
    }

    func popoverShouldClose(_ popover: NSPopover) -> Bool {
        guard popover === self.popover else { return true }
        if server.wifiSharePresentation != nil { return false }
        let popoverWindow = popover.contentViewController?.view.window
        if popoverWindow?.attachedSheet != nil { return false }
        if let modalWindow = NSApp.modalWindow,
           Self.isPopoverInteractionWindow(modalWindow, popoverWindow: popoverWindow, modalWindow: nil) {
            return false
        }
        return true
    }

    private func handleGlobalPopoverEvent(_ event: NSEvent) {
        guard popover?.isShown == true else {
            resetPendingOutsideInteraction()
            return
        }

        switch event.type {
        case .leftMouseDown:
            guard popoverNavigation.destination == .files else {
                popover?.performClose(nil)
                resetPendingOutsideInteraction()
                return
            }
            pendingOutsidePopoverClick = true
            outsidePopoverInteractionBecameFileDrag = false
            outsidePopoverDragPasteboardChangeCount = NSPasteboard(name: .drag).changeCount
            startOutsidePopoverMouseReleasePolling()
        case .leftMouseDragged:
            if pendingOutsidePopoverClick, popoverNavigation.destination == .files {
                let dragPasteboard = NSPasteboard(name: .drag)
                if dragPasteboard.changeCount != outsidePopoverDragPasteboardChangeCount,
                   dragPasteboard.canReadItem(withDataConformingToTypes: [UTType.fileURL.identifier]) {
                    outsidePopoverInteractionBecameFileDrag = true
                }
            }
        case .leftMouseUp:
            finishPendingOutsideInteraction()
        case .rightMouseDown:
            popover?.performClose(nil)
            resetPendingOutsideInteraction()
        default:
            break
        }
    }

    private func startOutsidePopoverMouseReleasePolling() {
        outsidePopoverMouseReleaseTimer?.invalidate()
        let timer = Timer(timeInterval: 0.03, repeats: true) { [weak self] timer in
            guard NSEvent.pressedMouseButtons & 1 == 0 else { return }
            timer.invalidate()
            Task { @MainActor in
                self?.finishPendingOutsideInteraction()
            }
        }
        RunLoop.main.add(timer, forMode: .common)
        outsidePopoverMouseReleaseTimer = timer
    }

    private func finishPendingOutsideInteraction() {
        guard pendingOutsidePopoverClick else { return }
        if !outsidePopoverInteractionBecameFileDrag {
            popover?.performClose(nil)
        }
        resetPendingOutsideInteraction()
    }

    private func resetPendingOutsideInteraction() {
        outsidePopoverMouseReleaseTimer?.invalidate()
        outsidePopoverMouseReleaseTimer = nil
        pendingOutsidePopoverClick = false
        outsidePopoverInteractionBecameFileDrag = false
        outsidePopoverDragPasteboardChangeCount = nil
    }

    func configureMainMenu() {
        let mainMenu = NSMenu()

        let applicationItem = NSMenuItem()
        let applicationMenu = NSMenu(title: "Skein Link")
        let aboutItem = applicationMenu.addItem(
            withTitle: localized("About Skein Link"),
            action: #selector(openAbout),
            keyEquivalent: ""
        )
        aboutItem.target = self
        applicationMenu.addItem(.separator())
        let settingsItem = applicationMenu.addItem(
            withTitle: localized("Settings…"),
            action: #selector(openSettings),
            keyEquivalent: ","
        )
        settingsItem.target = self
        settingsItem.keyEquivalentModifierMask = [.command]
        applicationMenu.addItem(.separator())
        applicationMenu.addItem(
            withTitle: localized("Hide Skein Link"),
            action: #selector(NSApplication.hide(_:)),
            keyEquivalent: "h"
        )
        applicationMenu.addItem(.separator())
        applicationMenu.addItem(
            withTitle: localized("Quit Skein Link"),
            action: #selector(NSApplication.terminate(_:)),
            keyEquivalent: "q"
        )
        applicationItem.submenu = applicationMenu
        mainMenu.addItem(applicationItem)

        let editItem = NSMenuItem()
        let editMenu = NSMenu(title: localized("Edit"))
        addResponderMenuItem(
            to: editMenu,
            title: "Undo",
            action: Selector(("undo:")),
            keyEquivalent: "z"
        )
        addResponderMenuItem(
            to: editMenu,
            title: "Redo",
            action: Selector(("redo:")),
            keyEquivalent: "z",
            modifiers: [.command, .shift]
        )
        editMenu.addItem(.separator())
        addResponderMenuItem(
            to: editMenu,
            title: "Cut",
            action: #selector(NSText.cut(_:)),
            keyEquivalent: "x"
        )
        addResponderMenuItem(
            to: editMenu,
            title: "Copy",
            action: #selector(NSText.copy(_:)),
            keyEquivalent: "c"
        )
        addResponderMenuItem(
            to: editMenu,
            title: "Paste",
            action: #selector(NSText.paste(_:)),
            keyEquivalent: "v"
        )
        addResponderMenuItem(
            to: editMenu,
            title: "Select All",
            action: #selector(NSText.selectAll(_:)),
            keyEquivalent: "a"
        )
        editMenu.addItem(.separator())
        let findItem = editMenu.addItem(
            withTitle: localized("Find…"),
            action: #selector(focusClipboardSearch),
            keyEquivalent: "f"
        )
        findItem.target = self
        findItem.keyEquivalentModifierMask = [.command]
        editItem.submenu = editMenu
        mainMenu.addItem(editItem)

        let windowItem = NSMenuItem()
        let windowMenu = NSMenu(title: localized("Window"))
        windowMenu.addItem(
            withTitle: localized("Minimize"),
            action: #selector(NSWindow.performMiniaturize(_:)),
            keyEquivalent: "m"
        )
        windowMenu.addItem(
            withTitle: localized("Bring All to Front"),
            action: #selector(NSApplication.arrangeInFront(_:)),
            keyEquivalent: ""
        )
        windowItem.submenu = windowMenu
        mainMenu.addItem(windowItem)

        NSApp.mainMenu = mainMenu
        NSApp.windowsMenu = windowMenu
    }

    private func addResponderMenuItem(
        to menu: NSMenu,
        title: String,
        action: Selector,
        keyEquivalent: String,
        modifiers: NSEvent.ModifierFlags = [.command]
    ) {
        let item = menu.addItem(
            withTitle: localized(title),
            action: action,
            keyEquivalent: keyEquivalent
        )
        item.target = nil
        item.keyEquivalentModifierMask = modifiers
    }

    private func observeLanguageChanges() {
        languageCancellable = languageStore.$selection
            .dropFirst()
            .sink { [weak self] _ in
                Task { @MainActor in
                    guard let self else { return }
                    self.configureMainMenu()
                }
            }
    }

    private func localized(_ key: String) -> String {
        localizationBundle.localizedString(forKey: key, value: key, table: nil)
    }

    private var localizationBundle: Bundle {
        let languageCode: String
        switch languageStore.selection {
        case .system:
            languageCode = Locale.preferredLanguages.first.map { String($0.prefix(2)) } ?? "en"
        case .russian:
            languageCode = "ru"
        case .english:
            languageCode = "en"
        }
        guard
            let path = Bundle.main.path(forResource: languageCode, ofType: "lproj"),
            let bundle = Bundle(path: path)
        else { return .main }
        return bundle
    }

    private var dropZonePopover: NSPopover?
    private var dropZoneHideWorkItem: DispatchWorkItem?

    private func configureStatusItem() {
        guard statusItem == nil else { return }
        let statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        if let button = statusItem.button {
            updateStatusItemIcon()
            button.imagePosition = .imageOnly
            button.sendAction(on: [.leftMouseUp, .rightMouseUp])
            button.action = #selector(handleStatusItemClick(_:))
            button.target = self

            let dragView = MenuBarDragDropView(frame: button.bounds)
            dragView.autoresizingMask = [.width, .height]
            dragView.onDragEnter = { [weak self] in
                self?.dropZoneHideWorkItem?.cancel()
                self?.showDropZone()
            }
            dragView.onDragExit = { [weak self] in
                self?.scheduleHideDropZone()
            }
            dragView.onDrop = { [weak self] urls in
                self?.dropZoneHideWorkItem?.cancel()
                self?.forceHideDropZone()
                guard let self, self.server.isPaired else { return false }
                Task { @MainActor in self.server.sendFiles(urls) }
                return true
            }
            button.addSubview(dragView)
        }
        self.statusItem = statusItem
        updateStatusItemIcon()
        if statusIconCancellable == nil {
            statusIconCancellable = Publishers.CombineLatest(server.$activeTransportId, server.$bleConnectionState)
                .receive(on: DispatchQueue.main)
                .sink { [weak self] _, _ in self?.updateStatusItemIcon() }
        }
    }

    private func updateStatusItemIcon() {
        guard let button = statusItem?.button else { return }
        let connected = server.activeTransportId != nil || server.bleConnectionState == .connected
        let name = connected ? "MenuBarIcon" : "MenuBarNotConnectedIcon"
        guard let icon = NSImage(named: name)?.copy() as? NSImage else { return }
        icon.size = NSSize(width: 18, height: 18)
        icon.isTemplate = true
        button.image = icon
    }

    private func scheduleHideDropZone() {
        dropZoneHideWorkItem?.cancel()
        let workItem = DispatchWorkItem { [weak self] in
            guard let self else { return }
            if let window = self.dropZonePopover?.contentViewController?.view.window,
               window.frame.contains(NSEvent.mouseLocation) {
                return
            }
            if let buttonWindow = self.statusItem?.button?.window,
               buttonWindow.frame.contains(NSEvent.mouseLocation) {
                return
            }
            self.forceHideDropZone()
        }
        dropZoneHideWorkItem = workItem
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.2, execute: workItem)
    }

    private func forceHideDropZone() {
        dropZoneHideWorkItem?.cancel()
        dropZonePopover?.performClose(nil)
        dropZonePopover = nil
    }

    private func handleDrop(urls: [URL]) {
        forceHideDropZone()
        guard server.isPaired else { return }
        Task { @MainActor in server.sendFiles(urls) }
    }

    private func showDropZone() {
        guard server.isPaired else { return }
        if dropZonePopover == nil {
            let popover = NSPopover()
            popover.behavior = .applicationDefined
            popover.contentSize = NSSize(width: 220, height: 72)
            let view = MenuBarDropZoneView(
                deviceName: server.androidDeviceName,
                onDrop: { [weak self] urls in
                    self?.handleDrop(urls: urls)
                },
                onTargetChanged: { [weak self] isTargeted in
                    if !isTargeted {
                        self?.scheduleHideDropZone()
                    } else {
                        self?.dropZoneHideWorkItem?.cancel()
                    }
                }
            )
            let controller = NSHostingController(rootView: view)
            popover.contentViewController = controller
            popover.appearance = themeStore.selection.appearance
            dropZonePopover = popover
        }

        if let button = statusItem?.button, dropZonePopover?.isShown != true {
            dropZonePopover?.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
        }
    }

    func setMenuBarVisible(_ isVisible: Bool) {
        UserDefaults.standard.set(isVisible, forKey: "showInMenuBar")
        if isVisible {
            configureStatusItem()
        } else if let statusItem {
            popover?.performClose(nil)
            NSStatusBar.system.removeStatusItem(statusItem)
            self.statusItem = nil
        }
    }

    private var isMenuBarEnabled: Bool {
        UserDefaults.standard.object(forKey: "showInMenuBar") == nil
            || UserDefaults.standard.bool(forKey: "showInMenuBar")
    }

    @objc private func handleStatusItemClick(_ sender: AnyObject?) {
        if NSApp.currentEvent?.type == .rightMouseUp {
            showStatusMenu()
        } else {
            togglePopover(sender)
        }
    }

    private func togglePopover(_ sender: AnyObject?) {
        guard let popover else { return }
        if popover.isShown {
            popover.performClose(sender)
        } else if let button = statusItem?.button {
            server.requestConnectionWake()
            popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
            styleShownPopoverWindow()
        }
    }

    private func styleShownPopoverWindow() {
        guard let window = popover?.contentViewController?.view.window else { return }
        window.appearance = themeStore.selection.appearance
        Self.movePopoverWindowToActiveSpace(window)
        window.isOpaque = false
        window.backgroundColor = .clear
        window.contentView?.wantsLayer = true
        window.contentView?.layer?.backgroundColor = NSColor.clear.cgColor
        if let frameView = window.contentView?.superview {
            frameView.wantsLayer = true
            frameView.layer?.backgroundColor = NSColor.clear.cgColor
        }
        window.orderFrontRegardless()
    }

    static func movePopoverWindowToActiveSpace(_ window: NSWindow) {
        window.collectionBehavior = [.moveToActiveSpace, .transient, .fullScreenAuxiliary]
    }

    private func showStatusMenu() {
        guard let button = statusItem?.button else { return }
        let menu = NSMenu()
        let statusTitle: String
        if server.connectionState == .connected || server.bleConnectionState == .connected {
            statusTitle = String(
                format: localized("Synchronized with %@"),
                server.androidDeviceName
            )
        } else if server.isPaired {
            statusTitle = String(
                format: localized("No connection to %@"),
                server.androidDeviceName
            )
        } else {
            statusTitle = localized("No device linked")
        }
        let status = menu.addItem(withTitle: statusTitle, action: #selector(openHome), keyEquivalent: "")
        status.target = self
        menu.addItem(.separator())
        let sendFile = menu.addItem(
            withTitle: localized("Send Files"),
            action: #selector(openSendFiles),
            keyEquivalent: ""
        )
        sendFile.target = self
        let streaming = menu.addItem(
            withTitle: localized("Screen Streaming"),
            action: #selector(openScreenStreaming),
            keyEquivalent: ""
        )
        streaming.target = self
        let clipboardState = localized(server.clipboardSyncEnabled ? "On" : "Off")
        let clipboard = menu.addItem(
            withTitle: "\(localized("Clipboard Sync")): \(clipboardState)",
            action: #selector(toggleClipboardSyncFromMenu),
            keyEquivalent: ""
        )
        clipboard.target = self
        clipboard.state = server.clipboardSyncEnabled ? .on : .off
        let notifications = menu.addItem(
            withTitle: localized("Notifications"),
            action: #selector(openNotificationsFromMenu),
            keyEquivalent: ""
        )
        notifications.target = self
        menu.addItem(.separator())
        let settings = menu.addItem(withTitle: localized("Settings…"), action: #selector(openSettings), keyEquivalent: "")
        settings.target = self
        let checkUpdates = menu.addItem(
            withTitle: localized("Check for updates"), action: #selector(checkForUpdatesFromMenu), keyEquivalent: ""
        )
        checkUpdates.target = self
        menu.addItem(.separator())
        let quit = menu.addItem(withTitle: localized("Quit Skein Link"), action: #selector(NSApplication.terminate(_:)), keyEquivalent: "")
        quit.target = NSApp
        menu.popUp(positioning: nil, at: NSPoint(x: 0, y: button.bounds.minY - 4), in: button)
    }

    @objc private func checkForUpdatesFromMenu() {
        openMainWindow()
        updates.checkManually()
    }

    private func activateExistingInstanceIfNeeded() -> Bool {
        guard let bundleIdentifier = Bundle.main.bundleIdentifier else { return false }
        let currentPID = ProcessInfo.processInfo.processIdentifier
        guard let existing = NSRunningApplication
            .runningApplications(withBundleIdentifier: bundleIdentifier)
            .first(where: { $0.processIdentifier != currentPID })
        else { return false }
        existing.activate(options: [.activateAllWindows, .activateIgnoringOtherApps])
        return true
    }

    private static var isRunningUnitTests: Bool {
        ProcessInfo.processInfo.environment["XCTestConfigurationFilePath"] != nil
            || NSClassFromString("XCTestCase") != nil
    }
}

final class MenuBarDragDropView: NSView {
    var onDragEnter: (() -> Void)?
    var onDragExit: (() -> Void)?
    var onDrop: (([URL]) -> Bool)?
    private var copyCursorRefreshTimer: Timer?

    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        registerForDraggedTypes([.fileURL])
    }

    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    deinit {
        copyCursorRefreshTimer?.invalidate()
    }

    override func draggingEntered(_ sender: NSDraggingInfo) -> NSDragOperation {
        guard canAccept(sender) else { return [] }
        startCopyCursorFeedback()
        onDragEnter?()
        return .copy
    }

    override func draggingUpdated(_ sender: NSDraggingInfo) -> NSDragOperation {
        guard canAccept(sender) else {
            stopCopyCursorFeedback()
            return []
        }
        NSCursor.dragCopy.set()
        return .copy
    }

    override func draggingExited(_ sender: NSDraggingInfo?) {
        stopCopyCursorFeedback()
        onDragExit?()
    }

    override func performDragOperation(_ sender: NSDraggingInfo) -> Bool {
        stopCopyCursorFeedback()
        let urls = fileURLs(from: sender.draggingPasteboard)
        guard !urls.isEmpty else { return false }
        return onDrop?(urls) ?? false
    }

    override func concludeDragOperation(_ sender: NSDraggingInfo?) {
        stopCopyCursorFeedback()
    }

    private func canAccept(_ sender: NSDraggingInfo) -> Bool {
        sender.draggingPasteboard.canReadItem(withDataConformingToTypes: [UTType.fileURL.identifier])
    }

    private func startCopyCursorFeedback() {
        copyCursorRefreshTimer?.invalidate()
        NSCursor.dragCopy.set()
        let timer = Timer(timeInterval: 0.1, repeats: true) { _ in
            NSCursor.dragCopy.set()
        }
        RunLoop.main.add(timer, forMode: .common)
        copyCursorRefreshTimer = timer
    }

    private func stopCopyCursorFeedback() {
        copyCursorRefreshTimer?.invalidate()
        copyCursorRefreshTimer = nil
        NSCursor.arrow.set()
    }
}

private struct MenuBarFileDropReceiver: NSViewRepresentable {
    var onDrop: ([URL]) -> Void
    var onTargetChanged: (Bool) -> Void

    func makeNSView(context: Context) -> MenuBarDragDropView {
        let view = MenuBarDragDropView(frame: .zero)
        view.onDragEnter = { onTargetChanged(true) }
        view.onDragExit = { onTargetChanged(false) }
        view.onDrop = { urls in
            onTargetChanged(false)
            onDrop(urls)
            return true
        }
        return view
    }

    func updateNSView(_ view: MenuBarDragDropView, context: Context) {
        view.onDragEnter = { onTargetChanged(true) }
        view.onDragExit = { onTargetChanged(false) }
        view.onDrop = { urls in
            onTargetChanged(false)
            onDrop(urls)
            return true
        }
    }
}

private func fileURLs(from pasteboard: NSPasteboard) -> [URL] {
    pasteboard.pasteboardItems?.compactMap { item in
        item.string(forType: .fileURL).flatMap(URL.init(string:))
    } ?? []
}

struct MenuBarDropZoneView: View {
    let deviceName: String
    var onDrop: (([URL]) -> Void)?
    var onTargetChanged: ((Bool) -> Void)?

    @State private var isTargeted = false

    var body: some View {
        HStack(spacing: 12) {
            ZStack {
                Circle()
                    .fill(Color.blue.opacity(isTargeted ? 0.35 : 0.15))
                    .frame(width: 40, height: 40)
                Image(systemName: "doc.badge.arrow.up.fill")
                    .font(.system(size: 16))
                    .foregroundStyle(SkeinLinkPalette.onSurface)
            }

            VStack(alignment: .leading, spacing: 2) {
                Text(LocalizedStringKey("Drop to Send"))
                    .font(.system(size: 13, weight: .bold))
                    .foregroundStyle(SkeinLinkPalette.onSurface)
                Text(deviceName.isEmpty ? LocalizedStringKey("to Android") : LocalizedStringKey("to \(deviceName)"))
                    .font(.system(size: 11))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.6))
            }
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 12)
        .background(
            ZStack {
                LinearGradient(
                    colors: [
                        SkeinLinkPalette.backdropTop,
                        SkeinLinkPalette.backdropMiddle,
                        SkeinLinkPalette.backdropBottom,
                    ],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                )

                if isTargeted {
                    SkeinLinkPalette.onSurface.opacity(0.08)
                }
            }
        )
        .overlay(
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .strokeBorder(SkeinLinkPalette.onSurface.opacity(isTargeted ? 0.3 : 0.1), lineWidth: 1)
        )
        .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
        .scaleEffect(isTargeted ? 1.03 : 1.0)
        .animation(.easeInOut(duration: 0.15), value: isTargeted)
        .overlay {
            MenuBarFileDropReceiver(
                onDrop: { urls in onDrop?(urls) },
                onTargetChanged: { targeted in
                    isTargeted = targeted
                    onTargetChanged?(targeted)
                }
            )
        }
    }
}

@MainActor
private final class RemoteFilePreviewController: NSObject,
    @preconcurrency QLPreviewPanelDataSource,
    QLPreviewPanelDelegate {
    private var previewURL: URL?

    func show(url: URL) {
        cleanupPreview()
        previewURL = url
        guard let panel = QLPreviewPanel.shared() else {
            cleanupPreview()
            return
        }
        panel.dataSource = self
        panel.delegate = self
        panel.currentPreviewItemIndex = 0
        panel.reloadData()
        panel.makeKeyAndOrderFront(nil)
    }

    func close() {
        QLPreviewPanel.shared()?.orderOut(nil)
        cleanupPreview()
    }

    func numberOfPreviewItems(in panel: QLPreviewPanel!) -> Int {
        previewURL == nil ? 0 : 1
    }

    func previewPanel(_ panel: QLPreviewPanel!, previewItemAt index: Int) -> QLPreviewItem! {
        previewURL as NSURL?
    }

    func previewPanelWillClose(_ panel: QLPreviewPanel!) {
        cleanupPreview()
    }

    private func cleanupPreview() {
        guard let previewURL else { return }
        try? FileManager.default.removeItem(at: previewURL.deletingLastPathComponent())
        self.previewURL = nil
    }
}

import AppKit
import CryptoKit
import Foundation
import OSLog
import UserNotifications

internal func mirroredNotificationActionFlags(
    canReply: Bool,
    canMarkRead: Bool,
    canArchive: Bool,
    canOpenOnPhone: Bool
) -> Int {
    (canReply ? 1 : 0) | (canMarkRead ? 2 : 0) |
        (canArchive ? 4 : 0) | (canOpenOnPhone ? 8 : 0) | (!canMarkRead ? 16 : 0)
}

struct OneTimeCodeEventGate {
    static let maximumTTLMilliseconds: Int64 = 5 * 60 * 1_000
    static let clockSkewToleranceMilliseconds: Int64 = 30 * 1_000
    private static let maximumRememberedRequests = 32

    private(set) var requestExpirations: [String: Int64] = [:]

    mutating func accept(
        code: String,
        requestId: String,
        createdAt: Int64,
        expiresAt: Int64,
        now: Int64
    ) -> Bool {
        requestExpirations = requestExpirations.filter { $0.value > now }
        guard isValid(code: code),
              !requestId.isEmpty,
              requestId.count <= 128,
              requestExpirations[requestId] == nil,
              requestExpirations.count < Self.maximumRememberedRequests,
              expiresAt > createdAt,
              expiresAt - createdAt <= Self.maximumTTLMilliseconds,
              createdAt <= now + Self.clockSkewToleranceMilliseconds,
              expiresAt > now - Self.clockSkewToleranceMilliseconds
        else { return false }

        requestExpirations[requestId] = expiresAt
        return true
    }

    private func isValid(code: String) -> Bool {
        let scalars = code.unicodeScalars
        return code.count >= 4 &&
            code.count <= 8 &&
            scalars.contains(where: { $0.value >= 48 && $0.value <= 57 }) &&
            scalars.allSatisfy { scalar in
                (scalar.value >= 48 && scalar.value <= 57) ||
                    (scalar.value >= 65 && scalar.value <= 90)
            }
    }
}

final class NotificationPresenter: NSObject, UNUserNotificationCenterDelegate {
    private static let openOnPhoneActionIdentifier = "skeinlink.openOnPhone"
    private static let replyActionIdentifier = "skeinlink.reply"
    private static let markReadActionIdentifier = "skeinlink.markRead"
    private static let archiveActionIdentifier = "skeinlink.archive"
    private static let closeActionIdentifier = "skeinlink.close"
    private static let mirroredNotificationCategoryIdentifier = "skeinlink.mirroredNotification"
    private static let mirroredReplyCategoryIdentifier = "skeinlink.mirroredReply"
    private static let mirroredReplyAndOpenCategoryIdentifier = "skeinlink.mirroredReplyAndOpen"
    private static let screenMirrorRequestCategoryIdentifier = "skeinlink.screenMirrorRequest"
    private static let oneTimeCodeNotificationPrefix = "skeinlink.otp."
    private static let androidNotificationIdKey = "skeinlink.androidNotificationId"
    private static let androidNotificationPostTimeKey = "skeinlink.androidNotificationPostTime"
    private static let screenMirrorRequestKey = "skeinlink.screenMirrorRequest"
    private let center = UNUserNotificationCenter.current()
    private let legacyCenter = NSUserNotificationCenter.default
    private let deliveryGate = NotificationDeliveryGate()
    private static let deliveryGenerationKey = "skeinlink.deliveryGeneration"
    private let fallbackLock = NSLock()
    private let attachmentStore = NotificationAttachmentStore()
    private let oneTimeCodeLogger = Logger(subsystem: "com.skeinlink.mac", category: "OneTimeCode")
    private var _usesLegacyFallback = false
    var onError: ((String) -> Void)?
    var onPermissionRequired: ((Bool) -> Void)?
    var onOpenOnPhone: ((String) -> Void)?
    var onReplyToNotification: ((String, String) -> Void)?
    var onQuickAction: ((String, Int64, String, String) -> Void)?
    var onOpenScreenMirror: (() -> Void)?

    override init() {
        super.init()
        center.delegate = self
        let openOnPhone = UNNotificationAction(
            identifier: Self.openOnPhoneActionIdentifier,
            title: String(localized: "Open on Android"),
            options: []
        )
        let reply = UNTextInputNotificationAction(
            identifier: Self.replyActionIdentifier,
            title: String(localized: "Reply"),
            options: [],
            textInputButtonTitle: String(localized: "Send"),
            textInputPlaceholder: String(localized: "Message")
        )
        let markRead = UNNotificationAction(
            identifier: Self.markReadActionIdentifier,
            title: String(localized: "Mark as read"),
            options: []
        )
        let archive = UNNotificationAction(
            identifier: Self.archiveActionIdentifier,
            title: String(localized: "Archive"),
            options: []
        )
        let close = UNNotificationAction(
            identifier: Self.closeActionIdentifier,
            title: String(localized: "Close"),
            options: []
        )
        let quickActionCategories = (1..<32).filter { $0 & 2 == 0 || $0 & 16 == 0 }.map { flags in
            var actions: [UNNotificationAction] = []
            if flags & 1 != 0 { actions.append(reply) }
            if flags & 2 != 0 { actions.append(markRead) }
            if flags & 4 != 0 { actions.append(archive) }
            if flags & 16 != 0 { actions.append(close) }
            if flags & 8 != 0 { actions.append(openOnPhone) }
            return UNNotificationCategory(
                identifier: "skeinlink.mirrored.\(flags)",
                actions: actions,
                intentIdentifiers: [],
                options: []
            )
        }
        center.setNotificationCategories(Set(quickActionCategories + [
            UNNotificationCategory(
                identifier: Self.mirroredNotificationCategoryIdentifier,
                actions: [openOnPhone],
                intentIdentifiers: [],
                options: []
            ),
            UNNotificationCategory(
                identifier: Self.screenMirrorRequestCategoryIdentifier,
                actions: [],
                intentIdentifiers: [],
                options: []
            ),
            UNNotificationCategory(
                identifier: Self.mirroredReplyCategoryIdentifier,
                actions: [reply],
                intentIdentifiers: [],
                options: []
            ),
            UNNotificationCategory(
                identifier: Self.mirroredReplyAndOpenCategoryIdentifier,
                actions: [reply, openOnPhone],
                intentIdentifiers: [],
                options: []
            )
        ]))
        removeOneTimeCodeNotificationsFromPreviousRun()
    }

    func setFocus(active: Bool, expiresAt: Date?) {
        deliveryGate.setFocus(active: active, expiresAt: expiresAt)
        if active {
            center.removeAllPendingNotificationRequests()
            center.removeAllDeliveredNotifications()
            legacyCenter.removeAllDeliveredNotifications()
        }
    }

    func requestAuthorization() {
        center.getNotificationSettings { [weak self] settings in
            guard let self else { return }
            switch settings.authorizationStatus {
            case .authorized, .provisional, .ephemeral:
                self.usesLegacyFallback = false
                self.onPermissionRequired?(false)
            case .denied:
                self.onPermissionRequired?(true)
            case .notDetermined:
                self.center.requestAuthorization(options: [.alert, .sound]) { granted, error in
                    if let error {
                        if self.isNotificationsNotAllowed(error) {
                            self.usesLegacyFallback = true
                            self.onPermissionRequired?(true)
                        } else {
                            self.onError?("Could not request notification permission: \(error)")
                        }
                    } else {
                        self.onPermissionRequired?(!granted)
                    }
                }
            @unknown default:
                self.onError?("Unknown Skein Link notification authorization state")
            }
        }
    }

    func present(
        appId: String,
        appName: String,
        title: String,
        body: String,
        appIconPng: Data? = nil,
        notificationId: String = "",
        notificationPostTime: Int64 = 0,
        canOpenOnPhone: Bool = false,
        canReply: Bool = false,
        canMarkRead: Bool = false,
        canArchive: Bool = false,
        playSound: Bool = true
    ) {
        guard let token = deliveryGate.token() else { return }
        center.getNotificationSettings { [weak self] settings in
            guard let self else { return }
            switch settings.authorizationStatus {
            case .authorized, .provisional, .ephemeral:
                self.onPermissionRequired?(false)
                self.enqueue(
                    token: token,
                    appId: appId,
                    appName: appName,
                    title: title,
                    body: body,
                    appIconPng: appIconPng,
                    notificationId: notificationId,
                    notificationPostTime: notificationPostTime,
                    canOpenOnPhone: canOpenOnPhone,
                    canReply: canReply,
                    canMarkRead: canMarkRead,
                    canArchive: canArchive,
                    playSound: playSound
                )
            case .notDetermined:
                if self.usesLegacyFallback {
                    self.registerWithLegacyCenter(
                        token: token,
                        appName: appName,
                        title: title,
                        body: body,
                        playSound: playSound
                    )
                    self.onPermissionRequired?(true)
                    return
                }
                self.center.requestAuthorization(options: [.alert, .sound]) { granted, error in
                    if let error {
                        if self.isNotificationsNotAllowed(error) {
                            self.usesLegacyFallback = true
                            self.registerWithLegacyCenter(
                                token: token,
                                appName: appName,
                                title: title,
                                body: body,
                                playSound: playSound
                            )
                            self.onPermissionRequired?(true)
                        } else {
                            self.onError?("Could not request notification permission: \(error)")
                        }
                    } else if granted {
                        self.onPermissionRequired?(false)
                        self.enqueue(
                            token: token,
                            appId: appId,
                            appName: appName,
                            title: title,
                            body: body,
                            appIconPng: appIconPng,
                            notificationId: notificationId,
                            notificationPostTime: notificationPostTime,
                            canOpenOnPhone: canOpenOnPhone,
                            canReply: canReply,
                            canMarkRead: canMarkRead,
                            canArchive: canArchive,
                            playSound: playSound
                        )
                    } else {
                        self.onPermissionRequired?(true)
                    }
                }
            case .denied:
                self.onPermissionRequired?(true)
            @unknown default:
                self.onError?("Unknown Skein Link notification authorization state")
            }
        }
    }

    func presentScreenMirrorRequest(deviceName: String, playSound: Bool = true) {
        guard let token = deliveryGate.token() else { return }
        center.getNotificationSettings { [weak self] settings in
            guard let self else { return }
            switch settings.authorizationStatus {
            case .authorized, .provisional, .ephemeral:
                self.enqueueScreenMirrorRequest(deviceName: deviceName, playSound: playSound, token: token)
            case .notDetermined:
                self.center.requestAuthorization(options: [.alert, .sound]) { granted, error in
                    if granted {
                        self.onPermissionRequired?(false)
                        self.enqueueScreenMirrorRequest(deviceName: deviceName, playSound: playSound, token: token)
                    } else if let error, !self.isNotificationsNotAllowed(error) {
                        self.onError?("Could not request notification permission: \(error)")
                    } else {
                        self.onPermissionRequired?(true)
                    }
                }
            case .denied:
                self.onPermissionRequired?(true)
            @unknown default:
                self.onError?("Unknown Skein Link notification authorization state")
            }
        }
    }

    func presentReplyFailure() {
        presentReplyNotice(
            title: String(localized: "Could not send reply"),
            body: String(localized: "Open the conversation on your Android and try again")
        )
    }

    func presentReplyUnconfirmed() {
        presentReplyNotice(
            title: String(localized: "Reply not confirmed"),
            body: String(localized: "Check the conversation on your Android before trying again")
        )
    }

    private func presentReplyNotice(title: String, body: String) {
        guard let token = deliveryGate.token() else { return }
        let content = UNMutableNotificationContent()
        content.title = title
        content.body = body
        content.sound = .default
        add(UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil), token: token) { [weak self] error in
            if let error { self?.onError?("Could not show reply failure: \(error)") }
        }
    }

    func presentOneTimeCodeCopied(requestId: String, expiresAt: Int64) {
        guard let token = deliveryGate.token() else { return }
        center.getNotificationSettings { [weak self] settings in
            guard let self else { return }
            switch settings.authorizationStatus {
            case .authorized, .provisional, .ephemeral:
                self.onPermissionRequired?(false)
                self.enqueueOneTimeCodeCopied(requestId: requestId, expiresAt: expiresAt, token: token)
            case .notDetermined:
                self.center.requestAuthorization(options: [.alert]) { granted, error in
                    if granted {
                        self.onPermissionRequired?(false)
                        self.enqueueOneTimeCodeCopied(requestId: requestId, expiresAt: expiresAt, token: token)
                    } else if let error, !self.isNotificationsNotAllowed(error) {
                        self.onError?("Could not request notification permission: \(error)")
                    } else {
                        self.onPermissionRequired?(true)
                    }
                }
            case .denied:
                self.onPermissionRequired?(true)
            @unknown default:
                self.onError?("Unknown Skein Link notification authorization state")
            }
        }
    }

    private func enqueueOneTimeCodeCopied(requestId: String, expiresAt: Int64, token: NotificationDeliveryGate.Token) {
        guard deliveryGate.allows(token) else { return }
        let now = Self.currentTimeMilliseconds
        guard expiresAt > now else {
            oneTimeCodeLogger.info("One-time code event expired before notification delivery")
            return
        }
        let identifier = Self.oneTimeCodeNotificationPrefix + requestId
        let content = UNMutableNotificationContent()
        content.title = String(localized: "Verification code copied")
        content.body = String(localized: "The code is already in the clipboard. Paste it into the field you need.")
        add(UNNotificationRequest(identifier: identifier, content: content, trigger: nil), token: token) { [weak self] error in
            guard let self, let error else { return }
            if self.isNotificationsNotAllowed(error) {
                self.onPermissionRequired?(true)
            } else {
                self.onError?("Could not show a one-time code: \(error)")
            }
        }
        oneTimeCodeLogger.info("One-time code copied notification queued")
        DispatchQueue.main.asyncAfter(deadline: .now() + TimeInterval(expiresAt - now) / 1_000) { [weak self] in
            self?.center.removeDeliveredNotifications(withIdentifiers: [identifier])
        }
    }

    private func removeOneTimeCodeNotificationsFromPreviousRun() {
        center.getDeliveredNotifications { [center] notifications in
            let identifiers = notifications.compactMap { notification in
                notification.request.identifier.hasPrefix(Self.oneTimeCodeNotificationPrefix)
                    ? notification.request.identifier
                    : nil
            }
            if !identifiers.isEmpty { center.removeDeliveredNotifications(withIdentifiers: identifiers) }
        }
    }

    private static var currentTimeMilliseconds: Int64 {
        Int64(Date().timeIntervalSince1970 * 1_000)
    }

    private func enqueueScreenMirrorRequest(deviceName: String, playSound: Bool, token: NotificationDeliveryGate.Token) {
        guard deliveryGate.allows(token) else { return }
        let content = UNMutableNotificationContent()
        content.title = String(localized: "Screen streaming request")
        content.body = String(
            format: String(localized: "%@ wants to stream this Mac's screen"),
            deviceName
        )
        content.sound = playSound ? .default : nil
        content.categoryIdentifier = Self.screenMirrorRequestCategoryIdentifier
        content.userInfo[Self.screenMirrorRequestKey] = true
        add(UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil), token: token) {
            [weak self] error in
            guard let self, let error else { return }
            if self.isNotificationsNotAllowed(error) {
                self.onPermissionRequired?(true)
            } else {
                self.onError?("Could not show screen streaming request: \(error)")
            }
        }
    }

    private func enqueue(
        token: NotificationDeliveryGate.Token,
        appId: String,
        appName: String,
        title: String,
        body: String,
        appIconPng: Data?,
        notificationId: String,
        notificationPostTime: Int64,
        canOpenOnPhone: Bool,
        canReply: Bool,
        canMarkRead: Bool,
        canArchive: Bool,
        playSound: Bool
    ) {
        guard deliveryGate.allows(token) else { return }
        let content = UNMutableNotificationContent()
        content.title = title
        content.subtitle = appName
        content.body = body
        content.sound = playSound ? .default : nil
        if let appIconPng, !appIconPng.isEmpty {
            do {
                content.attachments = [try attachmentStore.attachment(appId: appId, iconPng: appIconPng)]
            } catch {
                NotificationAttachmentStore.logger.error(
                    "Could not attach Android app icon: \(error.localizedDescription, privacy: .public)"
                )
            }
        }
        if !notificationId.isEmpty {
            content.userInfo[Self.androidNotificationIdKey] = notificationId
            content.userInfo[Self.androidNotificationPostTimeKey] = notificationPostTime
            let flags = mirroredNotificationActionFlags(
                canReply: canReply,
                canMarkRead: canMarkRead,
                canArchive: canArchive,
                canOpenOnPhone: canOpenOnPhone
            )
            if flags != 0 { content.categoryIdentifier = "skeinlink.mirrored.\(flags)" }
        }

        let request = UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil)
        add(request, token: token) { [weak self] error in
            guard let self, let error else { return }
            if self.isNotificationsNotAllowed(error) {
                self.usesLegacyFallback = true
                self.registerWithLegacyCenter(
                    token: token,
                    appName: appName,
                    title: title,
                    body: body,
                    playSound: playSound
                )
                self.onPermissionRequired?(true)
            } else {
                self.onError?("Could not show mirrored notification: \(error)")
            }
        }
    }

    private func registerWithLegacyCenter(token: NotificationDeliveryGate.Token, appName: String, title: String, body: String, playSound: Bool) {
        DispatchQueue.main.async { [weak self, legacyCenter] in
            guard let self else { return }
            self.deliveryGate.performIfAllowed(token) {
                let notification = NSUserNotification()
                notification.title = title
                notification.subtitle = appName
                notification.informativeText = body
                notification.soundName = playSound ? NSUserNotificationDefaultSoundName : nil
                legacyCenter.deliver(notification)
            }
        }
    }

    private func add(
        _ request: UNNotificationRequest,
        token: NotificationDeliveryGate.Token,
        completion: @escaping (Error?) -> Void
    ) {
        guard let content = request.content.mutableCopy() as? UNMutableNotificationContent else { return }
        content.userInfo[Self.deliveryGenerationKey] = token.generation
        let tagged = UNNotificationRequest(identifier: request.identifier, content: content, trigger: request.trigger)
        deliveryGate.performIfAllowed(token) {
            center.add(tagged) { [weak self] error in
                guard let self else { return }
                guard self.deliveryGate.allows(token) else {
                    self.center.removePendingNotificationRequests(withIdentifiers: [request.identifier])
                    self.center.removeDeliveredNotifications(withIdentifiers: [request.identifier])
                    return
                }
                completion(error)
            }
        }
    }

    private func isNotificationsNotAllowed(_ error: Error) -> Bool {
        let error = error as NSError
        return error.domain == UNErrorDomain && error.code == UNError.Code.notificationsNotAllowed.rawValue
    }

    private var usesLegacyFallback: Bool {
        get {
            fallbackLock.lock()
            defer { fallbackLock.unlock() }
            return _usesLegacyFallback
        }
        set {
            fallbackLock.lock()
            _usesLegacyFallback = newValue
            fallbackLock.unlock()
        }
    }

    func userNotificationCenter(
        _ center: UNUserNotificationCenter,
        willPresent notification: UNNotification,
        withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void
    ) {
        guard let generation = notification.request.content.userInfo[Self.deliveryGenerationKey] as? UInt64,
              deliveryGate.allows(.init(generation: generation)) else {
            completionHandler([])
            return
        }
        completionHandler([.banner, .sound])
    }

    func userNotificationCenter(
        _ center: UNUserNotificationCenter,
        didReceive response: UNNotificationResponse,
        withCompletionHandler completionHandler: @escaping () -> Void
    ) {
        defer { completionHandler() }
        if response.notification.request.content.userInfo[Self.screenMirrorRequestKey] as? Bool == true {
            onOpenScreenMirror?()
            return
        }
        if response.actionIdentifier == Self.replyActionIdentifier,
           let notificationId = response.notification.request.content.userInfo[Self.androidNotificationIdKey] as? String,
           !notificationId.isEmpty,
           let text = (response as? UNTextInputNotificationResponse)?.userText,
           !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            onReplyToNotification?(notificationId, text)
            return
        }
        if let notificationId = response.notification.request.content.userInfo[Self.androidNotificationIdKey] as? String,
           let postTime = response.notification.request.content.userInfo[Self.androidNotificationPostTimeKey] as? Int64,
           !notificationId.isEmpty, postTime > 0 {
            if response.actionIdentifier == Self.markReadActionIdentifier {
                onQuickAction?(notificationId, postTime, "mark_read", response.notification.request.identifier)
                return
            }
            if response.actionIdentifier == Self.archiveActionIdentifier {
                onQuickAction?(notificationId, postTime, "archive", response.notification.request.identifier)
                return
            }
            if response.actionIdentifier == Self.closeActionIdentifier {
                onQuickAction?(notificationId, postTime, "close", response.notification.request.identifier)
                return
            }
        }
        guard
            response.actionIdentifier == Self.openOnPhoneActionIdentifier,
            let notificationId = response.notification.request.content.userInfo[Self.androidNotificationIdKey] as? String,
            !notificationId.isEmpty
        else { return }
        onOpenOnPhone?(notificationId)
    }

    func dismissDeliveredNotification(identifier: String) {
        center.removeDeliveredNotifications(withIdentifiers: [identifier])
    }

}

struct NotificationAttachmentStore {
    static let logger = Logger(subsystem: "com.skeinlink.mac", category: "notifications")

    private let directory: URL

    init(directory: URL? = nil) {
        self.directory = directory ?? FileManager.default
            .urls(for: .cachesDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("SkeinLink/NotificationIcons", isDirectory: true)
    }

    func attachment(appId: String, iconPng: Data) throws -> UNNotificationAttachment {
        let url = try cacheIcon(appId: appId, iconPng: iconPng)
        return try UNNotificationAttachment(identifier: appId, url: url)
    }

    func cacheIcon(appId _: String, iconPng: Data) throws -> URL {
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        let digest = SHA256.hash(data: iconPng).map { String(format: "%02x", $0) }.joined()
        let url = directory.appendingPathComponent("\(digest).png", isDirectory: false)
        if !FileManager.default.fileExists(atPath: url.path) {
            try iconPng.write(to: url, options: .atomic)
        }
        return url
    }
}

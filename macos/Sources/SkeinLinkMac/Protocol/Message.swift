import Foundation

struct NotificationAppInfo: Equatable {
    let appId: String
    let appName: String
    let iconPng: Data

    var fieldsCBOR: CBORValue {
        .map([
            ("appId", .text(appId)),
            ("appName", .text(appName)),
            ("iconPng", .bytes([UInt8](iconPng))),
        ])
    }
}

struct SyncFolderEntry: Codable, Equatable {
    let relativePath: String
    let sizeBytes: Int64
    let modifiedAt: Int64
    let sha256: String?
    let baseSha256: String?
    let versionId: String
    let deleted: Bool

    var fieldsCBOR: CBORValue {
        var fields: [(String, CBORValue)] = [
            ("relativePath", .text(relativePath)),
            ("sizeBytes", .signed(sizeBytes)),
            ("modifiedAt", .signed(modifiedAt)),
        ]
        if let sha256 { fields.append(("sha256", .text(sha256))) }
        if let baseSha256 { fields.append(("baseSha256", .text(baseSha256))) }
        fields.append(("versionId", .text(versionId)))
        if deleted { fields.append(("deleted", .bool(true))) }
        return .map(fields)
    }
}

struct StorageEntry: Equatable, Identifiable {
    let entryId: String
    let name: String
    let mimeType: String
    let sizeBytes: Int64
    let modifiedAt: Int64
    let isDirectory: Bool
    var takenAt: Int64 = 0
    var addedAt: Int64 = 0

    var id: String { entryId }

    var fieldsCBOR: CBORValue {
        var fields: [(String, CBORValue)] = [
            ("entryId", .text(entryId)),
            ("name", .text(name)),
            ("mimeType", .text(mimeType)),
            ("sizeBytes", .signed(sizeBytes)),
            ("modifiedAt", .signed(modifiedAt)),
            ("isDirectory", .bool(isDirectory)),
        ]
        if takenAt != 0 {
            fields.append(("takenAt", .signed(takenAt)))
        }
        if addedAt != 0 {
            fields.append(("addedAt", .signed(addedAt)))
        }
        return .map(fields)
    }
}

struct ContactPhone: Equatable, Identifiable {
    let label: String
    let number: String
    var id: String { "\(label):\(number)" }
    var fieldsCBOR: CBORValue { .map([("label", .text(label)), ("number", .text(number))]) }
}

struct ContactInfo: Equatable, Identifiable {
    let contactId: String
    let displayName: String
    let phones: [ContactPhone]
    let photoThumbnail: Data?

    init(contactId: String, displayName: String, phones: [ContactPhone], photoThumbnail: Data? = nil) {
        self.contactId = contactId
        self.displayName = displayName
        self.phones = phones
        self.photoThumbnail = photoThumbnail
    }

    var id: String { contactId }
    var fieldsCBOR: CBORValue {
        var fields: [(String, CBORValue)] = [
            ("contactId", .text(contactId)),
            ("displayName", .text(displayName)),
            ("phones", .array(phones.map(\.fieldsCBOR))),
        ]
        if let photoThumbnail {
            fields.append(("photoThumbnail", .bytes([UInt8](photoThumbnail))))
        }
        return .map(fields)
    }
}

struct SmsConversation: Equatable, Identifiable {
    let threadId: String
    let address: String
    let displayName: String
    let preview: String
    let timestamp: Int64
    let unreadCount: Int
    let photoThumbnail: Data?

    init(
        threadId: String,
        address: String,
        displayName: String,
        preview: String,
        timestamp: Int64,
        unreadCount: Int,
        photoThumbnail: Data? = nil
    ) {
        self.threadId = threadId
        self.address = address
        self.displayName = displayName
        self.preview = preview
        self.timestamp = timestamp
        self.unreadCount = unreadCount
        self.photoThumbnail = photoThumbnail
    }

    var id: String { threadId.isEmpty ? "address:\(address)" : threadId }
    var fieldsCBOR: CBORValue {
        var fields: [(String, CBORValue)] = [
            ("threadId", .text(threadId)), ("address", .text(address)),
            ("displayName", .text(displayName)), ("preview", .text(preview)),
            ("timestamp", .signed(timestamp)), ("unreadCount", .signed(Int64(unreadCount))),
        ]
        if let photoThumbnail {
            fields.append(("photoThumbnail", .bytes([UInt8](photoThumbnail))))
        }
        return .map(fields)
    }
}

struct SmsItem: Equatable, Identifiable {
    let messageId: String
    let body: String
    let timestamp: Int64
    let outgoing: Bool
    let attachmentData: Data?
    let attachmentMimeType: String?
    let attachmentName: String?
    init(messageId: String, body: String, timestamp: Int64, outgoing: Bool,
         attachmentData: Data? = nil, attachmentMimeType: String? = nil,
         attachmentName: String? = nil) {
        self.messageId = messageId
        self.body = body
        self.timestamp = timestamp
        self.outgoing = outgoing
        self.attachmentData = attachmentData
        self.attachmentMimeType = attachmentMimeType
        self.attachmentName = attachmentName
    }
    var id: String { messageId }
    var fieldsCBOR: CBORValue {
        var fields: [(String, CBORValue)] = [
            ("messageId", .text(messageId)), ("body", .text(body)),
            ("timestamp", .signed(timestamp)), ("outgoing", .bool(outgoing)),
        ]
        if let attachmentData { fields.append(("attachmentData", .bytes([UInt8](attachmentData)))) }
        if let attachmentMimeType { fields.append(("attachmentMimeType", .text(attachmentMimeType))) }
        if let attachmentName { fields.append(("attachmentName", .text(attachmentName))) }
        return .map(fields)
    }
}

struct CalendarEventInfo: Equatable, Identifiable {
    let eventId: String
    let calendarId: String
    let calendarTitle: String
    let title: String
    let notes: String
    let location: String
    let startAt: Int64
    let endAt: Int64
    let allDay: Bool
    let timeZoneId: String
    let updatedAt: Int64

    var id: String { eventId }

    var fieldsCBOR: CBORValue {
        var fields: [(String, CBORValue)] = [
            ("eventId", .text(eventId)),
            ("calendarId", .text(calendarId)),
            ("calendarTitle", .text(calendarTitle)),
            ("title", .text(title)),
        ]
        if !notes.isEmpty { fields.append(("notes", .text(notes))) }
        if !location.isEmpty { fields.append(("location", .text(location))) }
        fields.append(("startAt", .signed(startAt)))
        fields.append(("endAt", .signed(endAt)))
        if allDay { fields.append(("allDay", .bool(true))) }
        if !timeZoneId.isEmpty { fields.append(("timeZoneId", .text(timeZoneId))) }
        if updatedAt != 0 { fields.append(("updatedAt", .signed(updatedAt))) }
        return .map(fields)
    }
}

struct CalendarInfo: Equatable, Identifiable {
    let calendarId: String
    let title: String

    var id: String { calendarId }
    var fieldsCBOR: CBORValue {
        .map([("calendarId", .text(calendarId)), ("title", .text(title))])
    }
}

struct ReminderListInfo: Equatable, Identifiable {
    let listId: String
    let title: String

    var id: String { listId }
    var fieldsCBOR: CBORValue {
        .map([("listId", .text(listId)), ("title", .text(title))])
    }
}

struct ReminderInfo: Equatable, Identifiable {
    let reminderId: String
    let listId: String
    let listTitle: String
    let title: String
    let notes: String
    let dueAt: Int64?
    let dueHasTime: Bool
    let dueTimeZoneId: String
    let completed: Bool
    let completedAt: Int64?
    let priority: Int
    let updatedAt: Int64

    var id: String { reminderId }

    var fieldsCBOR: CBORValue {
        var fields: [(String, CBORValue)] = [
            ("reminderId", .text(reminderId)),
            ("listId", .text(listId)),
            ("listTitle", .text(listTitle)),
            ("title", .text(title)),
        ]
        if !notes.isEmpty { fields.append(("notes", .text(notes))) }
        if let dueAt { fields.append(("dueAt", .signed(dueAt))) }
        if dueHasTime { fields.append(("dueHasTime", .bool(true))) }
        if !dueTimeZoneId.isEmpty { fields.append(("dueTimeZoneId", .text(dueTimeZoneId))) }
        if completed { fields.append(("completed", .bool(true))) }
        if let completedAt { fields.append(("completedAt", .signed(completedAt))) }
        if priority != 0 { fields.append(("priority", .signed(Int64(priority)))) }
        if updatedAt != 0 { fields.append(("updatedAt", .signed(updatedAt))) }
        return .map(fields)
    }
}

struct MusicState: Equatable {
    let sessionId: String
    let packageName: String
    let appName: String
    let title: String
    let artist: String
    let isPlaying: Bool
    let canPlayPause: Bool
    let canSkipPrevious: Bool
    let canSkipNext: Bool
    let canLike: Bool
    let canDislike: Bool
    let isLiked: Bool
    let isDisliked: Bool
    let canSeekTo: Bool
    let canSetVolume: Bool
    let volumeLevel: Int
    let volumeMin: Int
    let volumeMax: Int
    let positionMs: Int64
    let durationMs: Int64
    let artworkJpeg: Data

    var fieldsCBOR: CBORValue {
        var fields: [(String, CBORValue)] = [
            ("sessionId", .text(sessionId)), ("packageName", .text(packageName)),
            ("appName", .text(appName)), ("title", .text(title)), ("artist", .text(artist)),
            ("isPlaying", .bool(isPlaying)), ("canPlayPause", .bool(canPlayPause)),
            ("canSkipPrevious", .bool(canSkipPrevious)), ("canSkipNext", .bool(canSkipNext)),
            ("canLike", .bool(canLike)), ("canDislike", .bool(canDislike)),
            ("isLiked", .bool(isLiked)), ("isDisliked", .bool(isDisliked)),
            ("canSeekTo", .bool(canSeekTo)), ("canSetVolume", .bool(canSetVolume)),
            ("volumeLevel", .signed(Int64(volumeLevel))),
            ("volumeMin", .signed(Int64(volumeMin))),
            ("volumeMax", .signed(Int64(volumeMax))),
            ("positionMs", .signed(positionMs)), ("durationMs", .signed(durationMs)),
        ]
        if !artworkJpeg.isEmpty { fields.append(("artworkJpeg", .bytes([UInt8](artworkJpeg)))) }
        return .map(fields)
    }
}

struct MirrorFeedback: Equatable {
    let direction: String
    let presentationTimeUs: Int64
    let receivedFrames: Int
    let droppedFrames: Int
    let intervalMillis: Int
}

enum Message: Equatable {
    case clipboard(text: String, timestamp: Int64, eventId: String, originDeviceId: String)
    case clipboardImage(data: Data, mimeType: String, timestamp: Int64, eventId: String, originDeviceId: String)
    case wallpaperPreview(jpegData: Data)
    case notification(
        appId: String,
        appName: String,
        title: String,
        body: String,
        timestamp: Int64,
        notificationId: String,
        canOpenOnPhone: Bool,
        canReply: Bool,
        canMarkRead: Bool = false,
        canArchive: Bool = false,
        isDoNotDisturbActive: Bool
    )
    case oneTimeCode(code: String, requestId: String, createdAt: Int64, expiresAt: Int64)
    case musicState(MusicState)
    case musicCommand(sessionId: String, requestId: String, createdAt: Int64, action: String,
                      positionMs: Int64?, volumeLevel: Int?)
    case notificationAction(notificationId: String)
    case notificationReply(notificationId: String, requestId: String, createdAt: Int64, text: String)
    case notificationReplyResult(requestId: String, accepted: Bool, error: String)
    case notificationQuickAction(notificationId: String, requestId: String, createdAt: Int64, sourcePostTime: Int64, action: String)
    case notificationQuickActionResult(requestId: String, accepted: Bool, error: String)
    case notificationAppCatalog(
        catalogId: String,
        deviceName: String,
        pageIndex: Int,
        pageCount: Int,
        apps: [NotificationAppInfo]
    )
    case syncSettings(
        historyLimit: Int,
        clipboardSyncEnabled: Bool,
        notificationsEnabled: Bool,
        disabledNotificationAppIds: [String],
        updatedAt: Int64,
        originDeviceId: String,
        transportPriority: [String],
        autoHotspotWhenNoLan: Bool,
        cloudFallbackEnabled: Bool?,
        calendarSyncEnabled: Bool?,
        reminderSyncEnabled: Bool?,
        calendarSyncIntervalMinutes: Int?,
        androidMicrophoneEnabled: Bool?,
        androidMicrophoneError: String?,
        androidCameraEnabled: Bool? = nil,
        androidCameraError: String? = nil,
        mediaImportEnabled: Bool? = nil,
        mediaImportMode: String? = nil,
        mediaImportSince: Int64? = nil,
        oneTimeCodeEnabled: Bool? = nil,
        relayAddress: String? = nil,
        relayUpdatedAt: Int64? = nil
    )
    case calendarSyncSchedule(nextSyncAt: Int64)
    case peerStatus(batteryLevel: Int?, timestamp: Int64, isCharging: Bool? = nil,
                    isDoNotDisturbActive: Bool? = nil, hasNotificationPolicyAccess: Bool? = nil,
                    ringerMode: String? = nil, peerPlatform: String? = nil)
    case phoneModeCommand(requestId: String, createdAt: Int64, mode: String, value: String)
    case findPhoneCommand(requestId: String, action: String, sessionId: String)
    case findPhoneState(requestId: String, sessionId: String, active: Bool, error: String?)
    case remoteScanRequest(requestId: String, expiresAt: Int64, mode: String = "code")
    case remoteScanResult(requestId: String, kind: String, format: String, value: String, error: String?)
    case linkHandoff(requestId: String, url: String, createdAt: Int64)
    case bleIdentity(staticPublicKey: Data)
    case dataTunnelOpen(service: String, requestId: String)
    case fileOffer(
        transferId: String,
        fileName: String,
        mimeType: String,
        sizeBytes: Int64,
        downloadToken: String,
        serverPort: Int
    )
    case fileResult(transferId: String, success: Bool, error: String?)
    case syncFolderBatch(batchId: String, originDeviceId: String, createdAt: Int64, entries: [SyncFolderEntry])
    case storageListRequest(requestId: String, directoryId: String, offset: Int, limit: Int, mediaSyncSince: Int64? = nil)
    case storageListResponse(
        requestId: String,
        directoryId: String,
        parentDirectoryId: String,
        directoryName: String,
        offset: Int,
        totalCount: Int,
        entries: [StorageEntry],
        error: String?
    )
    case storageDownloadRequest(requestId: String, transferId: String, entryId: String, previewOnly: Bool, silent: Bool)
    case storageDownloadResult(requestId: String, transferId: String, success: Bool, error: String?)
    case storageThumbnailRequest(requestId: String, entryId: String, maxPixelSize: Int)
    case storageThumbnailResult(requestId: String, entryId: String, imageData: Data, mimeType: String, error: String?)
    case storageMutationRequest(
        requestId: String,
        action: String,
        entryIds: [String],
        destinationDirectoryId: String,
        newName: String
    )
    case storageMutationResult(requestId: String, success: Bool, error: String?)
    case storageUploadRequest(
        requestId: String,
        transferId: String,
        destinationDirectoryId: String,
        fileName: String,
        mimeType: String,
        sizeBytes: Int64,
        downloadToken: String,
        serverPort: Int
    )
    case storageUploadResult(requestId: String, transferId: String, success: Bool, error: String?)
    case dataPermissionStatusRequest(requestId: String)
    case dataPermissionStatus(requestId: String, files: Bool, photos: Bool, contacts: Bool)
    case openAppSettings
    case mirrorFeedback(MirrorFeedback)
    case mirrorRequest(requestId: String, direction: String)
    case mirrorState(direction: String, state: String, startedAt: Int64, deviceName: String, error: String?)
    case remoteControl(
        requestId: String,
        action: String,
        startX: Int,
        startY: Int,
        endX: Int,
        endY: Int,
        durationMs: Int,
        text: String
    )
    case remoteControlResult(requestId: String, accepted: Bool, error: String?)
    case hotspotRequest(requestId: String)
    case hotspotCredentials(requestId: String, ssid: String, passphrase: String, error: String?)
    case hotspotStop(requestId: String)
    case hotspotStatus(active: Bool)
    case calendarSnapshotRequest(requestId: String)
    case calendarSnapshotPage(
        syncId: String,
        pageIndex: Int,
        pageCount: Int,
        generatedAt: Int64,
        calendars: [CalendarInfo],
        events: [CalendarEventInfo],
        error: String?
    )
    case calendarMutation(
        requestId: String,
        localKey: String,
        eventId: String,
        calendarId: String,
        reminder: Bool,
        deleted: Bool,
        title: String,
        notes: String,
        location: String,
        startAt: Int64,
        endAt: Int64,
        allDay: Bool,
        timeZoneId: String,
        updatedAt: Int64
    )
    case calendarMutationResult(
        requestId: String,
        localKey: String,
        eventId: String,
        accepted: Bool,
        error: String?
    )
    case reminderSnapshotRequest(requestId: String)
    case reminderSnapshotPage(
        syncId: String,
        pageIndex: Int,
        pageCount: Int,
        generatedAt: Int64,
        lists: [ReminderListInfo],
        reminders: [ReminderInfo],
        error: String?
    )
    case contactListRequest(requestId: String, query: String)
    case contactList(requestId: String, contacts: [ContactInfo], error: String?)
    case smsThreadsRequest(requestId: String)
    case smsThreads(requestId: String, threads: [SmsConversation], error: String?)
    case smsThreadRequest(requestId: String, threadId: String, address: String)
    case smsThread(requestId: String, threadId: String, address: String, displayName: String, messages: [SmsItem], error: String?)
    case sendSms(requestId: String, address: String, text: String)
    case sendMms(
        requestId: String,
        address: String,
        text: String,
        downloadToken: String,
        fileName: String,
        mimeType: String,
        sizeBytes: Int64,
        serverPort: Int
    )
    case sendSmsResult(requestId: String, accepted: Bool, error: String?)
    case smsChanged(timestamp: Int64)
    case callState(
        state: String,
        phoneNumber: String,
        displayName: String,
        startedAt: Int64,
        isDoNotDisturbActive: Bool
    )
    case callAction(requestId: String, action: String)
    case contactSave(requestId: String, contactId: String, displayName: String, phones: [ContactPhone])
    case contactSaveResult(requestId: String, contactId: String, accepted: Bool, contact: ContactInfo?, error: String?)
    case contactDelete(requestId: String, contactId: String)
    case contactDeleteResult(requestId: String, contactId: String, accepted: Bool, error: String?)
    case smsDelete(requestId: String, messageId: String)
    case smsDeleteResult(requestId: String, messageId: String, accepted: Bool, error: String?)
    case placeCall(requestId: String, number: String)
    case callActionResult(requestId: String, accepted: Bool, error: String?)
    case unpair

    var serialName: String {
        switch self {
        case .clipboard: return "clipboard"
        case .clipboardImage: return "clipboard_image"
        case .wallpaperPreview: return "wallpaper_preview"
        case .notification: return "notification"
        case .oneTimeCode: return "one_time_code"
        case .musicState: return "music_state"
        case .musicCommand: return "music_command"
        case .notificationAction: return "notification_action"
        case .notificationReply: return "notification_reply"
        case .notificationReplyResult: return "notification_reply_result"
        case .notificationQuickAction: return "notification_quick_action"
        case .notificationQuickActionResult: return "notification_quick_action_result"
        case .notificationAppCatalog: return "notification_app_catalog"
        case .syncSettings: return "sync_settings"
        case .calendarSyncSchedule: return "calendar_sync_schedule"
        case .peerStatus: return "peer_status"
        case .phoneModeCommand: return "phone_mode_command"
        case .findPhoneCommand: return "find_phone_command"
        case .findPhoneState: return "find_phone_state"
        case .remoteScanRequest: return "remote_scan_request"
        case .remoteScanResult: return "remote_scan_result"
        case .linkHandoff: return "link_handoff"
        case .bleIdentity: return "ble_identity"
        case .dataTunnelOpen: return "data_tunnel_open"
        case .fileOffer: return "file_offer"
        case .fileResult: return "file_result"
        case .syncFolderBatch: return "sync_folder_batch"
        case .storageListRequest: return "storage_list_request"
        case .storageListResponse: return "storage_list_response"
        case .storageDownloadRequest: return "storage_download_request"
        case .storageDownloadResult: return "storage_download_result"
        case .storageThumbnailRequest: return "storage_thumbnail_request"
        case .storageThumbnailResult: return "storage_thumbnail_result"
        case .storageMutationRequest: return "storage_mutation_request"
        case .storageMutationResult: return "storage_mutation_result"
        case .storageUploadRequest: return "storage_upload_request"
        case .storageUploadResult: return "storage_upload_result"
        case .dataPermissionStatusRequest: return "data_permission_status_request"
        case .dataPermissionStatus: return "data_permission_status"
        case .openAppSettings: return "open_app_settings"
        case .mirrorFeedback: return "mirror_feedback"
        case .mirrorRequest: return "mirror_request"
        case .mirrorState: return "mirror_state"
        case .remoteControl: return "remote_control"
        case .remoteControlResult: return "remote_control_result"
        case .hotspotRequest: return "hotspot_request"
        case .hotspotCredentials: return "hotspot_credentials"
        case .hotspotStop: return "hotspot_stop"
        case .hotspotStatus: return "hotspot_status"
        case .calendarSnapshotRequest: return "calendar_snapshot_request"
        case .calendarSnapshotPage: return "calendar_snapshot_page"
        case .calendarMutation: return "calendar_mutation"
        case .calendarMutationResult: return "calendar_mutation_result"
        case .reminderSnapshotRequest: return "reminder_snapshot_request"
        case .reminderSnapshotPage: return "reminder_snapshot_page"
        case .contactListRequest: return "contact_list_request"
        case .contactList: return "contact_list"
        case .smsThreadsRequest: return "sms_threads_request"
        case .smsThreads: return "sms_threads"
        case .smsThreadRequest: return "sms_thread_request"
        case .smsThread: return "sms_thread"
        case .sendSms: return "send_sms"
        case .sendMms: return "send_mms"
        case .sendSmsResult: return "send_sms_result"
        case .smsChanged: return "sms_changed"
        case .callState: return "call_state"
        case .callAction: return "call_action"
        case .contactSave: return "contact_save"
        case .contactSaveResult: return "contact_save_result"
        case .contactDelete: return "contact_delete"
        case .contactDeleteResult: return "contact_delete_result"
        case .smsDelete: return "sms_delete"
        case .smsDeleteResult: return "sms_delete_result"
        case .placeCall: return "place_call"
        case .callActionResult: return "call_action_result"
        case .unpair: return "unpair"
        }
    }

    var fieldsCBOR: CBORValue {
        switch self {
        case let .clipboard(text, timestamp, eventId, originDeviceId):
            return .map([
                ("text", .text(text)),
                ("timestamp", .signed(timestamp)),
                ("eventId", .text(eventId)),
                ("originDeviceId", .text(originDeviceId)),
            ])
        case let .clipboardImage(data, mimeType, timestamp, eventId, originDeviceId):
            return .map([
                ("data", .bytes([UInt8](data))),
                ("mimeType", .text(mimeType)),
                ("timestamp", .signed(timestamp)),
                ("eventId", .text(eventId)),
                ("originDeviceId", .text(originDeviceId)),
            ])
        case let .wallpaperPreview(jpegData):
            return .map([("jpegData", .bytes([UInt8](jpegData)))])
        case let .notification(
            appId,
            appName,
            title,
            body,
            timestamp,
            notificationId,
            canOpenOnPhone,
            canReply,
            canMarkRead,
            canArchive,
            isDoNotDisturbActive
        ):
            var fields: [(String, CBORValue)] = [
                ("appId", .text(appId)),
                ("appName", .text(appName)),
                ("title", .text(title)),
                ("body", .text(body)),
                ("timestamp", .signed(timestamp)),
            ]
            if !notificationId.isEmpty { fields.append(("notificationId", .text(notificationId))) }
            if canOpenOnPhone { fields.append(("canOpenOnPhone", .bool(true))) }
            if canReply { fields.append(("canReply", .bool(true))) }
            if canMarkRead { fields.append(("canMarkRead", .bool(true))) }
            if canArchive { fields.append(("canArchive", .bool(true))) }
            if isDoNotDisturbActive { fields.append(("isDoNotDisturbActive", .bool(true))) }
            return .map(fields)
        case let .oneTimeCode(code, requestId, createdAt, expiresAt):
            return .map([
                ("code", .text(code)),
                ("requestId", .text(requestId)),
                ("createdAt", .signed(createdAt)),
                ("expiresAt", .signed(expiresAt)),
            ])
        case let .musicState(state):
            return state.fieldsCBOR
        case let .musicCommand(sessionId, requestId, createdAt, action, positionMs, volumeLevel):
            var fields: [(String, CBORValue)] = [
                ("sessionId", .text(sessionId)),
                ("requestId", .text(requestId)),
                ("createdAt", .signed(createdAt)),
                ("action", .text(action)),
            ]
            if let positionMs { fields.append(("positionMs", .signed(positionMs))) }
            if let volumeLevel { fields.append(("volumeLevel", .signed(Int64(volumeLevel)))) }
            return .map(fields)
        case let .notificationAction(notificationId):
            return .map([("notificationId", .text(notificationId))])
        case let .notificationReply(notificationId, requestId, createdAt, text):
            return .map([
                ("notificationId", .text(notificationId)),
                ("requestId", .text(requestId)),
                ("createdAt", .signed(createdAt)),
                ("text", .text(text)),
            ])
        case let .notificationReplyResult(requestId, accepted, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("accepted", .bool(accepted)),
            ]
            if !error.isEmpty { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .notificationQuickAction(notificationId, requestId, createdAt, sourcePostTime, action):
            return .map([
                ("notificationId", .text(notificationId)),
                ("requestId", .text(requestId)),
                ("createdAt", .signed(createdAt)),
                ("sourcePostTime", .signed(sourcePostTime)),
                ("action", .text(action)),
            ])
        case let .notificationQuickActionResult(requestId, accepted, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("accepted", .bool(accepted)),
            ]
            if !error.isEmpty { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .notificationAppCatalog(catalogId, deviceName, pageIndex, pageCount, apps):
            return .map([
                ("catalogId", .text(catalogId)),
                ("deviceName", .text(deviceName)),
                ("pageIndex", .signed(Int64(pageIndex))),
                ("pageCount", .signed(Int64(pageCount))),
                ("apps", .array(apps.map(\.fieldsCBOR))),
            ])
        case let .syncSettings(
            historyLimit,
            clipboardSyncEnabled,
            notificationsEnabled,
            disabledIds,
            updatedAt,
            originDeviceId,
            transportPriority,
            autoHotspotWhenNoLan,
            cloudFallbackEnabled,
            calendarSyncEnabled,
            reminderSyncEnabled,
            calendarSyncIntervalMinutes,
            androidMicrophoneEnabled,
            androidMicrophoneError,
            androidCameraEnabled,
            androidCameraError,
            mediaImportEnabled,
            mediaImportMode,
            mediaImportSince,
            oneTimeCodeEnabled,
            relayAddress,
            relayUpdatedAt
        ):
            var fields: [(String, CBORValue)] = [
                ("historyLimit", .signed(Int64(historyLimit))),
                ("clipboardSyncEnabled", .bool(clipboardSyncEnabled)),
                ("notificationsEnabled", .bool(notificationsEnabled)),
                ("disabledNotificationAppIds", .array(disabledIds.map(CBORValue.text))),
                ("updatedAt", .signed(updatedAt)),
                ("originDeviceId", .text(originDeviceId)),
            ]
            if !transportPriority.isEmpty {
                fields.append(("transportPriority", .array(transportPriority.map(CBORValue.text))))
            }
            if autoHotspotWhenNoLan {
                fields.append(("autoHotspotWhenNoLan", .bool(true)))
            }
            if let cloudFallbackEnabled {
                fields.append(("cloudFallbackEnabled", .bool(cloudFallbackEnabled)))
            }
            if let calendarSyncEnabled {
                fields.append(("calendarSyncEnabled", .bool(calendarSyncEnabled)))
            }
            if let reminderSyncEnabled {
                fields.append(("reminderSyncEnabled", .bool(reminderSyncEnabled)))
            }
            if let calendarSyncIntervalMinutes {
                fields.append(("calendarSyncIntervalMinutes", .signed(Int64(calendarSyncIntervalMinutes))))
            }
            if let androidMicrophoneError, !androidMicrophoneError.isEmpty {
                fields.append(("androidMicrophoneError", .text(androidMicrophoneError)))
            }
            if let androidMicrophoneEnabled {
                fields.append(("androidMicrophoneEnabled", .bool(androidMicrophoneEnabled)))
            }
            if let androidCameraEnabled {
                fields.append(("androidCameraEnabled", .bool(androidCameraEnabled)))
            }
            if let androidCameraError, !androidCameraError.isEmpty {
                fields.append(("androidCameraError", .text(androidCameraError)))
            }
            if let mediaImportEnabled { fields.append(("mediaImportEnabled", .bool(mediaImportEnabled))) }
            if let mediaImportMode { fields.append(("mediaImportMode", .text(mediaImportMode))) }
            if let mediaImportSince { fields.append(("mediaImportSince", .signed(mediaImportSince))) }
            if let oneTimeCodeEnabled { fields.append(("oneTimeCodeEnabled", .bool(oneTimeCodeEnabled))) }
            if let relayAddress { fields.append(("relayAddress", .text(relayAddress))) }
            if let relayUpdatedAt { fields.append(("relayUpdatedAt", .signed(relayUpdatedAt))) }
            return .map(fields)
        case let .calendarSyncSchedule(nextSyncAt):
            return .map([("nextSyncAt", .signed(nextSyncAt))])
        case let .peerStatus(batteryLevel, timestamp, isCharging, isDoNotDisturbActive,
                             hasNotificationPolicyAccess, ringerMode, peerPlatform):
            var fields: [(String, CBORValue)] = [
                ("batteryLevel", batteryLevel.map { .signed(Int64($0)) } ?? .null),
                ("timestamp", .signed(timestamp)),
            ]
            if let isCharging { fields.append(("isCharging", .bool(isCharging))) }
            if let isDoNotDisturbActive { fields.append(("isDoNotDisturbActive", .bool(isDoNotDisturbActive))) }
            if let hasNotificationPolicyAccess {
                fields.append(("hasNotificationPolicyAccess", .bool(hasNotificationPolicyAccess)))
            }
            if let ringerMode { fields.append(("ringerMode", .text(ringerMode))) }
            if let peerPlatform { fields.append(("peerPlatform", .text(peerPlatform))) }
            return .map(fields)
        case let .phoneModeCommand(requestId, createdAt, mode, value):
            return .map([
                ("requestId", .text(requestId)), ("createdAt", .signed(createdAt)),
                ("mode", .text(mode)), ("value", .text(value)),
            ])
        case let .findPhoneCommand(requestId, action, sessionId):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("action", .text(action)),
            ]
            if !sessionId.isEmpty { fields.append(("sessionId", .text(sessionId))) }
            return .map(fields)
        case let .findPhoneState(requestId, sessionId, active, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("sessionId", .text(sessionId)),
                ("active", .bool(active)),
            ]
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .remoteScanRequest(requestId, expiresAt, mode):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("expiresAt", .signed(expiresAt)),
            ]
            if mode != "code" { fields.append(("mode", .text(mode))) }
            return .map(fields)
        case let .remoteScanResult(requestId, kind, format, value, error):
            var fields: [(String, CBORValue)] = [("requestId", .text(requestId))]
            if !kind.isEmpty { fields.append(("kind", .text(kind))) }
            if !format.isEmpty { fields.append(("format", .text(format))) }
            if !value.isEmpty { fields.append(("value", .text(value))) }
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .linkHandoff(requestId, url, createdAt):
            return .map([
                ("requestId", .text(requestId)),
                ("url", .text(url)),
                ("createdAt", .signed(createdAt)),
            ])
        case let .bleIdentity(staticPublicKey):
            return .map([
                ("staticPublicKey", .bytes([UInt8](staticPublicKey)))
            ])
        case let .dataTunnelOpen(service, requestId):
            return .map([
                ("service", .text(service)),
                ("requestId", .text(requestId)),
            ])
        case let .fileOffer(transferId, fileName, mimeType, sizeBytes, downloadToken, serverPort):
            return .map([
                ("transferId", .text(transferId)),
                ("fileName", .text(fileName)),
                ("mimeType", .text(mimeType)),
                ("sizeBytes", .signed(sizeBytes)),
                ("downloadToken", .text(downloadToken)),
                ("serverPort", .signed(Int64(serverPort))),
            ])
        case let .fileResult(transferId, success, error):
            var fields: [(String, CBORValue)] = [
                ("transferId", .text(transferId)),
                ("success", .bool(success)),
            ]
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .syncFolderBatch(batchId, originDeviceId, createdAt, entries):
            return .map([
                ("batchId", .text(batchId)),
                ("originDeviceId", .text(originDeviceId)),
                ("createdAt", .signed(createdAt)),
                ("entries", .array(entries.map(\.fieldsCBOR))),
            ])
        case let .storageListRequest(requestId, directoryId, offset, limit, mediaSyncSince):
            var fields: [(String, CBORValue)] = [("requestId", .text(requestId))]
            if !directoryId.isEmpty { fields.append(("directoryId", .text(directoryId))) }
            if offset != 0 { fields.append(("offset", .signed(Int64(offset)))) }
            if limit != 250 { fields.append(("limit", .signed(Int64(limit)))) }
            if let mediaSyncSince { fields.append(("mediaSyncSince", .signed(mediaSyncSince))) }
            return .map(fields)
        case let .storageListResponse(
            requestId,
            directoryId,
            parentDirectoryId,
            directoryName,
            offset,
            totalCount,
            entries,
            error
        ):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("directoryId", .text(directoryId)),
                ("parentDirectoryId", .text(parentDirectoryId)),
                ("directoryName", .text(directoryName)),
                ("offset", .signed(Int64(offset))),
                ("totalCount", .signed(Int64(totalCount))),
                ("entries", .array(entries.map(\.fieldsCBOR))),
            ]
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .storageDownloadRequest(requestId, transferId, entryId, previewOnly, silent):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("transferId", .text(transferId)),
                ("entryId", .text(entryId)),
            ]
            if previewOnly { fields.append(("previewOnly", .bool(true))) }
            if silent { fields.append(("silent", .bool(true))) }
            return .map(fields)
        case let .storageDownloadResult(requestId, transferId, success, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("transferId", .text(transferId)),
                ("success", .bool(success)),
            ]
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .storageThumbnailRequest(requestId, entryId, maxPixelSize):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("entryId", .text(entryId)),
            ]
            if maxPixelSize != 256 { fields.append(("maxPixelSize", .signed(Int64(maxPixelSize)))) }
            return .map(fields)
        case let .storageThumbnailResult(requestId, entryId, imageData, mimeType, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("entryId", .text(entryId)),
            ]
            if !imageData.isEmpty { fields.append(("imageData", .bytes([UInt8](imageData)))) }
            if mimeType != "image/jpeg" { fields.append(("mimeType", .text(mimeType))) }
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .storageMutationRequest(requestId, action, entryIds, destinationDirectoryId, newName):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("action", .text(action)),
                ("entryIds", .array(entryIds.map(CBORValue.text))),
            ]
            if !destinationDirectoryId.isEmpty {
                fields.append(("destinationDirectoryId", .text(destinationDirectoryId)))
            }
            if !newName.isEmpty { fields.append(("newName", .text(newName))) }
            return .map(fields)
        case let .storageMutationResult(requestId, success, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("success", .bool(success)),
            ]
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .storageUploadRequest(
            requestId, transferId, destinationDirectoryId, fileName, mimeType,
            sizeBytes, downloadToken, serverPort
        ):
            return .map([
                ("requestId", .text(requestId)),
                ("transferId", .text(transferId)),
                ("destinationDirectoryId", .text(destinationDirectoryId)),
                ("fileName", .text(fileName)),
                ("mimeType", .text(mimeType)),
                ("sizeBytes", .signed(sizeBytes)),
                ("downloadToken", .text(downloadToken)),
                ("serverPort", .signed(Int64(serverPort))),
            ])
        case let .storageUploadResult(requestId, transferId, success, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("transferId", .text(transferId)),
                ("success", .bool(success)),
            ]
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .dataPermissionStatusRequest(requestId):
            return .map([("requestId", .text(requestId))])
        case let .dataPermissionStatus(requestId, files, photos, contacts):
            return .map([
                ("requestId", .text(requestId)),
                ("files", .bool(files)),
                ("photos", .bool(photos)),
                ("contacts", .bool(contacts)),
            ])
        case .openAppSettings:
            return .map([])
        case let .mirrorFeedback(feedback):
            return .map([
                ("direction", .text(feedback.direction)),
                ("presentationTimeUs", .signed(feedback.presentationTimeUs)),
                ("receivedFrames", .signed(Int64(feedback.receivedFrames))),
                ("droppedFrames", .signed(Int64(feedback.droppedFrames))),
                ("intervalMillis", .signed(Int64(feedback.intervalMillis))),
            ])
        case let .mirrorRequest(requestId, direction):
            var fields: [(String, CBORValue)] = [("requestId", .text(requestId))]
            if direction != "android_to_mac" { fields.append(("direction", .text(direction))) }
            return .map(fields)
        case let .mirrorState(direction, state, startedAt, deviceName, error):
            var fields: [(String, CBORValue)] = [
                ("direction", .text(direction)),
                ("state", .text(state)),
            ]
            if startedAt != 0 { fields.append(("startedAt", .signed(startedAt))) }
            if !deviceName.isEmpty { fields.append(("deviceName", .text(deviceName))) }
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .hotspotRequest(requestId):
            return .map([("requestId", .text(requestId))])
        case let .hotspotStop(requestId):
            return .map([("requestId", .text(requestId))])
        case let .hotspotCredentials(requestId, ssid, passphrase, error):
            var fields: [(String, CBORValue)] = [("requestId", .text(requestId))]
            if !ssid.isEmpty { fields.append(("ssid", .text(ssid))) }
            if !passphrase.isEmpty { fields.append(("passphrase", .text(passphrase))) }
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .hotspotStatus(active):
            return .map([("active", .bool(active))])
        case let .calendarSnapshotRequest(requestId):
            return .map([("requestId", .text(requestId))])
        case let .calendarSnapshotPage(syncId, pageIndex, pageCount, generatedAt, calendars, events, error):
            var fields: [(String, CBORValue)] = [
                ("syncId", .text(syncId)),
                ("pageIndex", .signed(Int64(pageIndex))),
                ("pageCount", .signed(Int64(pageCount))),
                ("generatedAt", .signed(generatedAt)),
            ]
            if !calendars.isEmpty { fields.append(("calendars", .array(calendars.map(\.fieldsCBOR)))) }
            if !events.isEmpty { fields.append(("events", .array(events.map(\.fieldsCBOR)))) }
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .calendarMutation(
            requestId, localKey, eventId, calendarId, reminder, deleted,
            title, notes, location, startAt, endAt, allDay, timeZoneId, updatedAt
        ):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("localKey", .text(localKey)),
            ]
            if !eventId.isEmpty { fields.append(("eventId", .text(eventId))) }
            if !calendarId.isEmpty { fields.append(("calendarId", .text(calendarId))) }
            if reminder { fields.append(("reminder", .bool(true))) }
            if deleted { fields.append(("deleted", .bool(true))) }
            if !title.isEmpty { fields.append(("title", .text(title))) }
            if !notes.isEmpty { fields.append(("notes", .text(notes))) }
            if !location.isEmpty { fields.append(("location", .text(location))) }
            if startAt != 0 { fields.append(("startAt", .signed(startAt))) }
            if endAt != 0 { fields.append(("endAt", .signed(endAt))) }
            if allDay { fields.append(("allDay", .bool(true))) }
            if !timeZoneId.isEmpty { fields.append(("timeZoneId", .text(timeZoneId))) }
            if updatedAt != 0 { fields.append(("updatedAt", .signed(updatedAt))) }
            return .map(fields)
        case let .calendarMutationResult(requestId, localKey, eventId, accepted, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("localKey", .text(localKey)),
                ("accepted", .bool(accepted)),
            ]
            if !eventId.isEmpty { fields.append(("eventId", .text(eventId))) }
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .reminderSnapshotRequest(requestId):
            return .map([("requestId", .text(requestId))])
        case let .reminderSnapshotPage(syncId, pageIndex, pageCount, generatedAt, lists, reminders, error):
            var fields: [(String, CBORValue)] = [
                ("syncId", .text(syncId)),
                ("pageIndex", .signed(Int64(pageIndex))),
                ("pageCount", .signed(Int64(pageCount))),
                ("generatedAt", .signed(generatedAt)),
            ]
            if !lists.isEmpty { fields.append(("lists", .array(lists.map(\.fieldsCBOR)))) }
            if !reminders.isEmpty { fields.append(("reminders", .array(reminders.map(\.fieldsCBOR)))) }
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .remoteControl(requestId, action, startX, startY, endX, endY, durationMs, text):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("action", .text(action)),
                ("startX", .signed(Int64(startX))),
                ("startY", .signed(Int64(startY))),
                ("endX", .signed(Int64(endX))),
                ("endY", .signed(Int64(endY))),
                ("durationMs", .signed(Int64(durationMs))),
            ]
            if !text.isEmpty { fields.append(("text", .text(text))) }
            return .map(fields)
        case let .remoteControlResult(requestId, accepted, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)),
                ("accepted", .bool(accepted)),
            ]
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .contactListRequest(requestId, query):
            var fields: [(String, CBORValue)] = [("requestId", .text(requestId))]
            if !query.isEmpty { fields.append(("query", .text(query))) }
            return .map(fields)
        case let .contactList(requestId, contacts, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)), ("contacts", .array(contacts.map(\.fieldsCBOR))),
            ]
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .smsThreadsRequest(requestId):
            return .map([("requestId", .text(requestId))])
        case let .smsThreads(requestId, threads, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)), ("threads", .array(threads.map(\.fieldsCBOR))),
            ]
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .smsThreadRequest(requestId, threadId, address):
            return .map([
                ("requestId", .text(requestId)), ("threadId", .text(threadId)), ("address", .text(address)),
            ])
        case let .smsThread(requestId, threadId, address, displayName, messages, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)), ("threadId", .text(threadId)),
                ("address", .text(address)), ("displayName", .text(displayName)),
                ("messages", .array(messages.map(\.fieldsCBOR))),
            ]
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .contactSave(requestId, contactId, displayName, phones):
            var fields: [(String, CBORValue)] = [("requestId", .text(requestId))]
            if !contactId.isEmpty { fields.append(("contactId", .text(contactId))) }
            fields.append(("displayName", .text(displayName)))
            if !phones.isEmpty { fields.append(("phones", .array(phones.map(\.fieldsCBOR)))) }
            return .map(fields)
        case let .contactSaveResult(requestId, contactId, accepted, contact, error):
            var fields: [(String, CBORValue)] = [("requestId", .text(requestId))]
            if !contactId.isEmpty { fields.append(("contactId", .text(contactId))) }
            fields.append(("accepted", .bool(accepted)))
            if let contact { fields.append(("contact", contact.fieldsCBOR)) }
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .contactDelete(requestId, contactId):
            return .map([("requestId", .text(requestId)), ("contactId", .text(contactId))])
        case let .contactDeleteResult(requestId, contactId, accepted, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)), ("contactId", .text(contactId)),
                ("accepted", .bool(accepted)),
            ]
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .smsDelete(requestId, messageId):
            return .map([("requestId", .text(requestId)), ("messageId", .text(messageId))])
        case let .smsDeleteResult(requestId, messageId, accepted, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)), ("messageId", .text(messageId)),
                ("accepted", .bool(accepted)),
            ]
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .placeCall(requestId, number):
            return .map([("requestId", .text(requestId)), ("number", .text(number))])
        case let .sendSms(requestId, address, text):
            return .map([("requestId", .text(requestId)), ("address", .text(address)), ("text", .text(text))])
        case let .sendMms(requestId, address, text, downloadToken, fileName, mimeType, sizeBytes, serverPort):
            return .map([
                ("requestId", .text(requestId)), ("address", .text(address)), ("text", .text(text)),
                ("downloadToken", .text(downloadToken)), ("fileName", .text(fileName)),
                ("mimeType", .text(mimeType)), ("sizeBytes", .signed(sizeBytes)),
                ("serverPort", .signed(Int64(serverPort))),
            ])
        case let .sendSmsResult(requestId, accepted, error), let .callActionResult(requestId, accepted, error):
            var fields: [(String, CBORValue)] = [
                ("requestId", .text(requestId)), ("accepted", .bool(accepted)),
            ]
            if let error { fields.append(("error", .text(error))) }
            return .map(fields)
        case let .smsChanged(timestamp):
            return .map([("timestamp", .signed(timestamp))])
        case let .callState(state, phoneNumber, displayName, startedAt, isDoNotDisturbActive):
            var fields: [(String, CBORValue)] = [("state", .text(state))]
            if !phoneNumber.isEmpty { fields.append(("phoneNumber", .text(phoneNumber))) }
            if !displayName.isEmpty { fields.append(("displayName", .text(displayName))) }
            if startedAt != 0 { fields.append(("startedAt", .signed(startedAt))) }
            if isDoNotDisturbActive { fields.append(("isDoNotDisturbActive", .bool(true))) }
            return .map(fields)
        case let .callAction(requestId, action):
            return .map([("requestId", .text(requestId)), ("action", .text(action))])
        case .unpair:
            return .map([])
        }
    }

    static func decode(discriminator: String, fields: CBORValue) throws -> Message {
        switch discriminator {
        case "clipboard":
            guard
                let text = fields.field("text")?.textValue,
                let timestamp = fields.field("timestamp")?.int64Value,
                let eventId = fields.field("eventId")?.textValue,
                let originDeviceId = fields.field("originDeviceId")?.textValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed clipboard message fields")
            }
            return .clipboard(text: text, timestamp: timestamp, eventId: eventId, originDeviceId: originDeviceId)
        case "wallpaper_preview":
            guard let bytes = fields.field("jpegData")?.bytesValue else {
                throw ProtocolError.invalidPairingPayload("malformed wallpaper_preview message fields")
            }
            return .wallpaperPreview(jpegData: Data(bytes))
        case "clipboard_image":
            guard
                let data = fields.field("data")?.bytesValue,
                let mimeType = fields.field("mimeType")?.textValue,
                let timestamp = fields.field("timestamp")?.int64Value,
                let eventId = fields.field("eventId")?.textValue,
                let originDeviceId = fields.field("originDeviceId")?.textValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed clipboard_image message fields")
            }
            return .clipboardImage(
                data: Data(data),
                mimeType: mimeType,
                timestamp: timestamp,
                eventId: eventId,
                originDeviceId: originDeviceId
            )
        case "notification":
            guard
                let appId = fields.field("appId")?.textValue,
                let appName = fields.field("appName")?.textValue,
                let title = fields.field("title")?.textValue,
                let body = fields.field("body")?.textValue,
                let timestamp = fields.field("timestamp")?.int64Value
            else {
                throw ProtocolError.invalidPairingPayload("malformed notification message fields")
            }
            return .notification(
                appId: appId,
                appName: appName,
                title: title,
                body: body,
                timestamp: timestamp,
                notificationId: fields.field("notificationId")?.textValue ?? "",
                canOpenOnPhone: fields.field("canOpenOnPhone")?.boolValue ?? false,
                canReply: fields.field("canReply")?.boolValue ?? false,
                canMarkRead: fields.field("canMarkRead")?.boolValue ?? false,
                canArchive: fields.field("canArchive")?.boolValue ?? false,
                isDoNotDisturbActive: fields.field("isDoNotDisturbActive")?.boolValue ?? false
            )
        case "one_time_code":
            guard
                let code = fields.field("code")?.textValue,
                let requestId = fields.field("requestId")?.textValue,
                let createdAt = fields.field("createdAt")?.int64Value,
                let expiresAt = fields.field("expiresAt")?.int64Value
            else {
                throw ProtocolError.invalidPairingPayload("malformed one_time_code fields")
            }
            return .oneTimeCode(code: code, requestId: requestId, createdAt: createdAt, expiresAt: expiresAt)
        case "music_state":
            guard let sessionId = fields.field("sessionId")?.textValue,
                  let packageName = fields.field("packageName")?.textValue,
                  let appName = fields.field("appName")?.textValue,
                  let title = fields.field("title")?.textValue,
                  let artist = fields.field("artist")?.textValue,
                  let isPlaying = fields.field("isPlaying")?.boolValue,
                  let canPlayPause = fields.field("canPlayPause")?.boolValue,
                  let canSkipPrevious = fields.field("canSkipPrevious")?.boolValue,
                  let canSkipNext = fields.field("canSkipNext")?.boolValue,
                  let positionMs = fields.field("positionMs")?.int64Value,
                  let durationMs = fields.field("durationMs")?.int64Value else {
                throw ProtocolError.invalidPairingPayload("malformed music_state fields")
            }
            return .musicState(MusicState(
                sessionId: sessionId, packageName: packageName, appName: appName, title: title,
                artist: artist, isPlaying: isPlaying, canPlayPause: canPlayPause,
                canSkipPrevious: canSkipPrevious, canSkipNext: canSkipNext,
                canLike: fields.field("canLike")?.boolValue ?? false,
                canDislike: fields.field("canDislike")?.boolValue ?? false,
                isLiked: fields.field("isLiked")?.boolValue ?? false,
                isDisliked: fields.field("isDisliked")?.boolValue ?? false,
                canSeekTo: fields.field("canSeekTo")?.boolValue ?? false,
                canSetVolume: fields.field("canSetVolume")?.boolValue ?? false,
                volumeLevel: fields.field("volumeLevel")?.int64Value.flatMap { Int(exactly: $0) } ?? 0,
                volumeMin: fields.field("volumeMin")?.int64Value.flatMap { Int(exactly: $0) } ?? 0,
                volumeMax: fields.field("volumeMax")?.int64Value.flatMap { Int(exactly: $0) } ?? 0,
                positionMs: positionMs, durationMs: durationMs,
                artworkJpeg: Data(fields.field("artworkJpeg")?.bytesValue ?? [])
            ))
        case "music_command":
            guard let sessionId = fields.field("sessionId")?.textValue,
                  let requestId = fields.field("requestId")?.textValue,
                  let createdAt = fields.field("createdAt")?.int64Value,
                  let action = fields.field("action")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed music_command fields")
            }
            return .musicCommand(
                sessionId: sessionId, requestId: requestId, createdAt: createdAt, action: action,
                positionMs: fields.field("positionMs")?.int64Value,
                volumeLevel: fields.field("volumeLevel")?.int64Value.flatMap { Int(exactly: $0) }
            )
        case "notification_action":
            guard let notificationId = fields.field("notificationId")?.textValue, !notificationId.isEmpty else {
                throw ProtocolError.invalidPairingPayload("malformed notification_action fields")
            }
            return .notificationAction(notificationId: notificationId)
        case "notification_reply":
            guard
                let notificationId = fields.field("notificationId")?.textValue,
                let requestId = fields.field("requestId")?.textValue,
                let createdAt = fields.field("createdAt")?.int64Value,
                let text = fields.field("text")?.textValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed notification_reply fields")
            }
            return .notificationReply(notificationId: notificationId, requestId: requestId, createdAt: createdAt, text: text)
        case "notification_reply_result":
            guard
                let requestId = fields.field("requestId")?.textValue,
                let accepted = fields.field("accepted")?.boolValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed notification_reply_result fields")
            }
            return .notificationReplyResult(
                requestId: requestId,
                accepted: accepted,
                error: fields.field("error")?.textValue ?? ""
            )
        case "notification_quick_action":
            guard let notificationId = fields.field("notificationId")?.textValue,
                  let requestId = fields.field("requestId")?.textValue,
                  let createdAt = fields.field("createdAt")?.int64Value,
                  let sourcePostTime = fields.field("sourcePostTime")?.int64Value,
                  let action = fields.field("action")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed notification_quick_action fields")
            }
            return .notificationQuickAction(
                notificationId: notificationId,
                requestId: requestId,
                createdAt: createdAt,
                sourcePostTime: sourcePostTime,
                action: action
            )
        case "notification_quick_action_result":
            guard let requestId = fields.field("requestId")?.textValue,
                  let accepted = fields.field("accepted")?.boolValue else {
                throw ProtocolError.invalidPairingPayload("malformed notification_quick_action_result fields")
            }
            return .notificationQuickActionResult(
                requestId: requestId,
                accepted: accepted,
                error: fields.field("error")?.textValue ?? ""
            )
        case "notification_app_catalog":
            guard
                let catalogId = fields.field("catalogId")?.textValue,
                let deviceName = fields.field("deviceName")?.textValue,
                let pageIndexRaw = fields.field("pageIndex")?.int64Value,
                let pageCountRaw = fields.field("pageCount")?.int64Value,
                let pageIndex = Int(exactly: pageIndexRaw),
                let pageCount = Int(exactly: pageCountRaw),
                let rawApps = fields.field("apps")?.arrayValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed notification_app_catalog fields")
            }
            let apps = try rawApps.map { rawApp -> NotificationAppInfo in
                guard
                    let appId = rawApp.field("appId")?.textValue,
                    let appName = rawApp.field("appName")?.textValue,
                    let iconPng = rawApp.field("iconPng")?.bytesValue
                else {
                    throw ProtocolError.invalidPairingPayload("malformed notification app entry")
                }
                return NotificationAppInfo(appId: appId, appName: appName, iconPng: Data(iconPng))
            }
            return .notificationAppCatalog(
                catalogId: catalogId,
                deviceName: deviceName,
                pageIndex: pageIndex,
                pageCount: pageCount,
                apps: apps
            )
        case "sync_settings":
            guard
                let historyLimitRaw = fields.field("historyLimit")?.int64Value,
                let historyLimit = Int(exactly: historyLimitRaw),
                let clipboardSyncEnabled = fields.field("clipboardSyncEnabled")?.boolValue,
                let notificationsEnabled = fields.field("notificationsEnabled")?.boolValue,
                let rawDisabledIds = fields.field("disabledNotificationAppIds")?.arrayValue,
                let updatedAt = fields.field("updatedAt")?.int64Value,
                let originDeviceId = fields.field("originDeviceId")?.textValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed sync_settings fields")
            }
            let disabledIds = try rawDisabledIds.map { value -> String in
                guard let id = value.textValue else {
                    throw ProtocolError.invalidPairingPayload("malformed disabled notification app id")
                }
                return id
            }
            let transportPriority: [String]
            if let raw = fields.field("transportPriority")?.arrayValue {
                transportPriority = try raw.map { value -> String in
                    guard let id = value.textValue else {
                        throw ProtocolError.invalidPairingPayload("malformed transport priority id")
                    }
                    return id
                }
            } else {
                transportPriority = []
            }
            let autoHotspotWhenNoLan = fields.field("autoHotspotWhenNoLan")?.boolValue ?? false
            let calendarSyncEnabled = fields.field("calendarSyncEnabled")?.boolValue
            let reminderSyncEnabled = fields.field("reminderSyncEnabled")?.boolValue
            return .syncSettings(
                historyLimit: historyLimit,
                clipboardSyncEnabled: clipboardSyncEnabled,
                notificationsEnabled: notificationsEnabled,
                disabledNotificationAppIds: disabledIds,
                updatedAt: updatedAt,
                originDeviceId: originDeviceId,
                transportPriority: transportPriority,
                autoHotspotWhenNoLan: autoHotspotWhenNoLan,
                cloudFallbackEnabled: fields.field("cloudFallbackEnabled")?.boolValue,
                calendarSyncEnabled: calendarSyncEnabled,
                reminderSyncEnabled: reminderSyncEnabled,
                calendarSyncIntervalMinutes: fields.field("calendarSyncIntervalMinutes")?.int64Value.map(Int.init),
                androidMicrophoneEnabled: fields.field("androidMicrophoneEnabled")?.boolValue,
                androidMicrophoneError: fields.field("androidMicrophoneError")?.textValue,
                androidCameraEnabled: fields.field("androidCameraEnabled")?.boolValue,
                androidCameraError: fields.field("androidCameraError")?.textValue,
                mediaImportEnabled: fields.field("mediaImportEnabled")?.boolValue,
                mediaImportMode: fields.field("mediaImportMode")?.textValue,
                mediaImportSince: fields.field("mediaImportSince")?.int64Value,
                oneTimeCodeEnabled: fields.field("oneTimeCodeEnabled")?.boolValue,
                relayAddress: fields.field("relayAddress")?.textValue,
                relayUpdatedAt: fields.field("relayUpdatedAt")?.int64Value
            )
        case "calendar_sync_schedule":
            guard let nextSyncAt = fields.field("nextSyncAt")?.int64Value else {
                throw ProtocolError.invalidPairingPayload("malformed calendar_sync_schedule fields")
            }
            return .calendarSyncSchedule(nextSyncAt: nextSyncAt)
        case "peer_status":
            guard let timestamp = fields.field("timestamp")?.int64Value else {
                throw ProtocolError.invalidPairingPayload("malformed peer_status message fields")
            }
            let batteryLevel: Int?
            if case .null? = fields.field("batteryLevel") {
                batteryLevel = nil
            } else if let raw = fields.field("batteryLevel")?.int64Value, let exact = Int(exactly: raw) {
                batteryLevel = exact
            } else {
                throw ProtocolError.invalidPairingPayload("malformed peer_status batteryLevel")
            }
            return .peerStatus(
                batteryLevel: batteryLevel, timestamp: timestamp,
                isCharging: fields.field("isCharging")?.boolValue,
                isDoNotDisturbActive: fields.field("isDoNotDisturbActive")?.boolValue,
                hasNotificationPolicyAccess: fields.field("hasNotificationPolicyAccess")?.boolValue,
                ringerMode: fields.field("ringerMode")?.textValue,
                peerPlatform: fields.field("peerPlatform")?.textValue
            )
        case "phone_mode_command":
            guard let requestId = fields.field("requestId")?.textValue,
                  let createdAt = fields.field("createdAt")?.int64Value,
                  let mode = fields.field("mode")?.textValue,
                  let value = fields.field("value")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed phone_mode_command fields")
            }
            return .phoneModeCommand(requestId: requestId, createdAt: createdAt, mode: mode, value: value)
        case "find_phone_command":
            guard
                let requestId = fields.field("requestId")?.textValue,
                !requestId.isEmpty,
                let action = fields.field("action")?.textValue,
                ["start", "stop"].contains(action)
            else {
                throw ProtocolError.invalidPairingPayload("malformed find_phone_command fields")
            }
            return .findPhoneCommand(
                requestId: requestId,
                action: action,
                sessionId: fields.field("sessionId")?.textValue ?? ""
            )
        case "find_phone_state":
            guard
                let requestId = fields.field("requestId")?.textValue,
                !requestId.isEmpty,
                let sessionId = fields.field("sessionId")?.textValue,
                let active = fields.field("active")?.boolValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed find_phone_state fields")
            }
            return .findPhoneState(
                requestId: requestId,
                sessionId: sessionId,
                active: active,
                error: fields.field("error")?.textValue
            )
        case "remote_scan_request":
            guard
                let requestId = fields.field("requestId")?.textValue,
                !requestId.isEmpty,
                let expiresAt = fields.field("expiresAt")?.int64Value
            else {
                throw ProtocolError.invalidPairingPayload("malformed remote_scan_request fields")
            }
            return .remoteScanRequest(requestId: requestId, expiresAt: expiresAt, mode: fields.field("mode")?.textValue ?? "code")
        case "remote_scan_result":
            guard let requestId = fields.field("requestId")?.textValue, !requestId.isEmpty else {
                throw ProtocolError.invalidPairingPayload("malformed remote_scan_result fields")
            }
            let value = fields.field("value")?.textValue ?? ""
            guard value.count <= 16 * 1_024 else {
                throw ProtocolError.invalidPairingPayload("remote_scan_result value is too large")
            }
            return .remoteScanResult(
                requestId: requestId,
                kind: fields.field("kind")?.textValue ?? "",
                format: fields.field("format")?.textValue ?? "",
                value: value,
                error: fields.field("error")?.textValue
            )
        case "link_handoff":
            guard let requestId = fields.field("requestId")?.textValue,
                  !requestId.isEmpty, requestId.count <= 64,
                  let url = fields.field("url")?.textValue,
                  url.count <= 4_096,
                  let createdAt = fields.field("createdAt")?.int64Value else {
                throw ProtocolError.invalidPairingPayload("malformed link_handoff fields")
            }
            return .linkHandoff(requestId: requestId, url: url, createdAt: createdAt)
        case "ble_identity":
            guard let staticPublicKey = fields.field("staticPublicKey")?.bytesValue else {
                throw ProtocolError.invalidPairingPayload("malformed ble_identity message fields")
            }
            return .bleIdentity(staticPublicKey: Data(staticPublicKey))
        case "data_tunnel_open":
            guard
                let service = fields.field("service")?.textValue,
                ["files", "mirror", "camera", "microphone"].contains(service),
                let requestId = fields.field("requestId")?.textValue,
                !requestId.isEmpty
            else {
                throw ProtocolError.invalidPairingPayload("malformed data_tunnel_open fields")
            }
            return .dataTunnelOpen(service: service, requestId: requestId)
        case "file_offer":
            guard
                let transferId = fields.field("transferId")?.textValue,
                let fileName = fields.field("fileName")?.textValue,
                let mimeType = fields.field("mimeType")?.textValue,
                let sizeBytes = fields.field("sizeBytes")?.int64Value,
                let downloadToken = fields.field("downloadToken")?.textValue,
                let rawServerPort = fields.field("serverPort")?.int64Value,
                let serverPort = Int(exactly: rawServerPort)
            else {
                throw ProtocolError.invalidPairingPayload("malformed file_offer message fields")
            }
            return .fileOffer(
                transferId: transferId,
                fileName: fileName,
                mimeType: mimeType,
                sizeBytes: sizeBytes,
                downloadToken: downloadToken,
                serverPort: serverPort
            )
        case "file_result":
            guard
                let transferId = fields.field("transferId")?.textValue,
                let success = fields.field("success")?.boolValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed file_result message fields")
            }
            let error: String?
            if let value = fields.field("error") {
                guard let text = value.textValue else {
                    throw ProtocolError.invalidPairingPayload("malformed file_result error")
                }
                error = text
            } else {
                error = nil
            }
            return .fileResult(transferId: transferId, success: success, error: error)
        case "sync_folder_batch":
            guard
                let batchId = fields.field("batchId")?.textValue,
                let originDeviceId = fields.field("originDeviceId")?.textValue,
                let createdAt = fields.field("createdAt")?.int64Value,
                let rawEntries = fields.field("entries")?.arrayValue
            else { throw ProtocolError.invalidPairingPayload("malformed sync_folder_batch fields") }
            let entries = try rawEntries.map { value -> SyncFolderEntry in
                guard let raw = value.mapValue else {
                    throw ProtocolError.invalidPairingPayload("malformed sync folder entry")
                }
                let fields = CBORValue.map(raw)
                guard
                    let relativePath = fields.field("relativePath")?.textValue,
                    let sizeBytes = fields.field("sizeBytes")?.int64Value,
                    let modifiedAt = fields.field("modifiedAt")?.int64Value,
                    let versionId = fields.field("versionId")?.textValue
                else { throw ProtocolError.invalidPairingPayload("malformed sync folder entry") }
                return SyncFolderEntry(
                    relativePath: relativePath,
                    sizeBytes: sizeBytes,
                    modifiedAt: modifiedAt,
                    sha256: fields.field("sha256")?.textValue,
                    baseSha256: fields.field("baseSha256")?.textValue,
                    versionId: versionId,
                    deleted: fields.field("deleted")?.boolValue ?? false
                )
            }
            return .syncFolderBatch(
                batchId: batchId,
                originDeviceId: originDeviceId,
                createdAt: createdAt,
                entries: entries
            )
        case "storage_list_request":
            guard let requestId = fields.field("requestId")?.textValue, !requestId.isEmpty else {
                throw ProtocolError.invalidPairingPayload("malformed storage_list_request fields")
            }
            let directoryId = fields.field("directoryId")?.textValue ?? ""
            let offsetRaw = fields.field("offset")?.int64Value ?? 0
            let limitRaw = fields.field("limit")?.int64Value ?? 250
            let mediaSyncSince = fields.field("mediaSyncSince")?.int64Value
            guard let offset = Int(exactly: offsetRaw), let limit = Int(exactly: limitRaw) else {
                throw ProtocolError.invalidPairingPayload("storage_list_request paging is out of range")
            }
            return .storageListRequest(
                requestId: requestId,
                directoryId: directoryId,
                offset: offset,
                limit: limit,
                mediaSyncSince: mediaSyncSince
            )
        case "storage_list_response":
            guard
                let requestId = fields.field("requestId")?.textValue,
                let directoryId = fields.field("directoryId")?.textValue,
                let parentDirectoryId = fields.field("parentDirectoryId")?.textValue,
                let directoryName = fields.field("directoryName")?.textValue,
                let offsetRaw = fields.field("offset")?.int64Value,
                let totalCountRaw = fields.field("totalCount")?.int64Value,
                let offset = Int(exactly: offsetRaw),
                let totalCount = Int(exactly: totalCountRaw),
                let rawEntries = fields.field("entries")?.arrayValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed storage_list_response fields")
            }
            let entries = try rawEntries.map { value -> StorageEntry in
                guard
                    let entryId = value.field("entryId")?.textValue,
                    let name = value.field("name")?.textValue,
                    let mimeType = value.field("mimeType")?.textValue,
                    let sizeBytes = value.field("sizeBytes")?.int64Value,
                    let modifiedAt = value.field("modifiedAt")?.int64Value,
                    let isDirectory = value.field("isDirectory")?.boolValue
                else {
                    throw ProtocolError.invalidPairingPayload("malformed storage entry")
                }
                return StorageEntry(
                    entryId: entryId,
                    name: name,
                    mimeType: mimeType,
                    sizeBytes: sizeBytes,
                    modifiedAt: modifiedAt,
                    isDirectory: isDirectory,
                    takenAt: value.field("takenAt")?.int64Value ?? 0,
                    addedAt: value.field("addedAt")?.int64Value ?? 0
                )
            }
            return .storageListResponse(
                requestId: requestId,
                directoryId: directoryId,
                parentDirectoryId: parentDirectoryId,
                directoryName: directoryName,
                offset: offset,
                totalCount: totalCount,
                entries: entries,
                error: fields.field("error")?.textValue
            )
        case "storage_download_request":
            guard
                let requestId = fields.field("requestId")?.textValue,
                !requestId.isEmpty,
                let transferId = fields.field("transferId")?.textValue,
                !transferId.isEmpty,
                let entryId = fields.field("entryId")?.textValue,
                !entryId.isEmpty
            else {
                throw ProtocolError.invalidPairingPayload("malformed storage_download_request fields")
            }
            return .storageDownloadRequest(
                requestId: requestId,
                transferId: transferId,
                entryId: entryId,
                previewOnly: fields.field("previewOnly")?.boolValue ?? false,
                silent: fields.field("silent")?.boolValue ?? false
            )
        case "storage_download_result":
            guard
                let requestId = fields.field("requestId")?.textValue,
                !requestId.isEmpty,
                let transferId = fields.field("transferId")?.textValue,
                !transferId.isEmpty,
                let success = fields.field("success")?.boolValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed storage_download_result fields")
            }
            return .storageDownloadResult(
                requestId: requestId,
                transferId: transferId,
                success: success,
                error: fields.field("error")?.textValue
            )
        case "storage_thumbnail_request":
            guard
                let requestId = fields.field("requestId")?.textValue,
                !requestId.isEmpty,
                let entryId = fields.field("entryId")?.textValue,
                !entryId.isEmpty,
                let maxPixelSize = Int(exactly: fields.field("maxPixelSize")?.int64Value ?? 256)
            else {
                throw ProtocolError.invalidPairingPayload("malformed storage_thumbnail_request fields")
            }
            return .storageThumbnailRequest(requestId: requestId, entryId: entryId, maxPixelSize: maxPixelSize)
        case "storage_thumbnail_result":
            guard
                let requestId = fields.field("requestId")?.textValue,
                let entryId = fields.field("entryId")?.textValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed storage_thumbnail_result fields")
            }
            return .storageThumbnailResult(
                requestId: requestId,
                entryId: entryId,
                imageData: Data(fields.field("imageData")?.bytesValue ?? []),
                mimeType: fields.field("mimeType")?.textValue ?? "image/jpeg",
                error: fields.field("error")?.textValue
            )
        case "storage_mutation_request":
            guard
                let requestId = fields.field("requestId")?.textValue,
                !requestId.isEmpty,
                let action = fields.field("action")?.textValue,
                !action.isEmpty,
                let rawEntryIds = fields.field("entryIds")?.arrayValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed storage_mutation_request fields")
            }
            let entryIds = try rawEntryIds.map { value -> String in
                guard let id = value.textValue, !id.isEmpty else {
                    throw ProtocolError.invalidPairingPayload("malformed storage mutation entry id")
                }
                return id
            }
            return .storageMutationRequest(
                requestId: requestId,
                action: action,
                entryIds: entryIds,
                destinationDirectoryId: fields.field("destinationDirectoryId")?.textValue ?? "",
                newName: fields.field("newName")?.textValue ?? ""
            )
        case "storage_mutation_result":
            guard
                let requestId = fields.field("requestId")?.textValue,
                let success = fields.field("success")?.boolValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed storage_mutation_result fields")
            }
            return .storageMutationResult(
                requestId: requestId,
                success: success,
                error: fields.field("error")?.textValue
            )
        case "storage_upload_request":
            guard
                let requestId = fields.field("requestId")?.textValue, !requestId.isEmpty,
                let transferId = fields.field("transferId")?.textValue, !transferId.isEmpty,
                let destinationDirectoryId = fields.field("destinationDirectoryId")?.textValue,
                !destinationDirectoryId.isEmpty,
                let fileName = fields.field("fileName")?.textValue, !fileName.isEmpty,
                let mimeType = fields.field("mimeType")?.textValue, !mimeType.isEmpty,
                let sizeBytes = fields.field("sizeBytes")?.int64Value,
                let downloadToken = fields.field("downloadToken")?.textValue, !downloadToken.isEmpty,
                let serverPortRaw = fields.field("serverPort")?.int64Value,
                let serverPort = Int(exactly: serverPortRaw)
            else {
                throw ProtocolError.invalidPairingPayload("malformed storage_upload_request fields")
            }
            return .storageUploadRequest(
                requestId: requestId,
                transferId: transferId,
                destinationDirectoryId: destinationDirectoryId,
                fileName: fileName,
                mimeType: mimeType,
                sizeBytes: sizeBytes,
                downloadToken: downloadToken,
                serverPort: serverPort
            )
        case "storage_upload_result":
            guard
                let requestId = fields.field("requestId")?.textValue,
                let transferId = fields.field("transferId")?.textValue,
                let success = fields.field("success")?.boolValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed storage_upload_result fields")
            }
            return .storageUploadResult(
                requestId: requestId,
                transferId: transferId,
                success: success,
                error: fields.field("error")?.textValue
            )
        case "data_permission_status_request":
            guard let requestId = fields.field("requestId")?.textValue, !requestId.isEmpty else {
                throw ProtocolError.invalidPairingPayload("malformed data_permission_status_request fields")
            }
            return .dataPermissionStatusRequest(requestId: requestId)
        case "data_permission_status":
            guard
                let requestId = fields.field("requestId")?.textValue, !requestId.isEmpty,
                let files = fields.field("files")?.boolValue,
                let photos = fields.field("photos")?.boolValue,
                let contacts = fields.field("contacts")?.boolValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed data_permission_status fields")
            }
            return .dataPermissionStatus(
                requestId: requestId,
                files: files,
                photos: photos,
                contacts: contacts
            )
        case "open_app_settings":
            return .openAppSettings
        case "mirror_feedback":
            guard let direction = fields.field("direction")?.textValue,
                  let pts = fields.field("presentationTimeUs")?.int64Value,
                  let received = fields.field("receivedFrames")?.int64Value,
                  let dropped = fields.field("droppedFrames")?.int64Value,
                  let interval = fields.field("intervalMillis")?.int64Value,
                  ["mac_to_android", "android_to_mac"].contains(direction),
                  (1...1_000).contains(received), (0...received).contains(dropped),
                  (200...10_000).contains(interval) else {
                throw ProtocolError.invalidPairingPayload("malformed mirror_feedback")
            }
            return .mirrorFeedback(MirrorFeedback(direction: direction, presentationTimeUs: pts,
                                                  receivedFrames: Int(received), droppedFrames: Int(dropped),
                                                  intervalMillis: Int(interval)))
        case "mirror_request":
            guard let requestId = fields.field("requestId")?.textValue, !requestId.isEmpty else {
                throw ProtocolError.invalidPairingPayload("malformed mirror_request message fields")
            }
            return .mirrorRequest(
                requestId: requestId,
                direction: fields.field("direction")?.textValue ?? "android_to_mac"
            )
        case "mirror_state":
            guard
                let direction = fields.field("direction")?.textValue, !direction.isEmpty,
                let state = fields.field("state")?.textValue, !state.isEmpty
            else {
                throw ProtocolError.invalidPairingPayload("malformed mirror_state message fields")
            }
            return .mirrorState(
                direction: direction,
                state: state,
                startedAt: fields.field("startedAt")?.int64Value ?? 0,
                deviceName: fields.field("deviceName")?.textValue ?? "",
                error: fields.field("error")?.textValue
            )
        case "remote_control":
            guard
                let action = fields.field("action")?.textValue,
                !action.isEmpty,
                let startX = Int(exactly: fields.field("startX")?.int64Value ?? 0),
                let startY = Int(exactly: fields.field("startY")?.int64Value ?? 0),
                let endX = Int(exactly: fields.field("endX")?.int64Value ?? Int64(startX)),
                let endY = Int(exactly: fields.field("endY")?.int64Value ?? Int64(startY)),
                let durationMs = Int(exactly: fields.field("durationMs")?.int64Value ?? 0)
            else {
                throw ProtocolError.invalidPairingPayload("malformed remote_control message fields")
            }
            let requestId = fields.field("requestId")?.textValue ?? ""
            let text: String
            if let value = fields.field("text") {
                guard let decoded = value.textValue else {
                    throw ProtocolError.invalidPairingPayload("malformed remote_control text")
                }
                text = decoded
            } else {
                text = ""
            }
            return .remoteControl(
                requestId: requestId,
                action: action,
                startX: startX,
                startY: startY,
                endX: endX,
                endY: endY,
                durationMs: durationMs,
                text: text
            )
        case "hotspot_request", "hotspot_stop":
            guard let requestId = fields.field("requestId")?.textValue, !requestId.isEmpty else {
                throw ProtocolError.invalidPairingPayload("malformed \(discriminator) fields")
            }
            return discriminator == "hotspot_request"
                ? .hotspotRequest(requestId: requestId)
                : .hotspotStop(requestId: requestId)
        case "hotspot_credentials":
            guard let requestId = fields.field("requestId")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed hotspot_credentials fields")
            }
            return .hotspotCredentials(
                requestId: requestId,
                ssid: fields.field("ssid")?.textValue ?? "",
                passphrase: fields.field("passphrase")?.textValue ?? "",
                error: fields.field("error")?.textValue
            )
        case "hotspot_status":
            guard let active = fields.field("active")?.boolValue else {
                throw ProtocolError.invalidPairingPayload("malformed hotspot_status fields")
            }
            return .hotspotStatus(active: active)
        case "calendar_snapshot_request":
            guard let requestId = fields.field("requestId")?.textValue, !requestId.isEmpty else {
                throw ProtocolError.invalidPairingPayload("malformed calendar_snapshot_request fields")
            }
            return .calendarSnapshotRequest(requestId: requestId)
        case "calendar_snapshot_page":
            guard
                let syncId = fields.field("syncId")?.textValue,
                !syncId.isEmpty,
                let rawPageIndex = fields.field("pageIndex")?.int64Value,
                let pageIndex = Int(exactly: rawPageIndex),
                let rawPageCount = fields.field("pageCount")?.int64Value,
                let pageCount = Int(exactly: rawPageCount),
                pageCount > 0,
                pageIndex >= 0,
                pageIndex < pageCount,
                let generatedAt = fields.field("generatedAt")?.int64Value
            else {
                throw ProtocolError.invalidPairingPayload("malformed calendar_snapshot_page fields")
            }
            let calendars = try (fields.field("calendars")?.arrayValue ?? []).map { raw -> CalendarInfo in
                guard let calendarId = raw.field("calendarId")?.textValue,
                      let title = raw.field("title")?.textValue else {
                    throw ProtocolError.invalidPairingPayload("malformed calendar")
                }
                return CalendarInfo(calendarId: calendarId, title: title)
            }
            let events = try (fields.field("events")?.arrayValue ?? []).map { raw -> CalendarEventInfo in
                guard
                    let eventId = raw.field("eventId")?.textValue,
                    let calendarId = raw.field("calendarId")?.textValue,
                    let calendarTitle = raw.field("calendarTitle")?.textValue,
                    let title = raw.field("title")?.textValue,
                    let startAt = raw.field("startAt")?.int64Value,
                    let endAt = raw.field("endAt")?.int64Value
                else {
                    throw ProtocolError.invalidPairingPayload("malformed calendar event")
                }
                return CalendarEventInfo(
                    eventId: eventId,
                    calendarId: calendarId,
                    calendarTitle: calendarTitle,
                    title: title,
                    notes: raw.field("notes")?.textValue ?? "",
                    location: raw.field("location")?.textValue ?? "",
                    startAt: startAt,
                    endAt: endAt,
                    allDay: raw.field("allDay")?.boolValue ?? false,
                    timeZoneId: raw.field("timeZoneId")?.textValue ?? "",
                    updatedAt: raw.field("updatedAt")?.int64Value ?? 0
                )
            }
            return .calendarSnapshotPage(
                syncId: syncId,
                pageIndex: pageIndex,
                pageCount: pageCount,
                generatedAt: generatedAt,
                calendars: calendars,
                events: events,
                error: fields.field("error")?.textValue
            )
        case "calendar_mutation":
            guard
                let requestId = fields.field("requestId")?.textValue, !requestId.isEmpty,
                let localKey = fields.field("localKey")?.textValue, !localKey.isEmpty
            else {
                throw ProtocolError.invalidPairingPayload("malformed calendar_mutation fields")
            }
            return .calendarMutation(
                requestId: requestId,
                localKey: localKey,
                eventId: fields.field("eventId")?.textValue ?? "",
                calendarId: fields.field("calendarId")?.textValue ?? "",
                reminder: fields.field("reminder")?.boolValue ?? false,
                deleted: fields.field("deleted")?.boolValue ?? false,
                title: fields.field("title")?.textValue ?? "",
                notes: fields.field("notes")?.textValue ?? "",
                location: fields.field("location")?.textValue ?? "",
                startAt: fields.field("startAt")?.int64Value ?? 0,
                endAt: fields.field("endAt")?.int64Value ?? 0,
                allDay: fields.field("allDay")?.boolValue ?? false,
                timeZoneId: fields.field("timeZoneId")?.textValue ?? "",
                updatedAt: fields.field("updatedAt")?.int64Value ?? 0
            )
        case "calendar_mutation_result":
            guard
                let requestId = fields.field("requestId")?.textValue, !requestId.isEmpty,
                let localKey = fields.field("localKey")?.textValue, !localKey.isEmpty
            else {
                throw ProtocolError.invalidPairingPayload("malformed calendar_mutation_result fields")
            }
            return .calendarMutationResult(
                requestId: requestId,
                localKey: localKey,
                eventId: fields.field("eventId")?.textValue ?? "",
                accepted: fields.field("accepted")?.boolValue ?? false,
                error: fields.field("error")?.textValue
            )
        case "reminder_snapshot_request":
            guard let requestId = fields.field("requestId")?.textValue, !requestId.isEmpty else {
                throw ProtocolError.invalidPairingPayload("malformed reminder_snapshot_request fields")
            }
            return .reminderSnapshotRequest(requestId: requestId)
        case "reminder_snapshot_page":
            guard
                let syncId = fields.field("syncId")?.textValue,
                !syncId.isEmpty,
                let rawPageIndex = fields.field("pageIndex")?.int64Value,
                let pageIndex = Int(exactly: rawPageIndex),
                let rawPageCount = fields.field("pageCount")?.int64Value,
                let pageCount = Int(exactly: rawPageCount),
                pageCount > 0,
                pageIndex >= 0,
                pageIndex < pageCount,
                let generatedAt = fields.field("generatedAt")?.int64Value
            else {
                throw ProtocolError.invalidPairingPayload("malformed reminder_snapshot_page fields")
            }
            let lists = try (fields.field("lists")?.arrayValue ?? []).map { raw -> ReminderListInfo in
                guard let listId = raw.field("listId")?.textValue,
                      let title = raw.field("title")?.textValue else {
                    throw ProtocolError.invalidPairingPayload("malformed reminder list")
                }
                return ReminderListInfo(listId: listId, title: title)
            }
            let reminders = try (fields.field("reminders")?.arrayValue ?? []).map { raw -> ReminderInfo in
                guard
                    let reminderId = raw.field("reminderId")?.textValue,
                    let listId = raw.field("listId")?.textValue,
                    let listTitle = raw.field("listTitle")?.textValue,
                    let title = raw.field("title")?.textValue
                else {
                    throw ProtocolError.invalidPairingPayload("malformed reminder")
                }
                let rawPriority = raw.field("priority")?.int64Value ?? 0
                guard let priority = Int(exactly: rawPriority) else {
                    throw ProtocolError.invalidPairingPayload("malformed reminder priority")
                }
                return ReminderInfo(
                    reminderId: reminderId,
                    listId: listId,
                    listTitle: listTitle,
                    title: title,
                    notes: raw.field("notes")?.textValue ?? "",
                    dueAt: raw.field("dueAt")?.int64Value,
                    dueHasTime: raw.field("dueHasTime")?.boolValue ?? false,
                    dueTimeZoneId: raw.field("dueTimeZoneId")?.textValue ?? "",
                    completed: raw.field("completed")?.boolValue ?? false,
                    completedAt: raw.field("completedAt")?.int64Value,
                    priority: priority,
                    updatedAt: raw.field("updatedAt")?.int64Value ?? 0
                )
            }
            return .reminderSnapshotPage(
                syncId: syncId,
                pageIndex: pageIndex,
                pageCount: pageCount,
                generatedAt: generatedAt,
                lists: lists,
                reminders: reminders,
                error: fields.field("error")?.textValue
            )
        case "remote_control_result":
            guard
                let requestId = fields.field("requestId")?.textValue,
                !requestId.isEmpty,
                let accepted = fields.field("accepted")?.boolValue
            else {
                throw ProtocolError.invalidPairingPayload("malformed remote_control_result message fields")
            }
            let error: String?
            if let value = fields.field("error") {
                guard let text = value.textValue else {
                    throw ProtocolError.invalidPairingPayload("malformed remote_control_result error")
                }
                error = text
            } else {
                error = nil
            }
            return .remoteControlResult(requestId: requestId, accepted: accepted, error: error)
        case "contact_list_request":
            guard let requestId = fields.field("requestId")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed contact_list_request fields")
            }
            return .contactListRequest(requestId: requestId, query: fields.field("query")?.textValue ?? "")
        case "contact_list":
            guard let requestId = fields.field("requestId")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed contact_list fields")
            }
            let rawContacts = fields.field("contacts")?.arrayValue ?? []
            let contacts = try rawContacts.map { raw -> ContactInfo in
                guard let id = raw.field("contactId")?.textValue,
                      let name = raw.field("displayName")?.textValue,
                      let rawPhones = raw.field("phones")?.arrayValue else {
                    throw ProtocolError.invalidPairingPayload("malformed contact entry")
                }
                let phones = try rawPhones.map { value -> ContactPhone in
                    guard let label = value.field("label")?.textValue,
                          let number = value.field("number")?.textValue else {
                        throw ProtocolError.invalidPairingPayload("malformed contact phone")
                    }
                    return ContactPhone(label: label, number: number)
                }
                return ContactInfo(
                    contactId: id,
                    displayName: name,
                    phones: phones,
                    photoThumbnail: raw.field("photoThumbnail")?.bytesValue.map { Data($0) }
                )
            }
            return .contactList(requestId: requestId, contacts: contacts, error: fields.field("error")?.textValue)
        case "sms_threads_request":
            guard let requestId = fields.field("requestId")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed sms_threads_request fields")
            }
            return .smsThreadsRequest(requestId: requestId)
        case "sms_threads":
            guard let requestId = fields.field("requestId")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed sms_threads fields")
            }
            let rawThreads = fields.field("threads")?.arrayValue ?? []
            let threads = try rawThreads.map { raw -> SmsConversation in
                guard let id = raw.field("threadId")?.textValue,
                      let address = raw.field("address")?.textValue,
                      let name = raw.field("displayName")?.textValue,
                      let preview = raw.field("preview")?.textValue,
                      let timestamp = raw.field("timestamp")?.int64Value,
                      let unreadRaw = raw.field("unreadCount")?.int64Value,
                      let unread = Int(exactly: unreadRaw) else {
                    throw ProtocolError.invalidPairingPayload("malformed sms conversation")
                }
                return SmsConversation(threadId: id, address: address, displayName: name,
                                       preview: preview, timestamp: timestamp, unreadCount: unread,
                                       photoThumbnail: raw.field("photoThumbnail")?.bytesValue.map { Data($0) })
            }
            return .smsThreads(requestId: requestId, threads: threads, error: fields.field("error")?.textValue)
        case "sms_thread_request":
            guard let requestId = fields.field("requestId")?.textValue,
                  let threadId = fields.field("threadId")?.textValue,
                  let address = fields.field("address")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed sms_thread_request fields")
            }
            return .smsThreadRequest(requestId: requestId, threadId: threadId, address: address)
        case "sms_thread":
            guard let requestId = fields.field("requestId")?.textValue,
                  let threadId = fields.field("threadId")?.textValue,
                  let address = fields.field("address")?.textValue,
                  let displayName = fields.field("displayName")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed sms_thread fields")
            }
            let rawMessages = fields.field("messages")?.arrayValue ?? []
            let messages = try rawMessages.map { raw -> SmsItem in
                guard let id = raw.field("messageId")?.textValue,
                      let body = raw.field("body")?.textValue,
                      let timestamp = raw.field("timestamp")?.int64Value,
                      let outgoing = raw.field("outgoing")?.boolValue else {
                    throw ProtocolError.invalidPairingPayload("malformed sms item")
                }
                return SmsItem(
                    messageId: id, body: body, timestamp: timestamp, outgoing: outgoing,
                    attachmentData: raw.field("attachmentData")?.bytesValue.map { Data($0) },
                    attachmentMimeType: raw.field("attachmentMimeType")?.textValue,
                    attachmentName: raw.field("attachmentName")?.textValue
                )
            }
            return .smsThread(requestId: requestId, threadId: threadId, address: address,
                              displayName: displayName, messages: messages, error: fields.field("error")?.textValue)
        case "send_sms":
            guard let requestId = fields.field("requestId")?.textValue,
                  let address = fields.field("address")?.textValue,
                  let text = fields.field("text")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed send_sms fields")
            }
            return .sendSms(requestId: requestId, address: address, text: text)
        case "send_sms_result", "call_action_result":
            guard let requestId = fields.field("requestId")?.textValue,
                  let accepted = fields.field("accepted")?.boolValue else {
                throw ProtocolError.invalidPairingPayload("malformed \(discriminator) fields")
            }
            let error = fields.field("error")?.textValue
            return discriminator == "send_sms_result"
                ? .sendSmsResult(requestId: requestId, accepted: accepted, error: error)
                : .callActionResult(requestId: requestId, accepted: accepted, error: error)
        case "sms_changed":
            guard let timestamp = fields.field("timestamp")?.int64Value else {
                throw ProtocolError.invalidPairingPayload("malformed sms_changed fields")
            }
            return .smsChanged(timestamp: timestamp)
        case "call_state":
            guard let state = fields.field("state")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed call_state fields")
            }
            return .callState(state: state, phoneNumber: fields.field("phoneNumber")?.textValue ?? "",
                              displayName: fields.field("displayName")?.textValue ?? "",
                              startedAt: fields.field("startedAt")?.int64Value ?? 0,
                              isDoNotDisturbActive: fields.field("isDoNotDisturbActive")?.boolValue ?? false)
        case "call_action":
            guard let requestId = fields.field("requestId")?.textValue,
                  let action = fields.field("action")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed call_action fields")
            }
            return .callAction(requestId: requestId, action: action)
        case "contact_save_result":
            guard let requestId = fields.field("requestId")?.textValue,
                  let accepted = fields.field("accepted")?.boolValue else {
                throw ProtocolError.invalidPairingPayload("malformed contact_save_result fields")
            }
            let contact = try fields.field("contact").map(Self.decodeContact)
            return .contactSaveResult(
                requestId: requestId,
                contactId: fields.field("contactId")?.textValue ?? "",
                accepted: accepted,
                contact: contact,
                error: fields.field("error")?.textValue
            )
        case "contact_delete":
            guard let requestId = fields.field("requestId")?.textValue,
                  let contactId = fields.field("contactId")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed contact_delete fields")
            }
            return .contactDelete(requestId: requestId, contactId: contactId)
        case "contact_delete_result":
            guard let requestId = fields.field("requestId")?.textValue,
                  let contactId = fields.field("contactId")?.textValue,
                  let accepted = fields.field("accepted")?.boolValue else {
                throw ProtocolError.invalidPairingPayload("malformed contact_delete_result fields")
            }
            return .contactDeleteResult(requestId: requestId, contactId: contactId, accepted: accepted,
                                        error: fields.field("error")?.textValue)
        case "sms_delete":
            guard let requestId = fields.field("requestId")?.textValue,
                  let messageId = fields.field("messageId")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed sms_delete fields")
            }
            return .smsDelete(requestId: requestId, messageId: messageId)
        case "sms_delete_result":
            guard let requestId = fields.field("requestId")?.textValue,
                  let messageId = fields.field("messageId")?.textValue,
                  let accepted = fields.field("accepted")?.boolValue else {
                throw ProtocolError.invalidPairingPayload("malformed sms_delete_result fields")
            }
            return .smsDeleteResult(requestId: requestId, messageId: messageId, accepted: accepted,
                                    error: fields.field("error")?.textValue)
        case "unpair":
            guard fields.mapValue != nil else {
                throw ProtocolError.invalidPairingPayload("malformed unpair message fields")
            }
            return .unpair
        default:
            throw ProtocolError.invalidPairingPayload("unknown message discriminator: \(discriminator)")
        }
    }

    private static func decodeContact(_ raw: CBORValue) throws -> ContactInfo {
        guard let id = raw.field("contactId")?.textValue,
              let name = raw.field("displayName")?.textValue else {
            throw ProtocolError.invalidPairingPayload("malformed contact")
        }
        let phones = try (raw.field("phones")?.arrayValue ?? []).map { phone -> ContactPhone in
            guard let label = phone.field("label")?.textValue,
                  let number = phone.field("number")?.textValue else {
                throw ProtocolError.invalidPairingPayload("malformed contact phone")
            }
            return ContactPhone(label: label, number: number)
        }
        return ContactInfo(
            contactId: id,
            displayName: name,
            phones: phones,
            photoThumbnail: raw.field("photoThumbnail")?.bytesValue.map { Data($0) }
        )
    }
}

let currentMessageEnvelopeVersion = 1

enum MessageCodec {
    static func encode(_ message: Message) -> Data {
        let envelope = CBORValue.map([
            ("protocolVersion", .uint(UInt64(currentMessageEnvelopeVersion))),
            ("message", .array([.text(message.serialName), message.fieldsCBOR])),
        ])
        return CBOR.encode(envelope)
    }

    static func decode(_ data: Data) throws -> Message {
        let envelope = try CBOR.decode(data)
        guard let version = envelope.field("protocolVersion")?.uintValue else {
            throw ProtocolError.invalidPairingPayload("missing envelope protocolVersion")
        }
        guard let exactVersion = Int(exactly: version) else {
            throw ProtocolError.invalidPairingPayload("envelope protocolVersion is out of range")
        }
        guard exactVersion == currentMessageEnvelopeVersion else {
            throw ProtocolError.unsupportedProtocolVersion(found: exactVersion, supported: currentMessageEnvelopeVersion)
        }
        guard
            let messageArray = envelope.field("message")?.arrayValue,
            messageArray.count == 2,
            let discriminator = messageArray[0].textValue
        else {
            throw ProtocolError.invalidPairingPayload("malformed message envelope")
        }
        return try Message.decode(discriminator: discriminator, fields: messageArray[1])
    }
}

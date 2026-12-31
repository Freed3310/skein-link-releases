@file:OptIn(kotlinx.serialization.ExperimentalSerializationApi::class)

package com.skeinlink.core.protocol

import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.cbor.ByteString

@Serializable
sealed interface Message {
    @Serializable
    data class NotificationAppInfo(
        val appId: String,
        val appName: String,
        @ByteString
        val iconPng: ByteArray,
    )

    @Serializable
    @SerialName("clipboard")
    data class Clipboard(
        val text: String,
        val timestamp: Long,
        val eventId: String,
        val originDeviceId: String,
    ) : Message

    @Serializable
    @SerialName("clipboard_image")
    data class ClipboardImage(
        @ByteString
        val data: ByteArray,
        val mimeType: String,
        val timestamp: Long,
        val eventId: String,
        val originDeviceId: String,
    ) : Message

    @Serializable
    @SerialName("wallpaper_preview")
    data class WallpaperPreview(
        @ByteString val jpegData: ByteArray,
    ) : Message

    @Serializable
    @SerialName("notification")
    data class Notification(
        val appId: String,
        val appName: String,
        val title: String,
        val body: String,
        val timestamp: Long,
        val notificationId: String = "",
        val canOpenOnPhone: Boolean = false,
        val canReply: Boolean = false,
        val canMarkRead: Boolean = false,
        val canArchive: Boolean = false,
        val isDoNotDisturbActive: Boolean = false,
    ) : Message

    @Serializable
    @SerialName("one_time_code")
    data class OneTimeCode(
        val code: String,
        val requestId: String,
        val createdAt: Long,
        val expiresAt: Long,
    ) : Message

    @Serializable
    @SerialName("music_state")
    data class MusicState(
        val sessionId: String,
        val packageName: String,
        val appName: String,
        val title: String,
        val artist: String,
        val isPlaying: Boolean,
        val canPlayPause: Boolean,
        val canSkipPrevious: Boolean,
        val canSkipNext: Boolean,
        val positionMs: Long,
        val durationMs: Long,
        @ByteString
        val artworkJpeg: ByteArray = byteArrayOf(),
        val canLike: Boolean = false,
        val canDislike: Boolean = false,
        val isLiked: Boolean = false,
        val isDisliked: Boolean = false,
        val canSeekTo: Boolean = false,
        val canSetVolume: Boolean = false,
        val volumeLevel: Int = 0,
        val volumeMin: Int = 0,
        val volumeMax: Int = 0,
    ) : Message

    @Serializable
    @SerialName("music_command")
    data class MusicCommand(
        val sessionId: String,
        val requestId: String,
        val createdAt: Long,
        val action: String,
        val positionMs: Long? = null,
        val volumeLevel: Int? = null,
    ) : Message

    @Serializable
    @SerialName("notification_action")
    data class NotificationAction(
        val notificationId: String,
    ) : Message

    @Serializable
    @SerialName("notification_reply")
    data class NotificationReply(
        val notificationId: String,
        val requestId: String,
        val createdAt: Long,
        val text: String,
    ) : Message

    @Serializable
    @SerialName("notification_reply_result")
    data class NotificationReplyResult(
        val requestId: String,
        val accepted: Boolean,
        val error: String = "",
    ) : Message

    @Serializable
    @SerialName("notification_quick_action")
    data class NotificationQuickAction(
        val notificationId: String,
        val requestId: String,
        val createdAt: Long,
        val sourcePostTime: Long,
        val action: String,
    ) : Message

    @Serializable
    @SerialName("notification_quick_action_result")
    data class NotificationQuickActionResult(
        val requestId: String,
        val accepted: Boolean,
        val error: String = "",
    ) : Message

    @Serializable
    @SerialName("notification_app_catalog")
    data class NotificationAppCatalog(
        val catalogId: String,
        val deviceName: String,
        val pageIndex: Int,
        val pageCount: Int,
        val apps: List<NotificationAppInfo>,
    ) : Message

    @Serializable
    @SerialName("sync_settings")
    data class SyncSettings(
        val historyLimit: Int,
        val clipboardSyncEnabled: Boolean,
        val notificationsEnabled: Boolean,
        val disabledNotificationAppIds: List<String>,
        val updatedAt: Long,
        val originDeviceId: String,
        val transportPriority: List<String> = emptyList(),
        val autoHotspotWhenNoLan: Boolean = false,
        val cloudFallbackEnabled: Boolean? = null,
        val calendarSyncEnabled: Boolean? = null,
        val reminderSyncEnabled: Boolean? = null,
        val calendarSyncIntervalMinutes: Int? = null,
        val androidMicrophoneEnabled: Boolean? = null,
        val androidMicrophoneError: String? = null,
        val androidCameraEnabled: Boolean? = null,
        val androidCameraError: String? = null,
        val mediaImportEnabled: Boolean? = null,
        val mediaImportMode: String? = null,
        val mediaImportSince: Long? = null,
        val oneTimeCodeEnabled: Boolean? = null,
        val relayAddress: String? = null,
        val relayUpdatedAt: Long? = null,
    ) : Message

    @Serializable
    @SerialName("calendar_sync_schedule")
    data class CalendarSyncSchedule(
        val nextSyncAt: Long,
    ) : Message

    @Serializable
    @SerialName("peer_status")
    data class PeerStatus(
        val batteryLevel: Int?,
        val timestamp: Long,
        val isCharging: Boolean? = null,
        val isDoNotDisturbActive: Boolean? = null,
        val hasNotificationPolicyAccess: Boolean? = null,
        val ringerMode: String? = null,
        val peerPlatform: String? = null,
    ) : Message

    @Serializable
    @SerialName("phone_mode_command")
    data class PhoneModeCommand(
        val requestId: String,
        val createdAt: Long,
        val mode: String,
        val value: String,
    ) : Message

    @Serializable
    @SerialName("find_phone_command")
    data class FindPhoneCommand(
        val requestId: String,
        val action: String,
        val sessionId: String = "",
    ) : Message

    @Serializable
    @SerialName("find_phone_state")
    data class FindPhoneState(
        val requestId: String,
        val sessionId: String,
        val active: Boolean,
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("remote_scan_request")
    data class RemoteScanRequest(
        val requestId: String,
        val expiresAt: Long,
        val mode: String = "code",
    ) : Message

    @Serializable
    @SerialName("remote_scan_result")
    data class RemoteScanResult(
        val requestId: String,
        val kind: String = "",
        val format: String = "",
        val value: String = "",
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("link_handoff")
    data class LinkHandoff(
        val requestId: String,
        val url: String,
        val createdAt: Long,
    ) : Message

    @Serializable
    @SerialName("ble_identity")
    data class BleIdentity(
        @ByteString
        val staticPublicKey: ByteArray,
    ) : Message

    @Serializable
    @SerialName("data_tunnel_open")
    data class DataTunnelOpen(
        val service: String,
        val requestId: String,
    ) : Message

    @Serializable
    @SerialName("file_offer")
    data class FileOffer(
        val transferId: String,
        val fileName: String,
        val mimeType: String,
        val sizeBytes: Long,
        val downloadToken: String,
        val serverPort: Int,
    ) : Message

    @Serializable
    @SerialName("file_result")
    data class FileResult(
        val transferId: String,
        val success: Boolean,
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("sync_folder_batch")
    data class SyncFolderBatch(
        val batchId: String,
        val originDeviceId: String,
        val createdAt: Long,
        val entries: List<SyncFolderEntry>,
    ) : Message

    @Serializable
    data class SyncFolderEntry(
        val relativePath: String,
        val sizeBytes: Long,
        val modifiedAt: Long,
        val sha256: String? = null,
        val baseSha256: String? = null,
        val versionId: String,
        val deleted: Boolean = false,
    )

    @Serializable
    data class StorageEntry(
        val entryId: String,
        val name: String,
        val mimeType: String,
        val sizeBytes: Long,
        val modifiedAt: Long,
        val isDirectory: Boolean,
        val takenAt: Long = 0,
        val addedAt: Long = 0,
    )

    @Serializable
    @SerialName("storage_list_request")
    data class StorageListRequest(
        val requestId: String,
        val directoryId: String = "",
        val offset: Int = 0,
        val limit: Int = 250,
        val mediaSyncSince: Long? = null,
    ) : Message

    @Serializable
    @SerialName("storage_list_response")
    data class StorageListResponse(
        val requestId: String,
        val directoryId: String,
        val parentDirectoryId: String,
        val directoryName: String,
        val offset: Int,
        val totalCount: Int,
        val entries: List<StorageEntry>,
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("storage_download_request")
    data class StorageDownloadRequest(
        val requestId: String,
        val transferId: String,
        val entryId: String,
        val previewOnly: Boolean = false,
        val silent: Boolean = false,
    ) : Message

    @Serializable
    @SerialName("storage_download_result")
    data class StorageDownloadResult(
        val requestId: String,
        val transferId: String,
        val success: Boolean,
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("storage_thumbnail_request")
    data class StorageThumbnailRequest(
        val requestId: String,
        val entryId: String,
        val maxPixelSize: Int = 256,
    ) : Message

    @Serializable
    @SerialName("storage_thumbnail_result")
    data class StorageThumbnailResult(
        val requestId: String,
        val entryId: String,
        @ByteString
        val imageData: ByteArray = byteArrayOf(),
        val mimeType: String = "image/jpeg",
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("storage_mutation_request")
    data class StorageMutationRequest(
        val requestId: String,
        val action: String,
        val entryIds: List<String>,
        val destinationDirectoryId: String = "",
        val newName: String = "",
    ) : Message

    @Serializable
    @SerialName("storage_mutation_result")
    data class StorageMutationResult(
        val requestId: String,
        val success: Boolean,
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("storage_upload_request")
    data class StorageUploadRequest(
        val requestId: String,
        val transferId: String,
        val destinationDirectoryId: String,
        val fileName: String,
        val mimeType: String,
        val sizeBytes: Long,
        val downloadToken: String,
        val serverPort: Int,
    ) : Message

    @Serializable
    @SerialName("storage_upload_result")
    data class StorageUploadResult(
        val requestId: String,
        val transferId: String,
        val success: Boolean,
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("data_permission_status_request")
    data class DataPermissionStatusRequest(
        val requestId: String,
    ) : Message

    @Serializable
    @SerialName("data_permission_status")
    data class DataPermissionStatus(
        val requestId: String,
        val files: Boolean,
        val photos: Boolean,
        val contacts: Boolean,
    ) : Message

    @Serializable
    @SerialName("open_app_settings")
    data object OpenAppSettings : Message

    @Serializable
    @SerialName("mirror_request")
    data class MirrorRequest(
        val requestId: String,
        val direction: String = "android_to_mac",
    ) : Message

    @Serializable
    @SerialName("mirror_state")
    data class MirrorState(
        val direction: String,
        val state: String,
        val startedAt: Long = 0,
        val deviceName: String = "",
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("mirror_feedback")
    data class MirrorFeedback(
        val direction: String,
        val presentationTimeUs: Long,
        val receivedFrames: Int,
        val droppedFrames: Int,
        val intervalMillis: Int,
    ) : Message

    @Serializable
    @SerialName("remote_control")
    data class RemoteControl(
        val requestId: String,
        val action: String,
        val startX: Int = 0,
        val startY: Int = 0,
        val endX: Int = startX,
        val endY: Int = startY,
        val durationMs: Int = 0,
        val text: String = "",
    ) : Message

    @Serializable
    @SerialName("remote_control_result")
    data class RemoteControlResult(
        val requestId: String,
        val accepted: Boolean,
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("hotspot_request")
    data class HotspotRequest(
        val requestId: String,
    ) : Message

    @Serializable
    @SerialName("hotspot_credentials")
    data class HotspotCredentials(
        val requestId: String,
        val ssid: String = "",
        val passphrase: String = "",
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("hotspot_stop")
    data class HotspotStop(
        val requestId: String,
    ) : Message

    @Serializable
    @SerialName("hotspot_status")
    data class HotspotStatus(
        val active: Boolean,
    ) : Message

    @Serializable
    data class CalendarEventInfo(
        val eventId: String,
        val calendarId: String,
        val calendarTitle: String,
        val title: String,
        val notes: String = "",
        val location: String = "",
        val startAt: Long,
        val endAt: Long,
        val allDay: Boolean = false,
        val timeZoneId: String = "",
        val updatedAt: Long = 0,
    )

    @Serializable
    data class CalendarInfo(
        val calendarId: String,
        val title: String,
    )

    @Serializable
    @SerialName("calendar_snapshot_request")
    data class CalendarSnapshotRequest(
        val requestId: String,
    ) : Message

    @Serializable
    @SerialName("calendar_snapshot_page")
    data class CalendarSnapshotPage(
        val syncId: String,
        val pageIndex: Int,
        val pageCount: Int,
        val generatedAt: Long,
        val calendars: List<CalendarInfo> = emptyList(),
        val events: List<CalendarEventInfo> = emptyList(),
        val error: String? = null,
    ) : Message

    @Serializable
    data class ReminderListInfo(
        val listId: String,
        val title: String,
    )

    @Serializable
    data class ReminderInfo(
        val reminderId: String,
        val listId: String,
        val listTitle: String,
        val title: String,
        val notes: String = "",
        val dueAt: Long? = null,
        val dueHasTime: Boolean = false,
        val dueTimeZoneId: String = "",
        val completed: Boolean = false,
        val completedAt: Long? = null,
        val priority: Int = 0,
        val updatedAt: Long = 0,
    )

    @Serializable
    @SerialName("reminder_snapshot_request")
    data class ReminderSnapshotRequest(
        val requestId: String,
    ) : Message

    @Serializable
    @SerialName("reminder_snapshot_page")
    data class ReminderSnapshotPage(
        val syncId: String,
        val pageIndex: Int,
        val pageCount: Int,
        val generatedAt: Long,
        val lists: List<ReminderListInfo> = emptyList(),
        val reminders: List<ReminderInfo> = emptyList(),
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("calendar_mutation")
    data class CalendarMutation(
        val requestId: String,
        val localKey: String,
        val eventId: String = "",
        val calendarId: String = "",
        val reminder: Boolean = false,
        val deleted: Boolean = false,
        val title: String = "",
        val notes: String = "",
        val location: String = "",
        val startAt: Long = 0,
        val endAt: Long = 0,
        val allDay: Boolean = false,
        val timeZoneId: String = "",
        val updatedAt: Long = 0,
    ) : Message

    @Serializable
    @SerialName("calendar_mutation_result")
    data class CalendarMutationResult(
        val requestId: String,
        val localKey: String,
        val eventId: String = "",
        val accepted: Boolean,
        val error: String? = null,
    ) : Message

    @Serializable
    data class ContactPhone(
        val label: String,
        val number: String,
    )

    @Serializable
    data class ContactInfo(
        val contactId: String,
        val displayName: String,
        val phones: List<ContactPhone>,
        @ByteString
        val photoThumbnail: ByteArray? = null,
    )

    @Serializable
    data class SmsConversation(
        val threadId: String,
        val address: String,
        val displayName: String,
        val preview: String,
        val timestamp: Long,
        val unreadCount: Int,
        @ByteString
        val photoThumbnail: ByteArray? = null,
    )

    @Serializable
    data class SmsItem(
        val messageId: String,
        val body: String,
        val timestamp: Long,
        val outgoing: Boolean,
        @ByteString
        val attachmentData: ByteArray? = null,
        val attachmentMimeType: String? = null,
        val attachmentName: String? = null,
    )

    @Serializable
    @SerialName("contact_list_request")
    data class ContactListRequest(
        val requestId: String,
        val query: String = "",
    ) : Message

    @Serializable
    @SerialName("contact_list")
    data class ContactList(
        val requestId: String,
        val contacts: List<ContactInfo> = emptyList(),
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("sms_threads_request")
    data class SmsThreadsRequest(
        val requestId: String,
    ) : Message

    @Serializable
    @SerialName("sms_threads")
    data class SmsThreads(
        val requestId: String,
        val threads: List<SmsConversation> = emptyList(),
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("sms_thread_request")
    data class SmsThreadRequest(
        val requestId: String,
        val threadId: String,
        val address: String,
    ) : Message

    @Serializable
    @SerialName("sms_thread")
    data class SmsThread(
        val requestId: String,
        val threadId: String,
        val address: String,
        val displayName: String,
        val messages: List<SmsItem> = emptyList(),
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("send_sms")
    data class SendSms(
        val requestId: String,
        val address: String,
        val text: String,
    ) : Message

    @Serializable
    @SerialName("send_mms")
    data class SendMms(
        val requestId: String,
        val address: String,
        val text: String,
        val downloadToken: String,
        val fileName: String,
        val mimeType: String,
        val sizeBytes: Long,
        val serverPort: Int,
    ) : Message

    @Serializable
    @SerialName("contact_save")
    data class ContactSave(
        val requestId: String,
        val contactId: String = "",
        val displayName: String,
        val phones: List<ContactPhone> = emptyList(),
    ) : Message

    @Serializable
    @SerialName("contact_save_result")
    data class ContactSaveResult(
        val requestId: String,
        val contactId: String = "",
        val accepted: Boolean,
        val contact: ContactInfo? = null,
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("contact_delete")
    data class ContactDelete(
        val requestId: String,
        val contactId: String,
    ) : Message

    @Serializable
    @SerialName("contact_delete_result")
    data class ContactDeleteResult(
        val requestId: String,
        val contactId: String,
        val accepted: Boolean,
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("sms_delete")
    data class SmsDelete(
        val requestId: String,
        val messageId: String,
    ) : Message

    @Serializable
    @SerialName("sms_delete_result")
    data class SmsDeleteResult(
        val requestId: String,
        val messageId: String,
        val accepted: Boolean,
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("place_call")
    data class PlaceCall(
        val requestId: String,
        val number: String,
    ) : Message

    @Serializable
    @SerialName("send_sms_result")
    data class SendSmsResult(
        val requestId: String,
        val accepted: Boolean,
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("sms_changed")
    data class SmsChanged(
        val timestamp: Long,
    ) : Message

    @Serializable
    @SerialName("call_state")
    data class CallState(
        val state: String,
        val phoneNumber: String = "",
        val displayName: String = "",
        val startedAt: Long = 0,
        val isDoNotDisturbActive: Boolean = false,
    ) : Message

    @Serializable
    @SerialName("call_action")
    data class CallAction(
        val requestId: String,
        val action: String,
    ) : Message

    @Serializable
    @SerialName("call_action_result")
    data class CallActionResult(
        val requestId: String,
        val accepted: Boolean,
        val error: String? = null,
    ) : Message

    @Serializable
    @SerialName("unpair")
    data object Unpair : Message
}

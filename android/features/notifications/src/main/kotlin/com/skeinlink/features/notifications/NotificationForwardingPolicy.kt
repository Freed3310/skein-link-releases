package com.skeinlink.features.notifications

import com.skeinlink.core.protocol.Message

internal const val MAX_NOTIFICATION_TITLE_LENGTH = 256
internal const val MAX_NOTIFICATION_BODY_LENGTH = 4_096
private const val DEFAULT_DEDUP_CAPACITY = 256

data class NotificationCandidate(
    val notificationKey: String,
    val packageName: String,
    val appName: String,
    val title: String,
    val body: String,
    val postTime: Long,
    val canOpenOnPhone: Boolean = false,
    val canReply: Boolean = false,
    val canMarkRead: Boolean = false,
    val canArchive: Boolean = false,
    val isDoNotDisturbActive: Boolean = false,
    val isOngoing: Boolean,
    val isGroupSummary: Boolean,
    val isMediaNotification: Boolean = false,
)

private data class NotificationContent(
    val packageName: String,
    val title: String,
    val body: String,
    val canReply: Boolean,
    val canMarkRead: Boolean,
    val canArchive: Boolean,
)

class NotificationForwardingPolicy(
    private val ownPackageName: String,
    private val dedupCapacity: Int = DEFAULT_DEDUP_CAPACITY,
) {
    init {
        require(dedupCapacity > 0)
    }

    private val recentContentByKey = LinkedHashMap<String, NotificationContent>(dedupCapacity, 0.75f, true)

    @Synchronized
    fun toMessage(
        candidate: NotificationCandidate,
        settings: NotificationMirrorSettings,
    ): Message.Notification? {
        val title = candidate.title.trim().take(MAX_NOTIFICATION_TITLE_LENGTH)
        val body = candidate.body.trim().take(MAX_NOTIFICATION_BODY_LENGTH)
        return if (isEligible(candidate, settings) && (title.isNotBlank() || body.isNotBlank())) {
            createMessageIfContentChanged(candidate, title, body)
        } else {
            null
        }
    }

    internal fun isEligible(
        candidate: NotificationCandidate,
        settings: NotificationMirrorSettings,
    ): Boolean =
        settings.enabled &&
            candidate.packageName != ownPackageName &&
            candidate.packageName !in settings.disabledPackages &&
            candidate.notificationKey.isNotBlank() &&
            !candidate.isOngoing &&
            !candidate.isGroupSummary &&
            !candidate.isMediaNotification

    private fun createMessageIfContentChanged(
        candidate: NotificationCandidate,
        title: String,
        body: String,
    ): Message.Notification? {
        val content =
            NotificationContent(
                candidate.packageName,
                title,
                body,
                candidate.canReply,
                candidate.canMarkRead,
                candidate.canArchive,
            )
        return if (recentContentByKey[candidate.notificationKey] == content) {
            null
        } else {
            recentContentByKey[candidate.notificationKey] = content
            trimDedupCache()
            Message.Notification(
                appId = candidate.packageName,
                appName = candidate.appName,
                title = title,
                body = body,
                timestamp = candidate.postTime,
                notificationId = candidate.notificationKey,
                canOpenOnPhone = candidate.canOpenOnPhone,
                canReply = candidate.canReply,
                canMarkRead = candidate.canMarkRead,
                canArchive = candidate.canArchive,
                isDoNotDisturbActive = candidate.isDoNotDisturbActive,
            )
        }
    }

    private fun trimDedupCache() {
        while (recentContentByKey.size > dedupCapacity) {
            recentContentByKey.remove(recentContentByKey.entries.first().key)
        }
    }
}

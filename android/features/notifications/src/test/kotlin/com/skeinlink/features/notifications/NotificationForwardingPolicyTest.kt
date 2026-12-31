package com.skeinlink.features.notifications

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Test

class NotificationForwardingPolicyTest {
    private val enabledSettings = NotificationMirrorSettings()

    @Test
    fun `allowed notification becomes a bounded wire message`() {
        val policy = NotificationForwardingPolicy(OWN_PACKAGE)
        val candidate =
            candidate(
                title = "  ${"T".repeat(MAX_NOTIFICATION_TITLE_LENGTH + 20)}  ",
                body = "  ${"B".repeat(MAX_NOTIFICATION_BODY_LENGTH + 20)}  ",
                canOpenOnPhone = true,
                canReply = true,
                canMarkRead = true,
                canArchive = true,
                isDoNotDisturbActive = true,
            )

        val message = requireNotNull(policy.toMessage(candidate, enabledSettings))

        assertEquals(APP_PACKAGE, message.appId)
        assertEquals(MAX_NOTIFICATION_TITLE_LENGTH, message.title.length)
        assertEquals(MAX_NOTIFICATION_BODY_LENGTH, message.body.length)
        assertEquals(candidate.postTime, message.timestamp)
        assertEquals(candidate.notificationKey, message.notificationId)
        assertEquals(true, message.canOpenOnPhone)
        assertEquals(true, message.canReply)
        assertEquals(true, message.canMarkRead)
        assertEquals(true, message.canArchive)
        assertEquals(true, message.isDoNotDisturbActive)
    }

    @Test
    fun `mirroring is opt-out at both feature and app level`() {
        val policy = NotificationForwardingPolicy(OWN_PACKAGE)

        assertNotNull(policy.toMessage(candidate(notificationKey = "key-1"), enabledSettings))
        assertNull(
            policy.toMessage(
                candidate(notificationKey = "key-2"),
                NotificationMirrorSettings(enabled = false),
            ),
        )
        assertNull(
            policy.toMessage(
                candidate(notificationKey = "key-3"),
                NotificationMirrorSettings(disabledPackages = setOf(APP_PACKAGE)),
            ),
        )
        assertNotNull(
            policy.toMessage(
                candidate(notificationKey = "key-4"),
                NotificationMirrorSettings(disabledPackages = setOf("other.app")),
            ),
        )
    }

    @Test
    fun `own ongoing group summary and empty notifications are rejected`() {
        val policy = NotificationForwardingPolicy(OWN_PACKAGE)

        assertNull(policy.toMessage(candidate(packageName = OWN_PACKAGE), enabledSettings))
        assertNull(policy.toMessage(candidate(isOngoing = true), enabledSettings))
        assertNull(policy.toMessage(candidate(isGroupSummary = true), enabledSettings))
        assertNull(policy.toMessage(candidate(isMediaNotification = true), enabledSettings))
        assertNull(policy.toMessage(candidate(title = " ", body = ""), enabledSettings))
    }

    @Test
    fun `media control is rejected without disabling ordinary notifications from the same app`() {
        val policy = NotificationForwardingPolicy(OWN_PACKAGE)

        assertNull(
            policy.toMessage(
                candidate(notificationKey = "media", isMediaNotification = true),
                enabledSettings,
            ),
        )
        assertNotNull(
            policy.toMessage(
                candidate(notificationKey = "ordinary"),
                enabledSettings,
            ),
        )
    }

    @Test
    fun `an exact repost is deduplicated but changed content is forwarded`() {
        val policy = NotificationForwardingPolicy(OWN_PACKAGE)
        val original = candidate()

        assertNotNull(policy.toMessage(original, enabledSettings))
        assertNull(policy.toMessage(original, enabledSettings))
        assertNotNull(policy.toMessage(original.copy(body = "changed"), enabledSettings))
        assertNotNull(policy.toMessage(original.copy(body = "changed", canReply = true), enabledSettings))
    }

    @Test
    fun `blank notification key is rejected`() {
        val policy = NotificationForwardingPolicy(OWN_PACKAGE)

        assertNull(policy.toMessage(candidate(notificationKey = ""), enabledSettings))
    }

    private fun candidate(
        notificationKey: String = "key-1",
        packageName: String = APP_PACKAGE,
        appName: String = "Test App",
        title: String = "Title",
        body: String = "Body",
        canOpenOnPhone: Boolean = false,
        canReply: Boolean = false,
        canMarkRead: Boolean = false,
        canArchive: Boolean = false,
        isDoNotDisturbActive: Boolean = false,
        isOngoing: Boolean = false,
        isGroupSummary: Boolean = false,
        isMediaNotification: Boolean = false,
    ) = NotificationCandidate(
        notificationKey = notificationKey,
        packageName = packageName,
        appName = appName,
        title = title,
        body = body,
        postTime = 1_000L,
        canOpenOnPhone = canOpenOnPhone,
        canReply = canReply,
        canMarkRead = canMarkRead,
        canArchive = canArchive,
        isDoNotDisturbActive = isDoNotDisturbActive,
        isOngoing = isOngoing,
        isGroupSummary = isGroupSummary,
        isMediaNotification = isMediaNotification,
    )

    private companion object {
        const val OWN_PACKAGE = "com.skeinlink.app"
        const val APP_PACKAGE = "com.example.allowed"
    }
}

package com.skeinlink.features.notifications

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class NotificationReplyRulesTest {
    private val now = 1_700_000_000_000L

    @Test
    fun `accepts a recent non-empty reply`() {
        assertTrue(NotificationReplyRules.isValid("notification-key", "reply-1", now, "Привет!", now))
    }

    @Test
    fun `rejects blank oversized and stale replies`() {
        assertFalse(NotificationReplyRules.isValid("", "reply-1", now, "Привет!", now))
        assertFalse(NotificationReplyRules.isValid("notification-key", "", now, "Привет!", now))
        assertFalse(NotificationReplyRules.isValid("notification-key", "reply-1", now, "   ", now))
        assertFalse(NotificationReplyRules.isValid("notification-key", "reply-1", now, "x".repeat(4_097), now))
        assertFalse(NotificationReplyRules.isValid("notification-key", "reply-1", now - 180_001L, "Hi", now))
        assertFalse(NotificationReplyRules.isValid("notification-key", "reply-1", now + 30_001L, "Hi", now))
    }

    @Test
    fun `quick actions accept only fresh supported actions`() {
        assertTrue(NotificationQuickActionRules.isValid("notification-key", "action-1", now, now - 1, "mark_read", now))
        assertTrue(NotificationQuickActionRules.isValid("notification-key", "action-2", now, now - 1, "archive", now))
        assertTrue(NotificationQuickActionRules.isValid("notification-key", "action-3", now, now - 1, "close", now))
        assertFalse(NotificationQuickActionRules.isValid("notification-key", "action-3", now, now - 1, "delete", now))
        assertFalse(
            NotificationQuickActionRules.isValid(
                "notification-key",
                "action-4",
                now - 180_001L,
                now - 1,
                "archive",
                now,
            ),
        )
        assertFalse(NotificationQuickActionRules.isValid("", "action-5", now, now - 1, "archive", now))
        assertFalse(NotificationQuickActionRules.isValid("notification-key", "action-6", now, 0, "archive", now))
    }
}

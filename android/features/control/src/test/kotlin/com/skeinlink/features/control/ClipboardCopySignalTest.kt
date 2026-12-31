package com.skeinlink.features.control

import android.view.accessibility.AccessibilityEvent
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ClipboardCopySignalTest {
    @Test
    fun `repeated sensitive copies use the SystemUI live region description`() {
        for ((source, expected) in listOf(
            "com.android.systemui:id/clipboard_announcement_live_region" to true,
            "com.google.android.systemui:id/clipboard_announcement_live_region" to true,
            "com.android.systemui:id/clipboard_ui" to false,
            "com.android.systemui:id/clock" to false,
            "com.example.app:id/clipboard_announcement_live_region" to false,
            null to false,
        )) {
            assertEquals(
                source,
                expected,
                ClipboardCopySignal.isFreshOverlaySignal(
                    AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED,
                    423,
                    423,
                    AccessibilityEvent.CONTENT_CHANGE_TYPE_CONTENT_DESCRIPTION,
                    source,
                ),
            )
        }
    }

    @Test
    fun `Russian hidden clipboard announcement is recognized without a new overlay window`() {
        assertTrue(
            ClipboardCopySignal.isCopyConfirmation(
                AccessibilityEvent.TYPE_ANNOUNCEMENT,
                listOf("Текст скопирован"),
            ),
        )
        assertTrue(
            ClipboardCopySignal.isCopyConfirmation(
                AccessibilityEvent.TYPE_NOTIFICATION_STATE_CHANGED,
                listOf("Код скопирован"),
            ),
        )
        assertFalse(
            ClipboardCopySignal.isCopyConfirmation(
                AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED,
                listOf("Текст скопирован"),
            ),
        )
    }

    @Test
    fun `overlay layout and dismissal do not re-read but new text remains supported`() {
        assertTrue(ClipboardCopySignal.isFreshOverlaySignal(AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED, 423, null, 0))
        assertFalse(ClipboardCopySignal.isFreshOverlaySignal(AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED, 423, 423, 0))
        assertTrue(
            ClipboardCopySignal.isFreshOverlaySignal(
                AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED,
                423,
                423,
                AccessibilityEvent.CONTENT_CHANGE_TYPE_TEXT,
            ),
        )
        assertFalse(
            ClipboardCopySignal.isFreshOverlaySignal(
                AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED,
                423,
                423,
                AccessibilityEvent.CONTENT_CHANGE_TYPE_SUBTREE,
            ),
        )
        assertTrue(
            ClipboardCopySignal.isFreshOverlaySignal(AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED, 424, 423, 0),
        )
    }

    @Test
    fun `Pixel overlay state event does not require a windows added event`() {
        assertTrue(
            ClipboardCopySignal.isOverlayWindowEvent(
                AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED,
                0,
                "com.android.systemui",
            ),
        )
        assertTrue(
            ClipboardCopySignal.isOverlayWindowEvent(
                AccessibilityEvent.TYPE_WINDOWS_CHANGED,
                AccessibilityEvent.WINDOWS_CHANGE_ADDED,
                null,
            ),
        )
        assertFalse(
            ClipboardCopySignal.isOverlayWindowEvent(
                AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED,
                0,
                "ru.libapp",
            ),
        )
        assertFalse(
            ClipboardCopySignal.isOverlayWindowEvent(
                AccessibilityEvent.TYPE_WINDOWS_CHANGED,
                AccessibilityEvent.WINDOWS_CHANGE_REMOVED,
                null,
            ),
        )
    }

    @Test
    fun `overlay content and late title events remain eligible but app content is ignored`() {
        assertTrue(
            ClipboardCopySignal.isOverlayWindowEvent(
                AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED,
                0,
                "com.android.systemui",
            ),
        )
        assertTrue(
            ClipboardCopySignal.isOverlayWindowEvent(
                AccessibilityEvent.TYPE_WINDOWS_CHANGED,
                AccessibilityEvent.WINDOWS_CHANGE_TITLE,
                null,
            ),
        )
        assertFalse(
            ClipboardCopySignal.isOverlayWindowEvent(
                AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED,
                0,
                "ru.libapp",
            ),
        )
    }

    @Test
    fun `Pixel clipboard overlay is recognized without copied label`() {
        assertTrue(
            ClipboardCopySignal.isClipboardOverlay(
                packageName = "com.google.android.systemui",
                title = "ClipboardOverlay",
                isSystemWindow = true,
            ),
        )
    }

    @Test
    fun `Pixel clipboard structure is recognized with missing window title`() {
        assertTrue(ClipboardCopySignal.isClipboardOverlay("com.android.systemui", null, true, true))
        assertTrue(ClipboardCopySignal.isClipboardOverlay("com.google.android.systemui", null, true, true))
        assertFalse(ClipboardCopySignal.isClipboardOverlay("com.android.systemui", null, true, false))
        assertFalse(ClipboardCopySignal.isClipboardOverlay("com.example.app", null, true, true))
        assertFalse(ClipboardCopySignal.isClipboardOverlay("com.android.systemui", null, false, true))
    }

    @Test
    fun `unrelated SystemUI and app windows are ignored`() {
        assertFalse(ClipboardCopySignal.isClipboardOverlay("com.google.android.systemui", "Screenshot", true))
        assertFalse(ClipboardCopySignal.isClipboardOverlay("com.example.app", "ClipboardOverlay", true))
        assertFalse(ClipboardCopySignal.isClipboardOverlay("com.google.android.systemui", "ClipboardOverlay", false))
    }

    @Test
    fun `existing copied announcement remains supported`() {
        assertTrue(
            ClipboardCopySignal.isCopyConfirmation(
                AccessibilityEvent.TYPE_ANNOUNCEMENT,
                listOf("Скопировано"),
            ),
        )
        assertFalse(
            ClipboardCopySignal.isCopyConfirmation(
                AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED,
                listOf("Скопировано"),
            ),
        )
    }
}

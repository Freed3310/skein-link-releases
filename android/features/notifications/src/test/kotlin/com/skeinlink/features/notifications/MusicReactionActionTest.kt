package com.skeinlink.features.notifications

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class MusicReactionActionTest {
    @Test
    fun `recognizes Yandex Music reaction labels`() {
        assertEquals(MusicReactionKind.LIKE, musicReactionKind("opaque-like", "Нравится Не выбрано"))
        assertEquals(MusicReactionKind.DISLIKE, musicReactionKind("opaque-dislike", "Не нравится Не выбрано"))
        assertFalse(musicReactionSelected("Нравится Не выбрано"))
        assertTrue(musicReactionSelected("Нравится Выбрано"))
    }

    @Test
    fun `matches English action identifiers but ignores unrelated actions`() {
        assertEquals(MusicReactionKind.LIKE, musicReactionKind("player.thumb_up", "Add to favorites"))
        assertEquals(MusicReactionKind.DISLIKE, musicReactionKind("player.thumb_down", "Thumbs down"))
        assertNull(musicReactionKind("player.repeat", "Repeat track"))
        assertFalse(musicReactionSelected("Like Not selected"))
        assertTrue(musicReactionSelected("Like Selected"))
    }
}

package com.skeinlink.features.control

import org.junit.Assert.assertEquals
import org.junit.Test

class RemoteControlDispatcherTest {
    @Test
    fun `universal pointer clamps entry and movement to normalized display`() {
        val entered = UniversalPointerState().enter(-1, 12_000)
        assertEquals(UniversalPointerState(active = true, x = 0, y = 10_000), entered)
        assertEquals(UniversalPointerState(active = true, x = 10_000, y = 0), entered.move(15_000, -20))
        assertEquals(UniversalPointerState(), entered.exit())
    }

    @Test
    fun `maps normalized coordinates to bounded display pixels`() {
        assertEquals(0f, normalizedRemoteCoordinate(-100, 1_080))
        assertEquals(540f, normalizedRemoteCoordinate(5_000, 1_081))
        assertEquals(1_079f, normalizedRemoteCoordinate(15_000, 1_080))
        assertEquals(0f, normalizedRemoteCoordinate(5_000, 0))
    }

    @Test
    fun `keeps the held duration so a long press stays a long press`() {
        assertEquals(700L, remoteGestureDurationMs("tap", 700))
        assertEquals(50L, remoteGestureDurationMs("tap", 10))
        assertEquals(2_000L, remoteGestureDurationMs("tap", 9_000))
        assertEquals(80L, remoteGestureDurationMs("swipe", 0))
        assertEquals(160L, remoteGestureDurationMs("swipe", 160))
    }

    @Test
    fun `treats a field as empty while it shows a hint`() {
        assertEquals(true, isFieldShowingHint(flag = true, text = "Поиск", hint = "Поиск"))
        assertEquals(true, isFieldShowingHint(flag = false, text = "Поиск", hint = "Поиск"))
        assertEquals(false, isFieldShowingHint(flag = false, text = "Поиска", hint = "Поиск"))
        assertEquals(false, isFieldShowingHint(flag = false, text = "", hint = "Поиск"))
        assertEquals(false, isFieldShowingHint(flag = false, text = null, hint = null))
    }

    @Test
    fun `inserts text at selection and replaces selected range`() {
        assertEquals("hello!", updatedRemoteText("hello", 5, 5, "text", "!"))
        assertEquals("hello", updatedRemoteText("hallo", 1, 2, "text", "e"))
        assertEquals("start", updatedRemoteText("start", -1, -1, "text", ""))
    }

    @Test
    fun `deletes a selection or one complete unicode code point`() {
        assertEquals("ho", updatedRemoteText("hello", 1, 4, "delete_backward", ""))
        assertEquals("a", updatedRemoteText("a😀", 3, 3, "delete_backward", ""))
        assertEquals("", updatedRemoteText("", 0, 0, "delete_backward", ""))
    }

    @Test
    fun `forward delete removes selection or next unicode code point`() {
        assertEquals("ho", updatedRemoteText("hello", 1, 4, "delete_forward", ""))
        assertEquals("ab", updatedRemoteText("a😀b", 1, 1, "delete_forward", ""))
        assertEquals("a", updatedRemoteText("a", 1, 1, "delete_forward", ""))
    }
}

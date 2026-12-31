package com.skeinlink.features.control

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class RemoteSecureInputTest {
    private data class FakeNode(
        val id: String? = null,
        val pkg: String = "com.android.systemui",
        val isPassword: Boolean = false,
        val isFocused: Boolean = false,
        val isVisible: Boolean = true,
        val children: List<FakeNode> = emptyList(),
    )

    @Test
    fun `collectTreeMatches finds nested compose bouncer nodes in bfs order`() {
        val pinEntry = FakeNode(id = "com.android.systemui:id/pinEntry", isPassword = true, isFocused = true)
        val deleteBtn = FakeNode(id = "com.android.systemui:id/delete_button")
        val enterBtn = FakeNode(id = "com.android.systemui:id/key_enter")
        val grid = FakeNode(id = "com.android.systemui:id/pin_pad_grid", children = listOf(deleteBtn, enterBtn))
        val root =
            FakeNode(
                id = "com.android.systemui:id/scene_window_root",
                children =
                    listOf(
                        FakeNode(
                            children =
                                listOf(
                                    FakeNode(id = "element:BouncerContent", children = listOf(pinEntry, grid)),
                                ),
                        ),
                    ),
            )
        val ids =
            collectTreeMatches(root, { it.children.asSequence() }) {
                it.pkg == "com.android.systemui" &&
                    it.id in
                    setOf(
                        "com.android.systemui:id/pinEntry",
                        "com.android.systemui:id/pin_pad_grid",
                        "com.android.systemui:id/delete_button",
                        "com.android.systemui:id/key_enter",
                    )
            }.map { it.id }
        assertEquals(
            listOf(
                "com.android.systemui:id/pinEntry",
                "com.android.systemui:id/pin_pad_grid",
                "com.android.systemui:id/delete_button",
                "com.android.systemui:id/key_enter",
            ),
            ids,
        )
    }

    @Test
    fun `collectTreeMatches filters by package focus and visibility`() {
        val foreign = FakeNode(id = "foreign", pkg = "com.example.app", isPassword = true, isFocused = true)
        val unfocused = FakeNode(id = "unfocused", isPassword = true, isFocused = false)
        val hidden = FakeNode(id = "hidden", isPassword = true, isFocused = true, isVisible = false)
        val target = FakeNode(id = "target", isPassword = true, isFocused = true, isVisible = true)
        val root = FakeNode(children = listOf(foreign, unfocused, hidden, target))
        val found =
            collectTreeMatches(root, { it.children.asSequence() }) {
                it.pkg == "com.android.systemui" && it.isPassword && it.isFocused && it.isVisible
            }
        assertEquals(listOf("target"), found.map { it.id })
    }

    @Test
    fun `collectTreeMatches stops at maxNodes bound`() {
        val root = FakeNode(id = "n0", children = (1..20).map { FakeNode(id = "n$it") })
        val visited = collectTreeMatches(root, { it.children.asSequence() }, maxNodes = 5) { true }
        assertEquals(5, visited.size)
        assertEquals(listOf("n0", "n1", "n2", "n3", "n4"), visited.map { it.id })
    }

    @Test
    fun `compose pin grid maps labels independently of order and ignores action keys`() {
        val buttons = "7301486529".mapIndexed { index, digit -> digit.toString() to index }
        val grid = completePinGrid(buttons + listOf("delete" to 10, "enter" to 11))
        assertEquals(10, grid.size)
        assertEquals(2, grid['0'])
        assertEquals(0, grid['7'])
    }

    @Test
    fun `incomplete or ambiguous pin grid is rejected before input`() {
        val buttons = ('0'..'9').map { it.toString() to it }
        assertTrue(completePinGrid(buttons.drop(1)).isEmpty())
        assertTrue(completePinGrid(buttons + buttons.first()).isEmpty())
        assertTrue(completePinGrid(buttons.drop(1) + buttons.last()).isEmpty())
    }

    @Test
    fun `pin only accepts a complete ascii digit value`() {
        assertTrue(isSupportedRemoteSecret("1234", pin = true))
        for (invalid in listOf("", "123", "123x", "１２３４", "1234\n", "1".repeat(17))) {
            assertFalse(isSupportedRemoteSecret(invalid, pin = true))
        }
    }

    @Test
    fun `password supports unicode but rejects empty control and oversized input`() {
        assertTrue(isSupportedRemoteSecret("Пароль! abc 😀", pin = false))
        for (invalid in listOf("", "pass\nword", "\u0000", "a".repeat(129))) {
            assertFalse(isSupportedRemoteSecret(invalid, pin = false))
        }
    }
}

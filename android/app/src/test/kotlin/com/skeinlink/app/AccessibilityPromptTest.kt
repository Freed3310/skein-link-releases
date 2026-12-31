package com.skeinlink.app

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class AccessibilityPromptTest {
    @Test
    fun `disabled service shows prompt only before it has been shown`() {
        assertTrue(shouldShowAccessibilityPrompt(enabled = false, hasShown = false))
        assertFalse(shouldShowAccessibilityPrompt(enabled = false, hasShown = true))
    }

    @Test
    fun `enabled service never shows prompt`() {
        assertFalse(shouldShowAccessibilityPrompt(enabled = true, hasShown = false))
        assertFalse(shouldShowAccessibilityPrompt(enabled = true, hasShown = true))
    }
}

package com.skeinlink.app

import org.junit.Assert.assertEquals
import org.junit.Test

class AppLanguageTest {
    @Test
    fun `fresh install follows the system language`() {
        assertEquals(AppLanguage.SYSTEM, appLanguageFromStored(null))
    }

    @Test
    fun `invalid persisted value falls back to the system language`() {
        assertEquals(AppLanguage.SYSTEM, appLanguageFromStored("REMOVED_LANGUAGE"))
    }

    @Test
    fun `explicit language choice is preserved`() {
        assertEquals(AppLanguage.RUSSIAN, appLanguageFromStored(AppLanguage.RUSSIAN.name))
        assertEquals(AppLanguage.ENGLISH, appLanguageFromStored(AppLanguage.ENGLISH.name))
    }
}

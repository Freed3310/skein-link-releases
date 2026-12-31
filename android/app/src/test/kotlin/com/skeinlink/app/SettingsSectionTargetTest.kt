package com.skeinlink.app

import org.junit.Assert.assertEquals
import org.junit.Test

class SettingsSectionTargetTest {
    @Test
    fun `settings without a deep link open the category overview`() {
        assertEquals(SettingsPage.OVERVIEW, null.settingsPage())
    }

    @Test
    fun `calendar deep link opens synchronization settings`() {
        assertEquals(SettingsPage.SYNCHRONIZATION, SettingsSectionTarget.CALENDAR.settingsPage())
    }

    @Test
    fun `notification return opens synchronization settings`() {
        assertEquals(SettingsPage.SYNCHRONIZATION, SettingsSectionTarget.SYNCHRONIZATION.settingsPage())
    }

    @Test
    fun `calendar deep link returns straight to home`() {
        assertEquals(true, SettingsSectionTarget.CALENDAR.returnsToHomeOnBack())
        assertEquals(false, SettingsSectionTarget.SYNCHRONIZATION.returnsToHomeOnBack())
        assertEquals(false, null.returnsToHomeOnBack())
    }
}

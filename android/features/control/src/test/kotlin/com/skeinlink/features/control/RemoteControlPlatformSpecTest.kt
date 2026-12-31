package com.skeinlink.features.control

import com.skeinlink.core.pairing.DeviceType
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class RemoteControlPlatformSpecTest {
    @Test
    fun `mac peer keeps mac modifiers shortcuts gestures and unlock action`() {
        val controls = remotePlatformControls(DeviceType.MAC)
        assertEquals(
            listOf("⌘" to 1, "⌥" to 2, "⌃" to 4, "⇧" to 8, "fn" to 16),
            controls.modifiers.map { it.label to it.bit },
        )
        assertEquals(
            listOf(
                Triple("⌘C", 1, "c"),
                Triple("⌘V", 1, "v"),
                Triple("⌘X", 1, "x"),
                Triple("⌘Z", 1, "z"),
                Triple("⌘A", 1, "a"),
                Triple("⌘Space", 1, "space"),
            ),
            controls.shortcuts.map { Triple(it.label, it.modifierMask, it.key) },
        )
        assertEquals(
            listOf(
                R.string.mac_control_mission_control to "mac_mission_control",
                R.string.mac_control_app_expose to "mac_app_expose",
                R.string.mac_control_previous_space to "mac_space_left",
                R.string.mac_control_next_space to "mac_space_right",
                R.string.mac_control_show_desktop to "mac_show_desktop",
            ),
            controls.gestures.map { it.labelRes to it.action },
        )
        assertTrue(controls.showUnlockAction)
    }

    @Test
    fun `windows peer switches modifiers shortcuts gestures and hides unlock action`() {
        val controls = remotePlatformControls(DeviceType.WINDOWS)
        assertEquals(
            listOf("Ctrl" to 4, "Alt" to 2, "Shift" to 8, "Win" to 1),
            controls.modifiers.map { it.label to it.bit },
        )
        assertEquals(
            listOf(
                Triple("Ctrl+C", 4, "c"),
                Triple("Ctrl+V", 4, "v"),
                Triple("Ctrl+X", 4, "x"),
                Triple("Ctrl+Z", 4, "z"),
                Triple("Ctrl+A", 4, "a"),
                Triple("Win+S", 1, "s"),
            ),
            controls.shortcuts.map { Triple(it.label, it.modifierMask, it.key) },
        )
        assertEquals(
            listOf(
                R.string.win_control_task_view to "mac_mission_control",
                R.string.win_control_switch_apps to "mac_app_expose",
                R.string.mac_control_previous_space to "mac_space_left",
                R.string.mac_control_next_space to "mac_space_right",
                R.string.mac_control_show_desktop to "mac_show_desktop",
            ),
            controls.gestures.map { it.labelRes to it.action },
        )
        assertFalse(controls.showUnlockAction)
    }

    @Test
    fun `remote_control_disabled and accessibility_required revoke accessGranted`() {
        assertTrue(shouldRevokeRemoteAccess("remote_control_disabled"))
        assertTrue(shouldRevokeRemoteAccess("accessibility_required"))
        assertFalse(shouldRevokeRemoteAccess("unsupported_key"))
        assertFalse(shouldRevokeRemoteAccess(null))
    }
}

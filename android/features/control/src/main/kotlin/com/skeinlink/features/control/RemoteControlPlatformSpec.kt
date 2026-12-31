package com.skeinlink.features.control

import androidx.annotation.StringRes
import com.skeinlink.core.pairing.DeviceType

internal data class RemoteModifierSpec(
    val label: String,
    val bit: Int,
)

internal data class RemoteShortcutSpec(
    val label: String,
    val modifierMask: Int,
    val key: String,
)

internal data class RemoteGestureSpec(
    @StringRes val labelRes: Int,
    val action: String,
)

internal data class RemotePlatformControls(
    val modifiers: List<RemoteModifierSpec>,
    val shortcuts: List<RemoteShortcutSpec>,
    val gestures: List<RemoteGestureSpec>,
    val showUnlockAction: Boolean,
)

internal fun remotePlatformControls(peerType: DeviceType): RemotePlatformControls =
    if (peerType == DeviceType.WINDOWS) {
        WINDOWS_REMOTE_CONTROLS
    } else {
        MAC_REMOTE_CONTROLS
    }

private val WINDOWS_REMOTE_CONTROLS =
    RemotePlatformControls(
        modifiers =
            listOf(
                RemoteModifierSpec("Ctrl", 4),
                RemoteModifierSpec("Alt", 2),
                RemoteModifierSpec("Shift", 8),
                RemoteModifierSpec("Win", 1),
            ),
        shortcuts =
            listOf(
                RemoteShortcutSpec("Ctrl+C", 4, "c"),
                RemoteShortcutSpec("Ctrl+V", 4, "v"),
                RemoteShortcutSpec("Ctrl+X", 4, "x"),
                RemoteShortcutSpec("Ctrl+Z", 4, "z"),
                RemoteShortcutSpec("Ctrl+A", 4, "a"),
                RemoteShortcutSpec("Win+S", 1, "s"),
            ),
        gestures =
            listOf(
                RemoteGestureSpec(R.string.win_control_task_view, "mac_mission_control"),
                RemoteGestureSpec(R.string.win_control_switch_apps, "mac_app_expose"),
                RemoteGestureSpec(R.string.mac_control_previous_space, "mac_space_left"),
                RemoteGestureSpec(R.string.mac_control_next_space, "mac_space_right"),
                RemoteGestureSpec(R.string.mac_control_show_desktop, "mac_show_desktop"),
            ),
        showUnlockAction = false,
    )

private val MAC_REMOTE_CONTROLS =
    RemotePlatformControls(
        modifiers =
            listOf(
                RemoteModifierSpec("⌘", 1),
                RemoteModifierSpec("⌥", 2),
                RemoteModifierSpec("⌃", 4),
                RemoteModifierSpec("⇧", 8),
                RemoteModifierSpec("fn", 16),
            ),
        shortcuts =
            listOf(
                RemoteShortcutSpec("⌘C", 1, "c"),
                RemoteShortcutSpec("⌘V", 1, "v"),
                RemoteShortcutSpec("⌘X", 1, "x"),
                RemoteShortcutSpec("⌘Z", 1, "z"),
                RemoteShortcutSpec("⌘A", 1, "a"),
                RemoteShortcutSpec("⌘Space", 1, "space"),
            ),
        gestures =
            listOf(
                RemoteGestureSpec(R.string.mac_control_mission_control, "mac_mission_control"),
                RemoteGestureSpec(R.string.mac_control_app_expose, "mac_app_expose"),
                RemoteGestureSpec(R.string.mac_control_previous_space, "mac_space_left"),
                RemoteGestureSpec(R.string.mac_control_next_space, "mac_space_right"),
                RemoteGestureSpec(R.string.mac_control_show_desktop, "mac_show_desktop"),
            ),
        showUnlockAction = true,
    )

package com.skeinlink.features.control

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.VolumeDown
import androidx.compose.material.icons.automirrored.outlined.VolumeUp
import androidx.compose.material.icons.outlined.BrightnessHigh
import androidx.compose.material.icons.outlined.BrightnessLow
import androidx.compose.material.icons.outlined.Lock
import androidx.compose.material.icons.outlined.LockOpen
import androidx.compose.material.icons.outlined.Mouse
import androidx.compose.material.icons.outlined.PlayArrow
import androidx.compose.material.icons.outlined.SkipNext
import androidx.compose.material.icons.outlined.SkipPrevious
import androidx.compose.material.icons.outlined.Slideshow
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Slider
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import com.skeinlink.design.SkeinLinkEasing
import com.skeinlink.design.skeinLinkHeadingInset

@Composable
internal fun MacSystemControls(
    onCommand: (MacRemoteCommand) -> Unit,
    enabled: Boolean,
    showUnlockAction: Boolean,
    pointerMode: Boolean,
    onPointerModeChange: (Boolean) -> Unit,
    motionMode: Boolean,
    motionAvailable: Boolean,
    onMotionModeChange: (Boolean) -> Unit,
    onMotionSensitivityChange: (Float) -> Unit,
) {
    var presentationMode by rememberSaveable { mutableStateOf(false) }
    LaunchedEffect(presentationMode) {
        if (!presentationMode) onPointerModeChange(false)
    }
    SystemControlPanel(onCommand, enabled, showUnlockAction)
    PresentationPanel(
        enabled = enabled,
        presentationMode = presentationMode,
        pointerMode = pointerMode,
        onPresentationModeChange = { presentationMode = it },
        onPointerModeChange = onPointerModeChange,
        motionMode = motionMode,
        motionAvailable = motionAvailable,
        onMotionModeChange = onMotionModeChange,
        onMotionSensitivityChange = onMotionSensitivityChange,
        onCommand = onCommand,
    )
}

@Composable
@OptIn(ExperimentalLayoutApi::class)
private fun SystemControlPanel(
    onCommand: (MacRemoteCommand) -> Unit,
    enabled: Boolean,
    showUnlockAction: Boolean,
) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(
            stringResource(R.string.mac_control_system),
            modifier = Modifier.skeinLinkHeadingInset(),
            style = MaterialTheme.typography.titleMedium,
            color = MaterialTheme.colorScheme.onSurface,
        )
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            RemoteActionChip(Icons.Outlined.BrightnessLow, R.string.mac_control_brightness_down, enabled) {
                onCommand(MacRemoteCommand("mac_brightness_down"))
            }
            RemoteActionChip(Icons.Outlined.BrightnessHigh, R.string.mac_control_brightness_up, enabled) {
                onCommand(MacRemoteCommand("mac_brightness_up"))
            }
            RemoteActionChip(Icons.AutoMirrored.Outlined.VolumeDown, R.string.mac_control_volume_down, enabled) {
                onCommand(MacRemoteCommand("mac_volume_down"))
            }
            RemoteActionChip(Icons.AutoMirrored.Outlined.VolumeUp, R.string.mac_control_volume_up, enabled) {
                onCommand(MacRemoteCommand("mac_volume_up"))
            }
            RemoteActionChip(Icons.Outlined.SkipPrevious, R.string.mac_control_previous_track, enabled) {
                onCommand(MacRemoteCommand("mac_media_previous"))
            }
            RemoteActionChip(Icons.Outlined.PlayArrow, R.string.mac_control_play_pause, enabled) {
                onCommand(MacRemoteCommand("mac_media_play_pause"))
            }
            RemoteActionChip(Icons.Outlined.SkipNext, R.string.mac_control_next_track, enabled) {
                onCommand(MacRemoteCommand("mac_media_next"))
            }
            val peer = activePeerLabel()
            RemoteActionChip(Icons.Outlined.Lock, stringResource(R.string.mac_control_lock, peer), enabled) {
                onCommand(MacRemoteCommand("mac_lock"))
            }
            if (showUnlockAction) {
                RemoteActionChip(Icons.Outlined.LockOpen, stringResource(R.string.mac_control_unlock, peer), enabled) {
                    onCommand(MacRemoteCommand("mac_unlock"))
                }
            }
        }
    }
}

@Composable
@OptIn(ExperimentalLayoutApi::class)
private fun PresentationPanel(
    enabled: Boolean,
    presentationMode: Boolean,
    pointerMode: Boolean,
    onPresentationModeChange: (Boolean) -> Unit,
    onPointerModeChange: (Boolean) -> Unit,
    motionMode: Boolean,
    motionAvailable: Boolean,
    onMotionModeChange: (Boolean) -> Unit,
    onMotionSensitivityChange: (Float) -> Unit,
    onCommand: (MacRemoteCommand) -> Unit,
) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(
            stringResource(R.string.mac_control_presentation),
            modifier = Modifier.skeinLinkHeadingInset(),
            style = MaterialTheme.typography.titleMedium,
            color = MaterialTheme.colorScheme.onSurface,
        )
        RemoteControlButton(
            selected = presentationMode,
            onClick = { onPresentationModeChange(!presentationMode) },
            enabled = enabled,
            icon = Icons.Outlined.Slideshow,
            label = stringResource(R.string.mac_control_presentation_mode),
        )
        AnimatedVisibility(
            visible = presentationMode,
            enter =
                fadeIn(tween(240, easing = SkeinLinkEasing)) + expandVertically(tween(240, easing = SkeinLinkEasing)),
            exit =
                fadeOut(tween(160, easing = SkeinLinkEasing)) + shrinkVertically(tween(240, easing = SkeinLinkEasing)),
        ) {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                FlowRow(
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    RemoteActionChip(Icons.Outlined.SkipPrevious, R.string.mac_control_previous_slide, enabled) {
                        onCommand(MacRemoteCommand("mac_presentation_previous"))
                    }
                    RemoteControlButton(
                        selected = pointerMode,
                        onClick = { onPointerModeChange(!pointerMode) },
                        enabled = enabled,
                        icon = Icons.Outlined.Mouse,
                        label = stringResource(R.string.mac_control_pointer),
                    )
                    RemoteActionChip(Icons.Outlined.SkipNext, R.string.mac_control_next_slide, enabled) {
                        onCommand(MacRemoteCommand("mac_presentation_next"))
                    }
                }
                MotionModePicker(enabled, motionMode, motionAvailable, onMotionModeChange, onMotionSensitivityChange)
            }
        }
    }
}

@Composable
internal fun MacControlHeading(visible: Boolean) {
    if (visible) {
        Text(
            stringResource(R.string.mac_control_title, activePeerLabel()),
            modifier = Modifier.skeinLinkHeadingInset(),
            style = MaterialTheme.typography.titleLarge,
            color = MaterialTheme.colorScheme.onSurface,
        )
    }
}

@Composable
@OptIn(ExperimentalLayoutApi::class)
private fun MotionModePicker(
    enabled: Boolean,
    motionMode: Boolean,
    motionAvailable: Boolean,
    onMotionModeChange: (Boolean) -> Unit,
    onMotionSensitivityChange: (Float) -> Unit,
) {
    var sensitivity by rememberSaveable { mutableFloatStateOf(1f) }
    LaunchedEffect(sensitivity) { onMotionSensitivityChange(sensitivity) }
    if (motionAvailable) {
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            RemoteControlButton(
                label = stringResource(R.string.mac_control_motion_title),
                enabled = enabled,
                selected = motionMode,
                onClick = { onMotionModeChange(true) },
            )
            RemoteControlButton(
                label = stringResource(R.string.mac_control_trackpad),
                enabled = enabled,
                selected = !motionMode,
                onClick = { onMotionModeChange(false) },
            )
        }
        if (motionMode) {
            Text(
                stringResource(R.string.mac_control_motion_sensitivity),
                modifier = Modifier.skeinLinkHeadingInset(),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Slider(
                value = sensitivity,
                onValueChange = { sensitivity = it },
                valueRange = 0.5f..1.5f,
                enabled = enabled,
            )
        }
    } else {
        Text(
            stringResource(R.string.mac_control_motion_unavailable),
            modifier = Modifier.skeinLinkHeadingInset(),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

@Composable
private fun RemoteActionChip(
    icon: ImageVector,
    label: Int,
    enabled: Boolean,
    onClick: () -> Unit,
) {
    RemoteActionChip(icon, stringResource(label), enabled, onClick)
}

@Composable
private fun RemoteActionChip(
    icon: ImageVector,
    label: String,
    enabled: Boolean,
    onClick: () -> Unit,
) {
    RemoteControlButton(
        onClick = onClick,
        enabled = enabled,
        icon = icon,
        label = label,
    )
}

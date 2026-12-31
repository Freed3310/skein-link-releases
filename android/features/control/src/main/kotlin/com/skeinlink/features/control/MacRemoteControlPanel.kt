package com.skeinlink.features.control

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.waitForUpOrCancellation
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Language
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.RectangleShape
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.design.SkeinLinkEasing
import com.skeinlink.design.skeinLinkHeadingInset
import kotlinx.coroutines.withTimeoutOrNull

@OptIn(ExperimentalLayoutApi::class)
@Composable
@Suppress("LongMethod")
fun MacRemoteControlPanel(
    modifier: Modifier = Modifier,
    available: Boolean,
    accessGranted: Boolean?,
    accessError: String?,
    showTitle: Boolean = true,
    embedded: Boolean = false,
    onProbe: () -> Unit,
    onCommand: (MacRemoteCommand) -> Unit,
) {
    LaunchedEffect(available) { if (available) onProbe() }
    Surface(
        modifier = modifier,
        shape = if (embedded) RectangleShape else RoundedCornerShape(24.dp),
        color = remoteControlContainerColor(embedded),
        tonalElevation = if (embedded) 0.dp else 6.dp,
        shadowElevation = if (embedded) 0.dp else 12.dp,
    ) {
        var trackpadActive by remember { mutableStateOf(false) }
        var pointerMode by remember { mutableStateOf(false) }
        var motionMode by rememberSaveable { mutableStateOf(true) }
        val peerType = activePeerType()
        val platformControls = remember(peerType) { remotePlatformControls(peerType) }
        val controlsEnabled = available && accessGranted == true
        val motionSensor =
            rememberMotionPointerSensor(
                pointerMode && motionMode,
                controlsEnabled,
                { pointerMode = false },
                onCommand,
            )
        Column(
            modifier =
                Modifier
                    .fillMaxSize()
                    .verticalScroll(rememberScrollState(), enabled = !trackpadActive)
                    .padding(if (embedded) 0.dp else 18.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp),
        ) {
            MacControlHeading(showTitle)
            AccessStatus(accessError, available, onProbe)
            PointerInputArea(
                pointerMode && motionMode && motionSensor.available && controlsEnabled,
                onCommand,
                controlsEnabled,
                pointerMode,
                { trackpadActive = it },
                embedded,
                available && accessError == null && accessGranted == null,
            )
            PointerButtons(onCommand = onCommand, enabled = controlsEnabled)
            MacSystemControls(
                onCommand = onCommand,
                enabled = controlsEnabled,
                showUnlockAction = platformControls.showUnlockAction,
                pointerMode = pointerMode,
                onPointerModeChange = { pointerMode = it },
                motionMode = motionMode,
                motionAvailable = motionSensor.available,
                onMotionModeChange = { motionMode = it },
                onMotionSensitivityChange = { motionSensor.sensitivity = it.toDouble() },
            )
            KeyboardPanel(peerType, platformControls, onCommand, controlsEnabled)
            GesturePanel(platformControls, onCommand, controlsEnabled)
        }
    }
}

@Composable
private fun AccessStatus(
    accessError: String?,
    available: Boolean,
    onProbe: () -> Unit,
) {
    AnimatedVisibility(
        visible = available && accessError != null,
        enter = fadeIn(tween(180)) + expandVertically(tween(240, easing = SkeinLinkEasing)),
        exit = fadeOut(tween(160)) + shrinkVertically(tween(240, easing = SkeinLinkEasing)),
    ) {
        Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(
                text = accessErrorMessage(accessError),
                modifier = Modifier.skeinLinkHeadingInset(),
                color = MaterialTheme.colorScheme.error,
                style = MaterialTheme.typography.bodyMedium,
            )
            if (accessError == "accessibility_required" || accessError == "remote_control_disabled") {
                RemoteControlButton(
                    stringResource(R.string.mac_control_retry_access),
                    enabled = available,
                    onClick = onProbe,
                )
            }
        }
    }
    AnimatedVisibility(
        visible = !available,
        enter = fadeIn(tween(180)) + expandVertically(tween(240, easing = SkeinLinkEasing)),
        exit = fadeOut(tween(160)) + shrinkVertically(tween(240, easing = SkeinLinkEasing)),
    ) {
        Text(
            text = stringResource(R.string.mac_control_disconnected, activePeerLabel()),
            modifier = Modifier.skeinLinkHeadingInset(),
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            style = MaterialTheme.typography.bodyMedium,
        )
    }
}

@Composable
private fun accessErrorMessage(error: String?): String =
    when (error) {
        "accessibility_required" -> stringResource(R.string.mac_control_accessibility_required)
        "remote_control_disabled" -> stringResource(R.string.win_control_disabled, activePeerLabel())
        "universal_control_active" -> stringResource(R.string.win_control_uc_active, activePeerLabel())
        "mac_unlock_disabled" -> stringResource(R.string.mac_control_unlock_disabled)
        "mac_unlock_password_missing" -> stringResource(R.string.mac_control_unlock_password_missing)
        "system_event_failed" -> stringResource(R.string.mac_control_system_event_failed, activePeerLabel())
        "device_disconnected" -> stringResource(R.string.mac_control_disconnected, activePeerLabel())
        else -> error.orEmpty()
    }

@Composable
private fun PointerButtons(
    onCommand: (MacRemoteCommand) -> Unit,
    enabled: Boolean,
) {
    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        PointerButton(
            label = stringResource(R.string.mac_control_left_button),
            enabled = enabled,
            modifier = Modifier.weight(1f),
            onClick = { onCommand(MacRemoteCommand("mac_left_click")) },
            onHoldStart = { onCommand(MacRemoteCommand("mac_pointer_down")) },
            onHoldEnd = { onCommand(MacRemoteCommand("mac_pointer_up")) },
        )
        PointerButton(
            label = stringResource(R.string.mac_control_right_button),
            enabled = enabled,
            modifier = Modifier.weight(1f),
            onClick = { onCommand(MacRemoteCommand("mac_right_click")) },
            onHoldStart = { onCommand(MacRemoteCommand("mac_right_down")) },
            onHoldEnd = { onCommand(MacRemoteCommand("mac_right_up")) },
        )
    }
}

@Composable
private fun PointerButton(
    label: String,
    enabled: Boolean,
    modifier: Modifier = Modifier,
    onClick: () -> Unit,
    onHoldStart: () -> Unit,
    onHoldEnd: () -> Unit,
) {
    var held by remember { mutableStateOf(false) }
    var pressed by remember { mutableStateOf(false) }
    val click by rememberUpdatedState(onClick)
    val holdStart by rememberUpdatedState(onHoldStart)
    val holdEnd by rememberUpdatedState(onHoldEnd)

    RemoteControlButtonSurface(
        enabled = enabled,
        selected = held,
        pressed = pressed,
        modifier =
            modifier
                .height(56.dp)
                .pointerInput(enabled) {
                    pressed = false
                    try {
                        awaitPointerEventScope {
                            while (true) {
                                val event = awaitPointerEvent(PointerEventPass.Initial)
                                pressed = enabled && event.changes.any { it.pressed }
                            }
                        }
                    } finally {
                        pressed = false
                    }
                }.pointerInput(enabled) {
                    if (!enabled) return@pointerInput
                    awaitEachGesture {
                        val down = awaitFirstDown()
                        down.consume()
                        if (held) {
                            waitForUpOrCancellation()
                            held = false
                            holdEnd()
                            return@awaitEachGesture
                        }
                        val longPress = viewConfiguration.longPressTimeoutMillis
                        val releasedEarly = withTimeoutOrNull(longPress) { waitForUpOrCancellation() }
                        if (releasedEarly != null) {
                            click()
                            return@awaitEachGesture
                        }
                        held = true
                        holdStart()
                        waitForUpOrCancellation()
                    }
                },
    ) {
        Text(label, style = MaterialTheme.typography.titleSmall)
    }
}

@Composable
@OptIn(ExperimentalLayoutApi::class)
@Suppress("LongMethod")
private fun KeyboardPanel(
    peerType: DeviceType,
    platformControls: RemotePlatformControls,
    onCommand: (MacRemoteCommand) -> Unit,
    enabled: Boolean,
) {
    var input by remember { mutableStateOf("") }
    var modifiers by remember { mutableIntStateOf(0) }
    LaunchedEffect(peerType) { modifiers = 0 }
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(
            stringResource(R.string.mac_control_keyboard),
            modifier = Modifier.skeinLinkHeadingInset(),
            style = MaterialTheme.typography.titleMedium,
            color = MaterialTheme.colorScheme.onSurface,
        )
        OutlinedTextField(
            value = input,
            onValueChange = { updated ->
                var nextInput = updated
                when {
                    updated.startsWith(input) -> {
                        val appended = updated.removePrefix(input)
                        if (modifiers != 0 && appended.length == 1) {
                            onCommand(
                                MacRemoteCommand(
                                    "mac_key",
                                    modifierMask = modifiers,
                                    text = appended.lowercase(),
                                ),
                            )
                            nextInput = input
                        } else if (appended.isNotEmpty()) {
                            onCommand(MacRemoteCommand("mac_text", text = appended))
                        }
                    }
                    input.startsWith(updated) -> {
                        repeat(input.length - updated.length) {
                            onCommand(MacRemoteCommand("mac_key", text = "delete"))
                        }
                    }
                }
                input = nextInput
            },
            enabled = enabled,
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(14.dp),
            colors =
                OutlinedTextFieldDefaults.colors(
                    focusedContainerColor = MaterialTheme.colorScheme.surfaceContainer,
                    unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainer,
                    unfocusedBorderColor = MaterialTheme.colorScheme.outlineVariant,
                ),
            placeholder = { Text(stringResource(R.string.mac_control_keyboard_hint, activePeerLabel())) },
            singleLine = true,
            trailingIcon = {
                if (input.isNotEmpty()) {
                    RemoteControlButton(
                        stringResource(
                            R.string.mac_control_keyboard_clear,
                        ),
                        enabled = enabled,
                        onClick = {
                            input =
                                ""
                        },
                    )
                }
            },
        )
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            platformControls.modifiers.forEach { modifier ->
                ModifierChip(modifier.label, modifier.bit, modifiers, enabled) {
                    modifiers = modifiers xor modifier.bit
                }
            }
            RemoteControlButton(
                onClick = { onCommand(MacRemoteCommand("mac_globe")) },
                enabled = enabled,
                label = stringResource(R.string.mac_control_input_source),
                icon = Icons.Outlined.Language,
            )
            listOf("Esc" to "escape", "Tab" to "tab", "↵" to "enter", "⌫" to "delete").forEach { (label, key) ->
                RemoteControlButton(
                    onClick = { onCommand(MacRemoteCommand("mac_key", modifiers, text = key)) },
                    enabled = enabled,
                    label = label,
                )
            }
        }
        Text(
            stringResource(R.string.mac_control_shortcuts),
            modifier = Modifier.skeinLinkHeadingInset(),
            style = MaterialTheme.typography.labelLarge,
            color = MaterialTheme.colorScheme.onSurface,
        )
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            platformControls.shortcuts.forEach { shortcut ->
                RemoteControlButton(
                    onClick = {
                        onCommand(
                            MacRemoteCommand("mac_key", modifierMask = shortcut.modifierMask, text = shortcut.key),
                        )
                    },
                    enabled = enabled,
                    label = shortcut.label,
                )
            }
        }
    }
}

@Composable
private fun ModifierChip(
    label: String,
    bit: Int,
    modifiers: Int,
    enabled: Boolean,
    onClick: () -> Unit,
) {
    RemoteControlButton(label = label, enabled = enabled, selected = modifiers and bit != 0, onClick = onClick)
}

@Composable
@OptIn(ExperimentalLayoutApi::class)
private fun GesturePanel(
    platformControls: RemotePlatformControls,
    onCommand: (MacRemoteCommand) -> Unit,
    enabled: Boolean,
) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(
            stringResource(R.string.mac_control_gestures, activePeerLabel()),
            modifier = Modifier.skeinLinkHeadingInset(),
            style = MaterialTheme.typography.titleMedium,
            color = MaterialTheme.colorScheme.onSurface,
        )
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            platformControls.gestures.forEach { gesture ->
                RemoteControlButton(
                    onClick = { onCommand(MacRemoteCommand(gesture.action)) },
                    enabled = enabled,
                    label = stringResource(gesture.labelRes),
                )
            }
        }
    }
}

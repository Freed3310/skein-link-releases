package com.skeinlink.features.control

import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.composed
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.design.SkeinLinkEasing
import com.skeinlink.design.skeinLinkHeadingInset
import kotlin.math.abs
import kotlin.math.max

@Composable
internal fun PointerInputArea(
    motionActive: Boolean,
    onCommand: (MacRemoteCommand) -> Unit,
    enabled: Boolean,
    pointerMode: Boolean,
    onTouchActive: (Boolean) -> Unit,
    embedded: Boolean,
    checkingAccess: Boolean,
) {
    Crossfade(motionActive, animationSpec = tween(240, easing = SkeinLinkEasing)) { motion ->
        if (motion) {
            MotionPointerPanel(embedded)
        } else {
            Trackpad(onCommand, enabled, pointerMode, onTouchActive, embedded, checkingAccess)
        }
    }
}

@Composable
private fun Trackpad(
    onCommand: (MacRemoteCommand) -> Unit,
    enabled: Boolean,
    pointerMode: Boolean,
    onTouchActive: (Boolean) -> Unit,
    embedded: Boolean,
    checkingAccess: Boolean,
) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(
            stringResource(R.string.mac_control_trackpad),
            modifier = Modifier.skeinLinkHeadingInset(),
            style = MaterialTheme.typography.titleMedium,
            color = MaterialTheme.colorScheme.onSurface,
        )
        Box(
            modifier =
                Modifier
                    .fillMaxWidth()
                    .height(if (embedded) 190.dp else 220.dp)
                    .background(
                        if (embedded) {
                            MaterialTheme.colorScheme.surfaceContainer
                        } else {
                            MaterialTheme.colorScheme.surfaceContainerHigh
                        },
                        RoundedCornerShape(if (embedded) 23.dp else 24.dp),
                    ).then(
                        if (embedded) {
                            Modifier.border(
                                BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
                                RoundedCornerShape(23.dp),
                            )
                        } else {
                            Modifier
                        },
                    ).trackpadGestures(enabled, onCommand, onTouchActive),
            contentAlignment = Alignment.Center,
        ) {
            Text(
                when {
                    checkingAccess -> {
                        val checkingRes =
                            if (activePeerType() == DeviceType.WINDOWS) {
                                R.string.win_control_checking_access
                            } else {
                                R.string.mac_control_checking_access
                            }
                        stringResource(checkingRes, activePeerLabel())
                    }
                    pointerMode -> stringResource(R.string.mac_control_pointer_hint)
                    else -> stringResource(R.string.mac_control_trackpad_hint)
                },
                modifier = Modifier.padding(28.dp),
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                style = MaterialTheme.typography.bodyMedium,
            )
        }
    }
}

@Suppress("LongMethod", "CyclomaticComplexMethod")
private fun Modifier.trackpadGestures(
    enabled: Boolean,
    onCommand: (MacRemoteCommand) -> Unit,
    onTouchActive: (Boolean) -> Unit,
): Modifier =
    composed {
        val command by rememberUpdatedState(onCommand)
        val touchActive by rememberUpdatedState(onTouchActive)
        pointerInput(enabled) {
            if (!enabled) return@pointerInput
            awaitEachGesture {
                val first = awaitFirstDown(requireUnconsumed = false)
                first.consume()
                touchActive(true)
                var lastCentroid = first.position
                var maximumPointers = 1
                var remainderX = 0f
                var remainderY = 0f
                var scrollRemainderX = 0f
                var scrollRemainderY = 0f
                var totalThreeFinger = Offset.Zero
                do {
                    val event = awaitPointerEvent()
                    val pressed = event.changes.filter { it.pressed }
                    maximumPointers = max(maximumPointers, event.changes.count { it.pressed || it.previousPressed })
                    if (pressed.isNotEmpty()) {
                        val centroid =
                            pressed.fold(Offset.Zero) { result, change ->
                                result + change.position
                            } / pressed.size.toFloat()
                        val delta = centroid - lastCentroid
                        when (pressed.size) {
                            1 -> {
                                if (maximumPointers == 1) {
                                    remainderX += delta.x * 1.25f
                                    remainderY += delta.y * 1.25f
                                    val dx = remainderX.toInt()
                                    val dy = remainderY.toInt()
                                    if (dx != 0 || dy != 0) {
                                        remainderX -= dx
                                        remainderY -= dy
                                        command(MacRemoteCommand("mac_pointer_move", deltaX = dx, deltaY = dy))
                                    }
                                }
                            }
                            2 -> {
                                scrollRemainderX -= delta.x
                                scrollRemainderY -= delta.y
                                val dx = scrollRemainderX.toInt()
                                val dy = scrollRemainderY.toInt()
                                if (dx != 0 || dy != 0) {
                                    scrollRemainderX -= dx
                                    scrollRemainderY -= dy
                                    command(MacRemoteCommand("mac_scroll", deltaX = dx, deltaY = dy))
                                }
                            }
                            else -> {
                                totalThreeFinger += delta
                            }
                        }
                        lastCentroid = centroid
                    }
                    event.changes.forEach { it.consume() }
                } while (event.changes.any { it.pressed })
                touchActive(false)

                when {
                    maximumPointers >= 3 && totalThreeFinger.getDistance() > 55f -> {
                        val action =
                            if (abs(totalThreeFinger.x) > abs(totalThreeFinger.y)) {
                                if (totalThreeFinger.x > 0) "mac_space_left" else "mac_space_right"
                            } else if (totalThreeFinger.y < 0) {
                                "mac_mission_control"
                            } else {
                                "mac_app_expose"
                            }
                        command(MacRemoteCommand(action))
                    }
                }
            }
        }
    }

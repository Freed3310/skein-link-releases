package com.skeinlink.design

import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.size
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

val SkeinLinkGradientStart = Color(0xFF5EEAD4)
val SkeinLinkGradientEnd = Color(0xFF818CF8)

private const val LOW_BATTERY_THRESHOLD = 20
private val LowBatteryColor = Color(0xFFF59E0B)
private const val RING_SWEEP_START_DEGREES = -90f
private const val FULL_SWEEP_DEGREES = 360f
private const val CONNECTING_ARC_DEGREES = 90f
private const val DISCONNECTED_GAP_DEGREES = 40f

@Composable
fun StatusRing(
    connectionState: ConnectionRingState,
    batteryLevel: Int?,
    modifier: Modifier = Modifier,
    diameter: Dp = 96.dp,
    strokeWidth: Dp = 8.dp,
) {
    Crossfade(targetState = connectionState, label = "status-ring") { state ->
        when (state) {
            ConnectionRingState.CONNECTED -> ConnectedRing(batteryLevel, modifier, diameter, strokeWidth)
            ConnectionRingState.CONNECTING -> ConnectingRing(modifier, diameter, strokeWidth)
            ConnectionRingState.DISCONNECTED -> DisconnectedRing(modifier, diameter, strokeWidth)
        }
    }
}

@Composable
private fun ConnectedRing(
    batteryLevel: Int?,
    modifier: Modifier,
    diameter: Dp,
    strokeWidth: Dp,
) {
    val trackColor = MaterialTheme.colorScheme.surfaceContainerHighest
    val sweepFraction by
        animateFloatAsState(
            batteryLevel?.let { it.coerceIn(0, 100) / 100f } ?: 1f,
            animationSpec = tween(durationMillis = 600),
            label = "status-ring-battery",
        )
    val isLow = batteryLevel != null && batteryLevel < LOW_BATTERY_THRESHOLD
    val brush =
        if (isLow) {
            Brush.linearGradient(listOf(LowBatteryColor, LowBatteryColor))
        } else {
            Brush.sweepGradient(listOf(SkeinLinkGradientStart, SkeinLinkGradientEnd, SkeinLinkGradientStart))
        }
    Canvas(modifier = modifier.size(diameter)) {
        val stroke = Stroke(width = strokeWidth.toPx(), cap = StrokeCap.Round)
        val arcTopLeft = Offset(stroke.width / 2f, stroke.width / 2f)
        val arcSize = Size(size.width - stroke.width, size.height - stroke.width)
        drawArc(
            color = trackColor,
            startAngle = 0f,
            sweepAngle = FULL_SWEEP_DEGREES,
            useCenter = false,
            topLeft = arcTopLeft,
            size = arcSize,
            style = stroke,
        )
        drawArc(
            brush = brush,
            startAngle = RING_SWEEP_START_DEGREES,
            sweepAngle = FULL_SWEEP_DEGREES * sweepFraction,
            useCenter = false,
            topLeft = arcTopLeft,
            size = arcSize,
            style = stroke,
        )
    }
}

@Composable
private fun ConnectingRing(
    modifier: Modifier,
    diameter: Dp,
    strokeWidth: Dp,
) {
    val trackColor = MaterialTheme.colorScheme.surfaceContainerHighest
    val indeterminateColor = MaterialTheme.colorScheme.outline
    val transition = rememberInfiniteTransition(label = "status-ring-connecting")
    val rotation by
        transition.animateFloat(
            initialValue = 0f,
            targetValue = FULL_SWEEP_DEGREES,
            animationSpec =
                infiniteRepeatable(
                    animation = tween(durationMillis = 1_100, easing = LinearEasing),
                    repeatMode = RepeatMode.Restart,
                ),
            label = "status-ring-connecting-rotation",
        )
    Canvas(modifier = modifier.size(diameter)) {
        val stroke = Stroke(width = strokeWidth.toPx(), cap = StrokeCap.Round)
        val arcTopLeft = Offset(stroke.width / 2f, stroke.width / 2f)
        val arcSize = Size(size.width - stroke.width, size.height - stroke.width)
        drawArc(
            color = trackColor,
            startAngle = 0f,
            sweepAngle = FULL_SWEEP_DEGREES,
            useCenter = false,
            topLeft = arcTopLeft,
            size = arcSize,
            style = stroke,
        )
        drawArc(
            color = indeterminateColor,
            startAngle = rotation,
            sweepAngle = CONNECTING_ARC_DEGREES,
            useCenter = false,
            topLeft = arcTopLeft,
            size = arcSize,
            style = stroke,
        )
    }
}

@Composable
private fun DisconnectedRing(
    modifier: Modifier,
    diameter: Dp,
    strokeWidth: Dp,
) {
    val indeterminateColor = MaterialTheme.colorScheme.outline
    Canvas(modifier = modifier.size(diameter)) {
        val stroke = Stroke(width = strokeWidth.toPx(), cap = StrokeCap.Round)
        val arcTopLeft = Offset(stroke.width / 2f, stroke.width / 2f)
        val arcSize = Size(size.width - stroke.width, size.height - stroke.width)
        drawArc(
            color = indeterminateColor,
            startAngle = RING_SWEEP_START_DEGREES + DISCONNECTED_GAP_DEGREES / 2,
            sweepAngle = FULL_SWEEP_DEGREES - DISCONNECTED_GAP_DEGREES,
            useCenter = false,
            topLeft = arcTopLeft,
            size = arcSize,
            style = stroke,
        )
    }
}

enum class ConnectionRingState { CONNECTED, CONNECTING, DISCONNECTED }

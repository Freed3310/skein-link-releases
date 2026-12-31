package com.skeinlink.app

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsFocusedAsState
import androidx.compose.foundation.interaction.collectIsHoveredAsState
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.selection.toggleable
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp

@Composable
internal fun HomeSwitch(
    checked: Boolean,
    enabled: Boolean,
    label: String,
    onToggle: () -> Unit,
) {
    val p = homePalette()
    val interactions = remember { MutableInteractionSource() }
    val hovered by interactions.collectIsHoveredAsState()
    val focused by interactions.collectIsFocusedAsState()
    val track by animateColorAsState(
        if (checked) p.selection else p.ink.copy(alpha = 0.18f),
        tween(240, easing = HomeEasing),
        label = "home-switch-track",
    )
    val thumbOffset by animateFloatAsState(
        if (checked) 17f else 0f,
        tween(240, easing = HomeEasing),
        label = "home-switch-thumb",
    )
    val halo by animateFloatAsState(if (hovered || focused) 0.08f else 0f, tween(240), label = "home-switch-halo")
    Box(
        Modifier
            .size(48.dp)
            .alpha(if (enabled) 1f else 0.4f)
            .semantics { contentDescription = label }
            .toggleable(checked, interactions, indication = null, enabled = enabled, role = Role.Switch) { onToggle() },
        contentAlignment = Alignment.Center,
    ) {
        Canvas(Modifier.size(44.dp, 27.dp)) {
            drawRoundRect(
                p.selection.copy(alpha = halo),
                topLeft = Offset((-3).dp.toPx(), (-3).dp.toPx()),
                size =
                    size.copy(
                        width =
                            size.width + 6.dp.toPx(),
                        height = size.height + 6.dp.toPx(),
                    ),
                cornerRadius = CornerRadius(18.dp.toPx()),
            )
            drawRoundRect(track, cornerRadius = CornerRadius(15.dp.toPx()))
            if (!checked) {
                drawRoundRect(
                    p.stroke,
                    cornerRadius = CornerRadius(15.dp.toPx()),
                    style = Stroke(1.dp.toPx()),
                )
            }
            drawCircle(
                color = if (checked) androidx.compose.ui.graphics.Color.White else p.muted,
                radius = 10.5.dp.toPx(),
                center = Offset((13.5f + thumbOffset).dp.toPx(), size.height / 2),
            )
        }
    }
}

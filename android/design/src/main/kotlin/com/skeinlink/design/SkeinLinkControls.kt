package com.skeinlink.design

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsHoveredAsState
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp

val SkeinLinkEasing = CubicBezierEasing(0.2f, 0.8f, 0.2f, 1f)

@Composable
fun SkeinLinkButton(
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    secondary: Boolean = false,
    content: @Composable RowScope.() -> Unit,
) {
    val p = skeinLinkPalette()
    val fill = if (secondary) p.surface else p.actionFill
    val label = if (secondary) p.ink else p.actionLabel
    SkeinLinkControl(modifier.heightIn(min = 48.dp), fill, label, enabled, onClick) {
        Row(
            Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 14.dp),
            horizontalArrangement = Arrangement.Center,
            verticalAlignment = Alignment.CenterVertically,
            content = content,
        )
    }
}

@Composable
fun SkeinLinkIconButton(
    description: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    camera: Boolean = false,
    content: @Composable () -> Unit,
) {
    val p = skeinLinkPalette()
    SkeinLinkControl(
        modifier.size(48.dp),
        if (camera) Color.Black.copy(alpha = 0.52f) else p.surface,
        if (camera) Color.White else p.ink,
        true,
        onClick,
    ) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
            androidx.compose.foundation.layout.Box(
                Modifier.semanticsDescription(description),
            ) { content() }
        }
    }
}

@Composable
fun SkeinLinkTopBar(
    title: String,
    backDescription: String,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
) {
    Row(
        modifier.fillMaxWidth().heightIn(min = 56.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        SkeinLinkIconButton(backDescription, onBack) { Icon(SkeinLinkIcons.Back, null, Modifier.size(22.dp)) }
        Text(
            title,
            Modifier.weight(1f).skeinLinkHeadingInset(),
            style = MaterialTheme.typography.titleLarge,
            fontWeight = FontWeight.Bold,
        )
    }
}

@Composable
private fun SkeinLinkControl(
    modifier: Modifier,
    fill: Color,
    label: Color,
    enabled: Boolean,
    onClick: () -> Unit,
    content: @Composable () -> Unit,
) {
    val interactions = remember { MutableInteractionSource() }
    val pressed by interactions.collectIsPressedAsState()
    val hovered by interactions.collectIsHoveredAsState()
    val overlay by animateColorAsState(
        label.copy(
            alpha =
                if (pressed) {
                    0.09f
                } else if (hovered) {
                    0.055f
                } else {
                    0f
                },
        ),
        tween(240, easing = SkeinLinkEasing),
        label = "control-state-layer",
    )
    val shape = RoundedCornerShape(14.dp)
    Box(
        modifier
            .clip(shape)
            .alpha(if (enabled) 1f else 0.4f)
            .background(fill)
            .clickable(interactions, indication = null, enabled = enabled, role = Role.Button, onClick = onClick),
    ) {
        Box(Modifier.matchParentSize().background(overlay))
        CompositionLocalProvider(androidx.compose.material3.LocalContentColor provides label) { content() }
    }
}

private fun Modifier.semanticsDescription(description: String): Modifier =
    this.then(Modifier.semantics { contentDescription = description })

@Composable
fun SkeinLinkSegmentButton(
    text: String,
    selected: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    camera: Boolean = false,
) {
    val p = skeinLinkPalette()
    val ink = if (camera) Color.White else p.ink
    val fill by animateColorAsState(
        if (camera) {
            Color.Black.copy(alpha = if (selected) 0.65f else 0.4f)
        } else if (selected) {
            p.selection.copy(alpha = 0.14f)
        } else {
            p.surface
        },
        tween(240, easing = SkeinLinkEasing),
        label = "segment-selection",
    )
    SkeinLinkControl(
        modifier.heightIn(min = 48.dp).semantics { this.selected = selected },
        fill,
        ink,
        enabled,
        onClick,
    ) {
        Box(
            Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 14.dp),
            contentAlignment = Alignment.Center,
        ) {
            Text(
                text,
                style = MaterialTheme.typography.labelLarge,
                textAlign = androidx.compose.ui.text.style.TextAlign.Center,
            )
        }
    }
}

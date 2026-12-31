package com.skeinlink.features.control

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.hoverable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsFocusedAsState
import androidx.compose.foundation.interaction.collectIsHoveredAsState
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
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
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.disabled
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.skeinlink.design.SkeinLinkEasing
import com.skeinlink.design.skeinLinkPalette

@Composable
internal fun RemoteControlButton(
    label: String,
    enabled: Boolean = true,
    selected: Boolean? = null,
    icon: ImageVector? = null,
    onClick: () -> Unit,
) {
    RemoteControlButtonSurface(
        enabled = enabled,
        selected = selected,
        onClick = onClick,
    ) {
        Row(
            Modifier.padding(horizontal = 14.dp, vertical = 12.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.CenterHorizontally),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            if (icon != null) Icon(icon, null, Modifier.size(20.dp))
            Text(label, style = MaterialTheme.typography.labelLarge, textAlign = TextAlign.Center)
        }
    }
}

@Composable
internal fun RemoteControlButtonSurface(
    modifier: Modifier = Modifier,
    enabled: Boolean,
    selected: Boolean? = null,
    pressed: Boolean = false,
    onClick: (() -> Unit)? = null,
    content: @Composable () -> Unit,
) {
    val p = skeinLinkPalette()
    val interactions = remember { MutableInteractionSource() }
    val interactionPressed by interactions.collectIsPressedAsState()
    val hovered by interactions.collectIsHoveredAsState()
    val focused by interactions.collectIsFocusedAsState()
    val fill by animateColorAsState(
        if (selected == true) p.ink.copy(alpha = 0.14f) else p.surface,
        tween(240, easing = SkeinLinkEasing),
        label = "remote-button-selection",
    )
    val layer by animateColorAsState(
        p.ink.copy(
            alpha =
                if (pressed || interactionPressed) {
                    0.09f
                } else if (hovered) {
                    0.055f
                } else {
                    0f
                },
        ),
        tween(240, easing = SkeinLinkEasing),
        label = "remote-button-state",
    )
    val shape = RoundedCornerShape(14.dp)
    Box(
        modifier
            .heightIn(min = 48.dp)
            .clip(shape)
            .alpha(if (enabled) 1f else 0.4f)
            .background(fill)
            .border(if (focused) 2.dp else 1.dp, if (focused) p.selection else p.stroke, shape)
            .semantics {
                if (selected != null) this.selected = selected
                if (!enabled) disabled()
            }.then(
                if (onClick == null) {
                    Modifier.hoverable(interactions, enabled)
                } else {
                    Modifier.clickable(
                        interactions,
                        indication = null,
                        enabled = enabled,
                        role = Role.Button,
                        onClick = onClick,
                    )
                },
            ),
        contentAlignment = Alignment.Center,
    ) {
        Box(Modifier.matchParentSize().background(layer))
        CompositionLocalProvider(androidx.compose.material3.LocalContentColor provides p.ink, content = content)
    }
}

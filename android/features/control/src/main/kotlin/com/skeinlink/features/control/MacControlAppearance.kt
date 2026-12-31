package com.skeinlink.features.control

import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

@Composable
internal fun remoteControlContainerColor(embedded: Boolean): Color =
    if (embedded) Color.Transparent else MaterialTheme.colorScheme.surface.copy(alpha = 0.96f)

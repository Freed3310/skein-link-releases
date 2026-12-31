package com.skeinlink.app

import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.layout

internal val LocalHomeDropdownExpanded = staticCompositionLocalOf<(Boolean) -> Unit> { {} }

internal class HomeDropdownViewport {
    private var measuredHeight = 0
    private var retainedHeight by mutableStateOf<Int?>(null)
    val onExpanded: (Boolean) -> Unit = { expanded ->
        if (expanded && retainedHeight == null && measuredHeight > 0) retainedHeight = measuredHeight
    }
    val modifier =
        Modifier.layout { measurable, constraints ->
            val height = retainedHeight?.coerceIn(constraints.minHeight, constraints.maxHeight)
            val placeable =
                measurable.measure(
                    if (height == null) constraints else constraints.copy(minHeight = height, maxHeight = height),
                )
            measuredHeight = placeable.height
            layout(placeable.width, placeable.height) { placeable.placeRelative(0, 0) }
        }
}

@Composable
internal fun rememberHomeDropdownViewport(): HomeDropdownViewport = remember { HomeDropdownViewport() }

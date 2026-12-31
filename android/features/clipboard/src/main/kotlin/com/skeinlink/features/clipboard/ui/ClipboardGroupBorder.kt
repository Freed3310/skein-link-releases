package com.skeinlink.features.clipboard.ui

import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawWithCache
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.unit.dp

@Composable
internal fun Modifier.clipboardGroupBorder(last: Boolean): Modifier {
    val strokeColor = MaterialTheme.colorScheme.outlineVariant
    return drawWithCache {
        onDrawBehind {
            if (!last) drawLine(strokeColor, Offset(0f, size.height), Offset(size.width, size.height), 1.dp.toPx())
        }
    }
}

internal fun clipboardRowShape(
    first: Boolean,
    last: Boolean,
): RoundedCornerShape =
    RoundedCornerShape(
        topStart = if (first) 20.dp else 0.dp,
        topEnd = if (first) 20.dp else 0.dp,
        bottomStart = if (last) 20.dp else 0.dp,
        bottomEnd = if (last) 20.dp else 0.dp,
    )

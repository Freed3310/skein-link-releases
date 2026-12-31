package com.skeinlink.features.clipboard.ui

import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.unit.dp

internal fun clipboardRecordRanges(
    pinned: Int,
    recent: Int,
): List<IntRange> =
    buildList {
        var heading = 3
        if (pinned > 0) {
            add(heading + 1..heading + pinned)
            heading += pinned + 1
        }
        if (recent > 0) add(heading + 1..heading + recent)
    }

@Composable
internal fun Modifier.clipboardGroupSurfaces(
    state: LazyListState,
    groups: List<IntRange>,
): Modifier {
    val colors = MaterialTheme.colorScheme
    return drawWithContent {
        val radius = 20.dp.toPx()
        val visible = state.layoutInfo.visibleItemsInfo
        groups.forEach { range ->
            val records = visible.filter { it.index in range }
            if (records.isNotEmpty()) {
                val first = records.first()
                val last = records.last()
                val top = if (first.index == range.first) first.offset.toFloat() else -radius
                val bottom = if (last.index == range.last) (last.offset + last.size).toFloat() else size.height + radius
                val origin = Offset(0.5.dp.toPx(), top + 0.5.dp.toPx())
                val extent = Size(size.width - 1.dp.toPx(), (bottom - top - 1.dp.toPx()).coerceAtLeast(0f))
                drawRoundRect(colors.surfaceContainer, origin, extent, CornerRadius(radius))
                drawRoundRect(colors.outlineVariant, origin, extent, CornerRadius(radius), style = Stroke(1.dp.toPx()))
            }
        }
        drawContent()
    }
}

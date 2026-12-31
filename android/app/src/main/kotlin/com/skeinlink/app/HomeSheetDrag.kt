package com.skeinlink.app

import android.content.res.Configuration
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.snap
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.gestures.draggable
import androidx.compose.foundation.gestures.rememberDraggableState
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skeinlink.design.skeinLinkHeadingInset
import kotlin.math.roundToInt

internal class HomeSheetDrag(
    val sheet: Modifier,
    val header: Modifier,
)

@Composable
internal fun rememberHomeSheetDrag(
    enabled: Boolean,
    onClose: () -> Unit,
): HomeSheetDrag {
    var distance by remember { mutableFloatStateOf(0f) }
    var dragging by remember { mutableStateOf(false) }
    val threshold = with(LocalDensity.current) { 85.dp.toPx() }
    val flingThreshold = with(LocalDensity.current) { 700.dp.toPx() }
    val offset by animateFloatAsState(
        targetValue = distance,
        animationSpec = if (dragging) snap() else tween(240, easing = HomeEasing),
        label = "home-sheet-header-drag",
    )
    return HomeSheetDrag(
        sheet = Modifier.offset { IntOffset(0, offset.roundToInt()) },
        header =
            Modifier.draggable(
                state = rememberDraggableState { delta -> distance = (distance + delta).coerceAtLeast(0f) },
                orientation = Orientation.Vertical,
                enabled = enabled,
                onDragStarted = { dragging = true },
                onDragStopped = { velocity ->
                    dragging = false
                    if (distance >= threshold || (distance > 0 && velocity >= flingThreshold)) {
                        onClose()
                    } else {
                        distance = 0f
                    }
                },
            ),
    )
}

@Composable
internal fun HomeSheetHeader(
    title: String,
    modifier: Modifier,
    titleMaxLines: Int,
    onClose: () -> Unit,
) {
    val landscape = LocalConfiguration.current.orientation == Configuration.ORIENTATION_LANDSCAPE
    Column(modifier.fillMaxWidth()) {
        Box(
            Modifier.fillMaxWidth().padding(top = if (landscape) 4.dp else 12.dp),
            contentAlignment = Alignment.Center,
        ) {
            Box(
                Modifier.width(36.dp).height(4.dp).background(
                    MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.45f),
                    RoundedCornerShape(2.dp),
                ),
            )
        }
        Row(
            Modifier.fillMaxWidth().padding(
                start = 20.dp,
                end = 14.dp,
                top = if (landscape) 0.dp else 9.dp,
                bottom = if (landscape) 0.dp else 5.dp,
            ),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                title,
                modifier = Modifier.weight(1f).skeinLinkHeadingInset(),
                fontSize = 22.sp,
                lineHeight = 29.sp,
                maxLines = titleMaxLines,
                overflow = TextOverflow.Ellipsis,
                fontWeight = FontWeight.SemiBold,
            )
            HomeIconButton(
                HomeIcons.Close,
                stringResource(R.string.home_close_panel),
                onClose,
                modifier = Modifier.size(if (landscape) 32.dp else 48.dp),
            )
        }
    }
}

package com.skeinlink.features.clipboard.ui

import android.text.format.DateUtils
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.tween
import androidx.compose.animation.core.updateTransition
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Icon
import androidx.compose.material3.LocalTextStyle
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Constraints
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.constrainHeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skeinlink.features.clipboard.R
import com.skeinlink.features.clipboard.history.ClipboardHistoryContentType
import com.skeinlink.features.clipboard.history.ClipboardHistoryEntity
import kotlin.math.roundToInt

@Composable
internal fun ClipboardHistoryRow(
    entry: ClipboardHistoryEntity,
    sourceDeviceName: String,
    expanded: Boolean,
    first: Boolean,
    last: Boolean,
    onCopy: () -> Unit,
    onPin: () -> Unit,
    onExpand: () -> Unit,
    onExpansionRunning: (Boolean) -> Unit,
    thumbnails: ClipboardThumbnailLoader,
    modifier: Modifier = Modifier,
) {
    var canExpand by remember(entry.id, entry.text) { mutableStateOf(false) }
    var expandedHeightDp by remember(entry.id, entry.text) { mutableFloatStateOf(0f) }
    var expansionMeasured by remember(entry.id, entry.text) { mutableStateOf(false) }
    val duration = (300 + expandedHeightDp * 0.5f).roundToInt().coerceAtMost(1_000)
    val expansion = updateTransition(expanded && expansionMeasured, label = "clipboard-spoiler")
    val progress by expansion.animateFloat(
        transitionSpec = { tween(duration, easing = FastOutSlowInEasing) },
        label = "clipboard-spoiler-progress",
    ) { if (it) 1f else 0f }
    val running =
        (expanded && !expansionMeasured) || expansion.currentState != expansion.targetState || expansion.isRunning
    LaunchedEffect(running) { onExpansionRunning(running) }
    DisposableEffect(entry.id) {
        onDispose { onExpansionRunning(false) }
    }
    val shape = clipboardRowShape(first, last)
    Row(
        modifier
            .fillMaxWidth()
            .clip(shape)
            .clipboardGroupBorder(last)
            .clipboardClickable(onCopy, shape = shape)
            .heightIn(min = 70.dp)
            .padding(start = 15.dp, end = 9.dp, top = 5.dp, bottom = 5.dp),
        verticalAlignment = Alignment.Top,
        horizontalArrangement = Arrangement.spacedBy(5.dp),
    ) {
        if (entry.contentType == ClipboardHistoryContentType.IMAGE) ClipboardImagePreview(entry, thumbnails)
        Column(Modifier.weight(1f).padding(vertical = 10.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            ClipboardEntryText(
                entry,
                expanded || progress > 0f,
                progress,
                onExpandedHeight = {
                    expandedHeightDp = it
                    expansionMeasured = true
                },
                onOverflow = { canExpand = it },
            )
            ClipboardEntryMetadata(entry, sourceDeviceName)
        }
        if (entry.contentType != ClipboardHistoryContentType.IMAGE && (canExpand || expanded)) {
            ClipboardActionIcon(
                ClipboardIcons.Down,
                if (expanded) R.string.clipboard_history_collapse else R.string.clipboard_history_expand,
                rotationDegrees = progress * 180f,
                onClick = onExpand,
            )
        }
        ClipboardActionIcon(
            if (entry.isPinned) ClipboardIcons.PinFilled else ClipboardIcons.Pin,
            if (entry.isPinned) R.string.clipboard_history_unpin else R.string.clipboard_history_pin,
            selected = entry.isPinned,
            onClick = onPin,
        )
    }
}

@Composable
internal fun ClipboardActionIcon(
    icon: ImageVector,
    description: Int,
    selected: Boolean? = null,
    rotationDegrees: Float = 0f,
    topPadding: Dp = 6.dp,
    onClick: () -> Unit,
) {
    Box(
        Modifier
            .padding(top = topPadding)
            .size(48.dp)
            .then(if (selected != null) Modifier.semantics { this.selected = selected } else Modifier)
            .clipboardClickable(
                onClick,
                selected = selected == true,
                shape =
                    androidx.compose.foundation.shape
                        .RoundedCornerShape(24.dp),
            ),
        contentAlignment = Alignment.Center,
    ) {
        Icon(
            icon,
            stringResource(description),
            tint = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.size(20.dp).rotate(rotationDegrees),
        )
    }
}

@Composable
private fun ClipboardEntryText(
    entry: ClipboardHistoryEntity,
    showFullText: Boolean,
    progress: Float,
    onExpandedHeight: (Float) -> Unit,
    onOverflow: (Boolean) -> Unit,
) {
    if (entry.contentType == ClipboardHistoryContentType.IMAGE) {
        Text(
            stringResource(R.string.clipboard_history_image),
            fontSize = 13.sp,
            lineHeight = 19.sp,
            fontWeight = FontWeight.SemiBold,
        )
        return
    }
    val preview = remember(entry.text) { clipboardHistoryPreview(entry.text) }
    val style =
        LocalTextStyle.current.merge(TextStyle(fontSize = 13.sp, lineHeight = 19.sp, fontWeight = FontWeight.SemiBold))
    val measurer = rememberTextMeasurer(cacheSize = 2)
    Layout(
        modifier = Modifier.clipToBounds(),
        content = {
            Text(
                preview,
                style = style,
                maxLines = if (showFullText) Int.MAX_VALUE else 1,
                overflow = if (showFullText) TextOverflow.Clip else TextOverflow.Ellipsis,
                onTextLayout = { result -> if (!showFullText) onOverflow(result.hasVisualOverflow) },
            )
        },
    ) { children, constraints ->
        val text = children.single().measure(constraints.copy(minHeight = 0, maxHeight = Constraints.Infinity))
        val collapsedHeight =
            measurer
                .measure(
                    preview,
                    style = style,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    constraints = Constraints(maxWidth = constraints.maxWidth),
                ).size.height
        val extraHeight = (text.height - collapsedHeight).coerceAtLeast(0)
        if (showFullText) onExpandedHeight(extraHeight / density)
        val height = (collapsedHeight + extraHeight * progress).roundToInt()
        layout(text.width, constraints.constrainHeight(height)) { text.placeRelative(0, 0) }
    }
}

@Composable
private fun ClipboardEntryMetadata(
    entry: ClipboardHistoryEntity,
    sourceDeviceName: String,
) {
    val kind =
        remember(entry.text, entry.contentType) {
            ClipboardContentKind.classify(entry.text, entry.contentType == ClipboardHistoryContentType.IMAGE)
        }
    val type = stringResource(kind.label)
    val source = stringResource(R.string.clipboard_history_from_device, sourceDeviceName)
    Text(
        "$type · $source · ${formatClipboardTimestamp(entry.createdAt)}",
        fontSize = 10.sp,
        lineHeight = 15.sp,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        maxLines = 1,
        overflow = TextOverflow.Ellipsis,
    )
}

@Composable
private fun RowScope.ClipboardImagePreview(
    entry: ClipboardHistoryEntity,
    thumbnails: ClipboardThumbnailLoader,
) {
    val preview = entry.imagePreview
    var decoded by remember(entry.id, preview, thumbnails) {
        mutableStateOf(preview?.let { thumbnails.peek(entry.id, it) })
    }
    LaunchedEffect(entry.id, preview, thumbnails) {
        decoded = preview?.let { thumbnails.load(entry.id, it) }
    }
    val bitmap = remember(decoded) { decoded?.asImageBitmap() }
    Box(
        Modifier.align(Alignment.CenterVertically).padding(end = 6.dp).size(38.dp).clip(
            androidx.compose.foundation.shape
                .RoundedCornerShape(8.dp),
        ),
        contentAlignment = Alignment.Center,
    ) {
        if (bitmap != null) {
            Image(
                bitmap,
                stringResource(R.string.clipboard_history_image_preview),
                Modifier.fillMaxSize(),
                contentScale = ContentScale.Crop,
            )
        } else {
            Icon(ClipboardIcons.Image, stringResource(R.string.clipboard_history_image_preview), Modifier.size(22.dp))
        }
    }
}

private val leadingListMarker = Regex("^\\s*\\d+[.)]\\s+")

internal fun clipboardHistoryPreview(text: String): String = text.replaceFirst(leadingListMarker, "")

@Composable
private fun formatClipboardTimestamp(createdAt: Long): String {
    val now = System.currentTimeMillis()
    if (now - createdAt < DateUtils.MINUTE_IN_MILLIS) return stringResource(R.string.clipboard_history_recently)
    return DateUtils
        .getRelativeTimeSpanString(
            createdAt,
            now,
            DateUtils.MINUTE_IN_MILLIS,
            DateUtils.FORMAT_ABBREV_RELATIVE,
        ).toString()
}

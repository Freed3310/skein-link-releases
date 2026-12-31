package com.skeinlink.features.clipboard.ui

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsFocusedAsState
import androidx.compose.foundation.interaction.collectIsHoveredAsState
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skeinlink.design.SkeinLinkPageDescription
import com.skeinlink.design.SkeinLinkPageHeader
import com.skeinlink.design.skeinLinkHeadingInset
import com.skeinlink.features.clipboard.R

internal val ClipboardEasing = CubicBezierEasing(0.2f, 0.8f, 0.2f, 1f)

@Composable
internal fun Modifier.clipboardClickable(
    onClick: () -> Unit,
    enabled: Boolean = true,
    selected: Boolean = false,
    shape: RoundedCornerShape = RoundedCornerShape(12.dp),
): Modifier {
    val source = remember { MutableInteractionSource() }
    val hovered by source.collectIsHoveredAsState()
    val pressed by source.collectIsPressedAsState()
    val focused by source.collectIsFocusedAsState()
    val ink = MaterialTheme.colorScheme.onSurface
    val layer by animateColorAsState(
        ink.copy(
            alpha =
                if (enabled && pressed) {
                    0.09f
                } else if (enabled && hovered) {
                    0.05f
                } else {
                    0f
                },
        ),
        tween(240, easing = ClipboardEasing),
        label = "clipboard-state-layer",
    )
    return this
        .clip(shape)
        .background(if (selected) MaterialTheme.colorScheme.surfaceContainer else Color.Transparent)
        .background(layer)
        .then(if (focused) Modifier.border(2.dp, MaterialTheme.colorScheme.primary, shape) else Modifier)
        .clickable(source, indication = null, enabled = enabled, role = Role.Button, onClick = onClick)
}

@Composable
internal fun ClipboardPageHeader(
    enabled: Boolean,
    onClear: () -> Unit,
) {
    SkeinLinkPageHeader(stringResource(R.string.clipboard_page_title)) {
        Text(
            stringResource(R.string.clipboard_page_clear),
            modifier =
                Modifier
                    .heightIn(min = 48.dp)
                    .alpha(if (enabled) 1f else 0.4f)
                    .clipboardClickable(onClear, enabled)
                    .padding(horizontal = 10.dp, vertical = 15.dp),
            fontSize = 11.sp,
            lineHeight = 18.sp,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

@Composable
internal fun ClipboardPageDescription() {
    SkeinLinkPageDescription(stringResource(R.string.clipboard_page_detail))
}

@Composable
internal fun ClipboardHistorySearch(
    query: String,
    onQueryChange: (String) -> Unit,
) {
    OutlinedTextField(
        value = query,
        onValueChange = onQueryChange,
        modifier = Modifier.fillMaxWidth(),
        singleLine = true,
        shape = RoundedCornerShape(15.dp),
        textStyle = MaterialTheme.typography.bodyMedium.copy(fontSize = 13.sp, lineHeight = 20.sp),
        placeholder = { Text(stringResource(R.string.clipboard_page_search), fontSize = 13.sp) },
        leadingIcon = { Icon(ClipboardIcons.Search, null, modifier = Modifier.size(19.dp)) },
        trailingIcon = {
            if (query.isNotEmpty()) {
                ClipboardActionIcon(
                    ClipboardIcons.Close,
                    R.string.clipboard_history_clear_search,
                    topPadding = 0.dp,
                    onClick = { onQueryChange("") },
                )
            }
        },
        colors =
            OutlinedTextFieldDefaults.colors(
                focusedContainerColor = MaterialTheme.colorScheme.surfaceContainer,
                unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainer,
                unfocusedBorderColor = MaterialTheme.colorScheme.outlineVariant,
            ),
    )
}

@Composable
internal fun ClipboardGroupHeading(
    title: Int,
    count: Int,
) {
    Row(Modifier.fillMaxWidth().skeinLinkHeadingInset().padding(end = 2.dp, top = 18.dp, bottom = 8.dp)) {
        Text(
            stringResource(title),
            Modifier.weight(1f),
            fontSize = 10.sp,
            lineHeight = 15.sp,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        Text(count.toString(), fontSize = 10.sp, lineHeight = 15.sp, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@Composable
internal fun ClipboardEmptyState(
    nothingCopied: Boolean,
    onClearSearch: () -> Unit,
) {
    Column(
        Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 36.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        Icon(
            if (nothingCopied) ClipboardIcons.Clipboard else ClipboardIcons.Search,
            null,
            Modifier.size(34.dp),
            tint = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        Text(
            stringResource(if (nothingCopied) R.string.clipboard_page_empty else R.string.clipboard_history_no_matches),
            fontWeight = FontWeight.SemiBold,
            fontSize = 16.sp,
        )
        Text(
            stringResource(
                if (nothingCopied) {
                    R.string.clipboard_history_empty_detail
                } else {
                    R.string.clipboard_history_no_matches_detail
                },
            ),
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            textAlign = androidx.compose.ui.text.style.TextAlign.Center,
            fontSize = 12.sp,
            lineHeight = 20.sp,
        )
        if (!nothingCopied) {
            Text(
                stringResource(R.string.clipboard_history_clear_search),
                Modifier.clipboardClickable(onClearSearch).padding(horizontal = 16.dp, vertical = 15.dp),
                fontSize = 12.sp,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

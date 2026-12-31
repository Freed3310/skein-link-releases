package com.skeinlink.app

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.InlineTextContent
import androidx.compose.foundation.text.appendInlineContent
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.ArrowForward
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.Placeholder
import androidx.compose.ui.text.PlaceholderVerticalAlign
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

@Composable
internal fun HomeList(content: @Composable () -> Unit) {
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(20.dp),
        color = MaterialTheme.colorScheme.surfaceContainer,
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
    ) {
        Column { content() }
    }
}

@Composable
internal fun HomeActionRow(
    icon: ImageVector,
    title: Int,
    detail: Int,
    onClick: () -> Unit,
) = HomeActionRow(icon, title, stringResource(detail), onClick = onClick)

@Composable
internal fun HomeActionRow(
    icon: ImageVector,
    title: Int,
    detail: String,
    inlineDirectionArrows: Boolean = false,
    onClick: () -> Unit,
) = HomeActionRow(icon, stringResource(title), detail, inlineDirectionArrows, onClick)

@Composable
internal fun HomeActionRow(
    icon: ImageVector,
    title: String,
    detail: String,
    inlineDirectionArrows: Boolean = false,
    onClick: () -> Unit,
) {
    HomeSurface(Modifier.fillMaxWidth(), radius = 0, bordered = false, transparent = true, onClick = onClick) {
        Row(
            Modifier.fillMaxWidth().heightIn(min = 74.dp).padding(16.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(13.dp),
        ) {
            Icon(icon, null, modifier = Modifier.size(22.dp))
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(title, fontSize = 14.sp, lineHeight = 20.sp, fontWeight = FontWeight.SemiBold)
                if (inlineDirectionArrows) {
                    HomeDirectionNote(detail)
                } else {
                    HomeNote(inset = false, text = detail, fontSize = 12)
                }
            }
            HomeChevron()
        }
    }
}

@Composable
internal fun HomeSeparator() {
    HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
}

@Composable
internal fun HomeToggleRow(
    icon: ImageVector,
    title: String,
    detail: String,
    checked: Boolean,
    enabled: Boolean = true,
    onToggle: () -> Unit,
) {
    Row(
        Modifier.fillMaxWidth().heightIn(min = 74.dp).padding(16.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(13.dp),
    ) {
        Icon(icon, null, modifier = Modifier.size(22.dp))
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(title, fontSize = 14.sp, lineHeight = 20.sp, fontWeight = FontWeight.SemiBold)
            HomeNote(inset = false, text = detail, fontSize = 12)
        }
        HomeSwitch(checked, enabled, title, onToggle)
    }
}

@Composable
internal fun HomeInfoBox(text: String) {
    HomeSurface(Modifier.fillMaxWidth(), radius = 14) {
        HomeNote(inset = false, text = text, modifier = Modifier.padding(14.dp), fontSize = 12)
    }
}

@Composable
internal fun HomeDirectionNote(detail: String) {
    val text =
        buildAnnotatedString {
            detail.split('→').forEachIndexed { index, segment ->
                if (index > 0) appendInlineContent("direction", "→")
                append(segment)
            }
        }
    Text(
        text,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        fontSize = 12.sp,
        lineHeight = 18.sp,
        inlineContent =
            mapOf(
                "direction" to
                    InlineTextContent(
                        Placeholder(12.sp, 12.sp, PlaceholderVerticalAlign.TextCenter),
                    ) {
                        Icon(
                            Icons.AutoMirrored.Outlined.ArrowForward,
                            null,
                            Modifier.fillMaxSize(),
                            tint = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    },
            ),
    )
}

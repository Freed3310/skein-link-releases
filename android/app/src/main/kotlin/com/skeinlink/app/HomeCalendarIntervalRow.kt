package com.skeinlink.app

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.disabled
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.design.skeinLinkHeadingInset

@Composable
internal fun HomeCalendarIntervalRow(
    store: CalendarSyncSettingsStore,
    enabled: Boolean,
) {
    val minutes by store.intervalMinutes.collectAsStateWithLifecycle()
    var expanded by remember { mutableStateOf(false) }
    val onDropdownExpanded = LocalHomeDropdownExpanded.current
    Column {
        Text(
            stringResource(R.string.settings_calendar_interval),
            Modifier.skeinLinkHeadingInset().padding(bottom = 10.dp),
            fontSize = 13.sp,
            lineHeight = 20.sp,
        )
        HomeSurface(
            Modifier.fillMaxWidth().alpha(if (enabled) 1f else 0.4f).semantics { if (!enabled) disabled() },
            radius = 15,
            onClick =
                if (enabled) {
                    {
                        onDropdownExpanded(!expanded)
                        expanded = !expanded
                    }
                } else {
                    null
                },
        ) {
            Row(
                Modifier.fillMaxWidth().heightIn(min = 48.dp).padding(horizontal = 14.dp, vertical = 12.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    stringResource(R.string.settings_calendar_interval_minutes, minutes),
                    modifier = Modifier.weight(1f),
                    fontSize = 13.sp,
                    lineHeight = 20.sp,
                )
                Icon(HomeIcons.Down, null, modifier = Modifier.size(17.dp))
            }
        }
        AnimatedVisibility(
            visible = expanded && enabled,
            enter = fadeIn(tween(240)) + expandVertically(tween(240, easing = HomeEasing)),
            exit = fadeOut(tween(200)) + shrinkVertically(tween(240, easing = HomeEasing)),
        ) {
            Column(Modifier.padding(top = 10.dp)) {
                HomeCalendarIntervalOptions(minutes) { option ->
                    store.setIntervalMinutes(option)
                    expanded = false
                }
            }
        }
    }
}

@Composable
private fun HomeCalendarIntervalOptions(
    minutes: Int,
    onSelect: (Int) -> Unit,
) {
    HomeList {
        CalendarSyncSettingsStore.ALLOWED_INTERVAL_MINUTES.forEachIndexed { index, option ->
            if (index > 0) HomeSeparator()
            HomeSurface(
                Modifier.fillMaxWidth(),
                radius = 0,
                bordered = false,
                transparent = true,
                onClick = {
                    onSelect(option)
                },
            ) {
                Row(
                    Modifier.fillMaxWidth().heightIn(min = 48.dp).padding(horizontal = 14.dp, vertical = 12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        stringResource(R.string.settings_calendar_interval_minutes, option),
                        modifier = Modifier.weight(1f),
                        fontSize = 13.sp,
                        lineHeight = 20.sp,
                    )
                    if (minutes == option) {
                        Icon(
                            HomeIcons.Check,
                            null,
                            tint = MaterialTheme.colorScheme.primary,
                            modifier = Modifier.size(17.dp),
                        )
                    }
                }
            }
        }
    }
}

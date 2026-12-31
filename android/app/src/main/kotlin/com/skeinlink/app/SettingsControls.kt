package com.skeinlink.app

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.layout.Arrangement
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
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

@Composable
internal fun SettingsToggleRow(
    title: String,
    checked: Boolean,
    onCheckedChange: (Boolean) -> Unit,
    hint: String? = null,
    enabled: Boolean = true,
    leading: (@Composable () -> Unit)? = null,
) {
    HomeSurface(
        Modifier.fillMaxWidth(),
        radius = 0,
        bordered = false,
        transparent = true,
        onClick = if (enabled) ({ onCheckedChange(!checked) }) else null,
    ) {
        Row(
            Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            leading?.invoke()
            SettingsRowCopy(title, hint, Modifier.weight(1f))
            HomeSwitch(checked, enabled, title) { onCheckedChange(!checked) }
        }
    }
}

@Composable
internal fun SettingsActionRow(
    title: String,
    hint: String? = null,
    onClick: () -> Unit,
) {
    HomeSurface(Modifier.fillMaxWidth(), radius = 0, bordered = false, transparent = true, onClick = onClick) {
        Row(
            Modifier.fillMaxWidth().heightIn(min = 64.dp).padding(horizontal = 14.dp, vertical = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            SettingsRowCopy(title, hint, Modifier.weight(1f))
            Icon(
                HomeIcons.Chevron,
                null,
                tint = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.size(18.dp),
            )
        }
    }
}

@Composable
internal fun SettingsRowCopy(
    title: String,
    hint: String?,
    modifier: Modifier = Modifier,
) {
    Column(modifier, verticalArrangement = Arrangement.spacedBy(3.dp)) {
        Text(title, fontSize = 14.sp, lineHeight = 20.sp, fontWeight = FontWeight.Medium)
        if (hint !=
            null
        ) {
            Text(hint, fontSize = 12.sp, lineHeight = 18.sp, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

@Composable
internal fun SettingsTextAction(
    title: String,
    onClick: () -> Unit,
    color: Color = MaterialTheme.colorScheme.onSurface,
) {
    HomeSurface(Modifier.fillMaxWidth(), radius = 0, bordered = false, transparent = true, onClick = onClick) {
        Text(
            title,
            color = color,
            fontSize = 13.sp,
            lineHeight = 20.sp,
            modifier = Modifier.heightIn(min = 48.dp).padding(horizontal = 14.dp, vertical = 14.dp),
        )
    }
}

@Composable
internal fun <T> SettingsChoiceRow(
    title: String,
    value: T,
    choices: List<Pair<T, String>>,
    onSelect: (T) -> Unit,
) {
    var expanded by rememberSaveable { mutableStateOf(false) }
    val onDropdownExpanded = LocalHomeDropdownExpanded.current
    Column(Modifier.fillMaxWidth().padding(14.dp)) {
        SettingsChoiceHeading(title)
        HomeSurface(
            Modifier.fillMaxWidth(),
            radius = 11,
            onClick = {
                onDropdownExpanded(!expanded)
                expanded = !expanded
            },
        ) {
            Row(
                Modifier.fillMaxWidth().heightIn(min = 48.dp).padding(horizontal = 12.dp, vertical = 10.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(choices.firstOrNull { it.first == value }?.second.orEmpty(), Modifier.weight(1f), fontSize = 13.sp)
                Icon(HomeIcons.Down, null, modifier = Modifier.size(17.dp))
            }
        }
        AnimatedVisibility(
            expanded,
            enter = fadeIn(tween(180)) + expandVertically(tween(240, easing = HomeEasing)),
            exit = fadeOut(tween(120)) + shrinkVertically(tween(240, easing = HomeEasing)),
        ) {
            Column(Modifier.padding(top = 9.dp)) {
                HomeList {
                    choices.forEachIndexed { index, (option, label) ->
                        if (index > 0) HomeSeparator()
                        HomeSurface(
                            Modifier.fillMaxWidth().semantics { selected = option == value },
                            radius = 0,
                            bordered = false,
                            selected = option == value,
                            transparent = true,
                            onClick = {
                                onSelect(option)
                                expanded = false
                            },
                        ) {
                            Row(
                                Modifier.fillMaxWidth().heightIn(min = 48.dp).padding(12.dp),
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Text(label, Modifier.weight(1f), fontSize = 13.sp, lineHeight = 20.sp)
                                if (option == value) Icon(HomeIcons.Check, null, modifier = Modifier.size(17.dp))
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun SettingsChoiceHeading(title: String) {
    Text(
        title,
        Modifier.padding(bottom = 9.dp),
        fontSize = 13.sp,
        lineHeight = 20.sp,
        fontWeight = FontWeight.Medium,
    )
}

package com.skeinlink.app

import android.Manifest
import android.content.pm.PackageManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.DoDisturb
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.repeatOnLifecycle
import com.skeinlink.design.skeinLinkHeadingInset
import kotlinx.coroutines.delay

@Composable
internal fun CalendarSyncSettingsSection() {
    SettingsSection(stringResource(R.string.settings_calendar_section)) {
        SyncSettingsRows()
    }
}

@Composable
private fun SyncSettingsRows(
    home: Boolean = false,
    homePrefix: @Composable () -> Unit = {},
) {
    val context = LocalContext.current
    val store = remember { CalendarSyncSettingsStore.getInstance(context) }
    val reminderStore = remember { ReminderSyncSettingsStore.getInstance(context) }
    val enabled by store.enabled.collectAsStateWithLifecycle()
    val remindersEnabled by reminderStore.enabled.collectAsStateWithLifecycle()
    val permissions = arrayOf(Manifest.permission.READ_CALENDAR, Manifest.permission.WRITE_CALENDAR)
    var permissionEpoch by remember { mutableIntStateOf(0) }
    val permissionsGranted =
        remember(permissionEpoch) {
            permissions.all { ContextCompat.checkSelfPermission(context, it) == PackageManager.PERMISSION_GRANTED }
        }
    val launcher =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
            permissionEpoch += 1
        }

    val onToggle: (Boolean) -> Unit = { checked ->
        store.setEnabled(checked)
        if (checked && !permissionsGranted) launcher.launch(permissions)
    }
    Column(
        modifier =
            Modifier.fillMaxWidth().padding(
                horizontal = 0.dp,
                vertical = 0.dp,
            ),
    ) {
        if (home) {
            HomeList {
                homePrefix()
                HomeSeparator()
                HomeToggleRow(
                    HomeIcons.Calendar,
                    stringResource(R.string.home_calendar_title),
                    stringResource(R.string.home_calendar_detail),
                    checked = enabled,
                    onToggle = { onToggle(!enabled) },
                )
            }
        } else {
            ToggleRow(title = R.string.settings_calendar_sync, checked = enabled, onCheckedChange = onToggle)
        }
        if (enabled && !permissionsGranted) {
            CalendarPermissionHint { launcher.launch(permissions) }
        }
        if (home || enabled || remindersEnabled) {
            CalendarIntervalPresentation(store, home, enabled)
        }
        if (home) {
            Column(Modifier.padding(top = 12.dp)) { HomeList { CalendarSetupGuide() } }
        } else {
            HomeSeparator()
            CalendarSetupGuide()
        }
    }
}

@Composable
private fun ToggleRow(
    title: Int,
    checked: Boolean,
    onCheckedChange: (Boolean) -> Unit,
) {
    SettingsToggleRow(stringResource(title), checked, onCheckedChange)
}

@Composable
private fun SyncIntervalRow(store: CalendarSyncSettingsStore) {
    val minutes by store.intervalMinutes.collectAsStateWithLifecycle()
    SettingsChoiceRow(
        stringResource(R.string.settings_calendar_interval),
        minutes,
        CalendarSyncSettingsStore.ALLOWED_INTERVAL_MINUTES.map {
            it to
                stringResource(R.string.settings_calendar_interval_minutes, it)
        },
        store::setIntervalMinutes,
    )
}

@Composable
internal fun CalendarHomeSyncRows(prefix: @Composable () -> Unit) {
    if (supportsCalendarSync()) {
        SyncSettingsRows(home = true, homePrefix = prefix)
    } else {
        HomeList(prefix)
    }
}

@Composable
private fun CalendarIntervalPresentation(
    store: CalendarSyncSettingsStore,
    home: Boolean,
    enabled: Boolean,
) {
    Column {
        if (home) {
            androidx.compose.foundation.layout
                .Spacer(Modifier.size(12.dp))
        } else {
            HomeSeparator()
        }
        if (home) {
            HomeCalendarIntervalRow(store, enabled)
        } else {
            SyncIntervalRow(store)
        }
        if (home) {
            NextSyncCountdownRow(Modifier.skeinLinkHeadingInset())
        } else {
            Column(Modifier.padding(start = 14.dp, end = 14.dp, bottom = 14.dp)) {
                NextSyncCountdownRow()
            }
        }
    }
}

@Composable
private fun NextSyncCountdownRow(modifier: Modifier = Modifier) {
    val nextSyncAt by CalendarSyncSchedule.nextSyncAt.collectAsStateWithLifecycle()
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    val lifecycleOwner = LocalLifecycleOwner.current
    LaunchedEffect(lifecycleOwner, nextSyncAt) {
        lifecycleOwner.lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            while (true) {
                now = System.currentTimeMillis()
                delay(1_000)
            }
        }
    }
    val remaining = ((nextSyncAt - now).coerceAtLeast(0L) / 1000).toInt()
    Row(
        modifier = modifier.fillMaxWidth().padding(top = 12.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            stringResource(R.string.settings_calendar_next_sync),
            style = MaterialTheme.typography.bodyMedium,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.weight(1f),
        )
        if (nextSyncAt == 0L) {
            Icon(
                Icons.Outlined.DoDisturb,
                contentDescription = stringResource(R.string.settings_calendar_next_sync_idle),
                tint = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.size(18.dp),
            )
        } else {
            Text(
                stringResource(R.string.settings_calendar_next_sync_in, remaining / 60, remaining % 60),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                maxLines = 1,
            )
        }
    }
}

@Composable
private fun CalendarPermissionHint(onGrant: () -> Unit) {
    SettingsTextAction(
        stringResource(R.string.settings_personal_permission_needed) + " · " +
            stringResource(R.string.settings_personal_grant),
        onGrant,
        color = MaterialTheme.colorScheme.error,
    )
}

@Composable
private fun CalendarSetupGuide() {
    var expanded by rememberSaveable { mutableStateOf(false) }
    val angle by animateFloatAsState(
        if (expanded) 180f else 0f,
        animationSpec = tween(200, easing = HomeEasing),
        label = "Calendar guide",
    )
    val state = stringResource(if (expanded) R.string.calendar_guide_open else R.string.calendar_guide_closed)
    HomeSurface(
        Modifier.fillMaxWidth().semantics { stateDescription = state },
        radius = 0,
        bordered = false,
        transparent = true,
        onClick = { expanded = !expanded },
    ) {
        Row(
            Modifier.fillMaxWidth().heightIn(min = 52.dp).padding(16.dp),
            horizontalArrangement = Arrangement.spacedBy(13.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Icon(HomeIcons.Info, null, Modifier.size(22.dp))
            Text(
                stringResource(R.string.calendar_guide_title),
                modifier = Modifier.weight(1f),
                fontSize = 14.sp,
                lineHeight = 20.sp,
                fontWeight = FontWeight.SemiBold,
            )
            Icon(HomeIcons.Down, null, Modifier.size(18.dp).rotate(angle))
        }
    }
    AnimatedVisibility(visible = expanded) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
            CalendarGuideStep(HomeIcons.Calendar, R.string.calendar_guide_sync)
            CalendarGuideStep(HomeIcons.Settings, R.string.calendar_guide_settings)
            CalendarGuideStep(HomeIcons.Check, R.string.calendar_guide_account)
            CalendarGuideStep(HomeIcons.Info, R.string.calendar_guide_missing)
        }
    }
}

@Composable
private fun CalendarGuideStep(
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    text: Int,
) {
    Row(horizontalArrangement = Arrangement.spacedBy(13.dp)) {
        Icon(icon, null, Modifier.size(22.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
        HomeNote(stringResource(text), fontSize = 13, inset = false)
    }
}

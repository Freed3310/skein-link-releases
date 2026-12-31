package com.skeinlink.app

import android.Manifest
import android.annotation.SuppressLint
import android.content.Intent
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.skeinlink.design.SkeinLinkColors

@Composable
internal fun BatteryRestrictionWarning() {
    val context = LocalContext.current
    HomeSurface(
        Modifier.fillMaxWidth(),
        radius = 16,
        bordered = false,
        fill = SkeinLinkColors.WarningBackground,
        onClick = {
            context.startActivity(
                Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
            )
        },
    ) {
        Row(
            Modifier.fillMaxWidth().padding(14.dp),
            horizontalArrangement = Arrangement.spacedBy(12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Icon(HomeIcons.Info, null, tint = SkeinLinkColors.WarningForeground, modifier = Modifier.size(20.dp))
            SettingsRowCopy(
                stringResource(R.string.settings_battery_warning_title),
                stringResource(R.string.home_battery_settings),
                Modifier.weight(1f),
            )
            Icon(HomeIcons.Chevron, null, tint = SkeinLinkColors.WarningForeground, modifier = Modifier.size(18.dp))
        }
    }
}

@Composable
@SuppressLint("InlinedApi")
internal fun PermissionsSection() {
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val state = rememberPermissionSectionState(context)
    val nearbyPermissionLauncher =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
            state.nearbyDevices = hasNearbyDevicesPermission(context)
        }
    val calendarPermissionLauncher =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
            state.calendarAccess = hasCalendarPermission(context)
        }
    val mediaPermissionLauncher =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
            state.mediaAccess = hasMediaPermission(context)
        }
    val microphonePermissionLauncher =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {
            state.microphoneAccess = hasPermission(context, Manifest.permission.RECORD_AUDIO)
        }

    DisposableEffect(lifecycleOwner) {
        val observer =
            LifecycleEventObserver { _, event ->
                if (event == Lifecycle.Event.ON_RESUME) {
                    state.refresh(context)
                }
            }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    SettingsSection(stringResource(R.string.settings_permissions_section)) {
        PermissionRows(
            systemPermissionItems(
                state = state,
                context = context,
                launchNearby = { nearbyPermissionLauncher.launch(nearbyDevicesPermissions()) },
                launchMedia = { mediaPermissionLauncher.launch(mediaPermissions()) },
                launchCalendar = { calendarPermissionLauncher.launch(calendarPermissions()) },
                launchMicrophone = { microphonePermissionLauncher.launch(Manifest.permission.RECORD_AUDIO) },
            ),
        )
        HomeSeparator()
        PersonalPermissionRows(state.personal) { openApplicationSettings(context) }
    }
}

internal data class PermissionItem(
    val label: Int,
    val granted: Boolean,
    val onClick: () -> Unit,
)

@Composable
private fun PermissionRows(items: List<PermissionItem>) {
    items.forEachIndexed { index, item ->
        if (index > 0) HomeSeparator()
        val accessibility = item.label == R.string.settings_permission_accessibility
        PermissionRow(
            label = peerAwareString(item.label),
            granted = item.granted,
            onClick = item.onClick,
            hint = if (accessibility && !item.granted) stringResource(R.string.accessibility_restricted_hint) else null,
        )
    }
}

@Composable
private fun PermissionRow(
    label: String,
    granted: Boolean,
    onClick: () -> Unit,
    hint: String? = null,
) {
    HomeSurface(Modifier.fillMaxWidth(), radius = 0, bordered = false, transparent = true, onClick = onClick) {
        Row(
            Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 14.dp),
            horizontalArrangement = Arrangement.spacedBy(12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Icon(
                if (granted) HomeIcons.Check else HomeIcons.Info,
                null,
                tint = if (granted) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.error,
                modifier = Modifier.size(20.dp),
            )
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(label, style = MaterialTheme.typography.bodyLarge)
                if (hint != null) HomeDirectionNote(hint)
            }
            HomeChevron()
        }
    }
}

@Composable
private fun PersonalPermissionRows(
    personal: PersonalPermissionState,
    onOpenSettings: () -> Unit,
) {
    PermissionRow(stringResource(R.string.settings_permission_contacts), personal.contacts, onClick = onOpenSettings)
    HomeSeparator()
    PermissionRow(stringResource(R.string.settings_permission_messages), personal.messages, onClick = onOpenSettings)
    HomeSeparator()
    PermissionRow(stringResource(R.string.settings_permission_calls), personal.calls, onClick = onOpenSettings)
}

@Stable
internal class PersonalPermissionState(
    contacts: Boolean,
    messages: Boolean,
    calls: Boolean,
) {
    var contacts by mutableStateOf(contacts)
    var messages by mutableStateOf(messages)
    var calls by mutableStateOf(calls)
}

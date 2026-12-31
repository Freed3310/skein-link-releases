package com.skeinlink.app

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle

@Composable
internal fun MediaImportSettingsSection() {
    val context = LocalContext.current
    val store = remember { MediaImportSettingsStore.getInstance(context) }
    val settings by store.settings.collectAsStateWithLifecycle()
    var permissionRevision by remember { mutableIntStateOf(0) }
    val requestAccess =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
            permissionRevision++
        }
    val hasAccess = remember(permissionRevision, settings) { hasFullMediaImportAccess(context) }
    val importPermissions =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            mediaPermissions()
        } else {
            arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE)
        }

    SettingsSection(stringResource(R.string.settings_media_import_section)) {
        SettingsToggleRow(
            stringResource(R.string.settings_media_import_title, activePeerLabel()),
            settings.enabled,
            hint = stringResource(R.string.settings_media_import_hint, activePeerLabel()),
            onCheckedChange = { enabled ->
                store.setEnabled(enabled)
                if (enabled && !hasAccess) requestAccess.launch(importPermissions)
            },
        )
        if (settings.enabled) {
            if (!hasAccess) {
                SettingsTextAction(
                    stringResource(R.string.settings_media_import_permission),
                    onClick = { requestAccess.launch(importPermissions) },
                    color = MaterialTheme.colorScheme.error,
                )
            }
            HomeSeparator()
            MediaImportModeRows(settings.mode, store::setMode)
        }
    }
}

@Composable
private fun MediaImportModeRows(
    selected: MediaImportMode,
    onSelect: (MediaImportMode) -> Unit,
) {
    SettingsChoiceRow(
        stringResource(R.string.settings_media_import_label),
        selected,
        MediaImportMode.entries.map { mode ->
            mode to
                stringResource(
                    if (mode ==
                        MediaImportMode.ALL
                    ) {
                        R.string.settings_media_import_all
                    } else {
                        R.string.settings_media_import_new
                    },
                )
        },
        onSelect,
    )
}

private fun hasFullMediaImportAccess(context: Context): Boolean {
    val permissions =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            listOf(Manifest.permission.READ_MEDIA_IMAGES, Manifest.permission.READ_MEDIA_VIDEO)
        } else {
            listOf(Manifest.permission.READ_EXTERNAL_STORAGE)
        }
    return permissions.all { ContextCompat.checkSelfPermission(context, it) == PackageManager.PERMISSION_GRANTED }
}

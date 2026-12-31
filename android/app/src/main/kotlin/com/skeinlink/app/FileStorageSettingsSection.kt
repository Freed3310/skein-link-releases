package com.skeinlink.app

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.features.files.FileStorageSettingsStore
import com.skeinlink.features.files.SyncFolderManager
import com.skeinlink.features.files.SyncFolderSettingsStore
import com.skeinlink.features.files.effectiveStoragePath

@Composable
internal fun FileStorageSection() {
    val context = LocalContext.current
    val store = remember { FileStorageSettingsStore.getInstance(context) }
    val settings by store.settings.collectAsStateWithLifecycle()
    val syncStore = remember { SyncFolderSettingsStore.getInstance(context) }
    val syncSettings by syncStore.settings.collectAsStateWithLifecycle()
    val syncManager = remember { SyncFolderManager.getInstance(context) }
    val syncStatus by syncManager.status.collectAsStateWithLifecycle()
    val folderPicker =
        rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { uri ->
            uri?.let(store::selectDirectory)
        }
    val syncFolderPicker =
        rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { uri ->
            uri?.let {
                syncManager.selectDirectory(it)
            }
        }
    val displayPath =
        effectiveStoragePath(
            settings = settings,
            defaultDirectoryName = stringResource(R.string.settings_files_default_directory),
            subfolderName = "Skein Link",
        )

    SettingsSection(stringResource(R.string.settings_files_section)) {
        FileDestinationRow(displayPath) {
            folderPicker.launch(settings.treeUri?.let(android.net.Uri::parse))
        }
        HomeSeparator()
        CreateTransferFolderRow(settings.createSkeinLinkFolder) {
            store.setCreateSkeinLinkFolder(!settings.createSkeinLinkFolder)
        }
        if (settings.treeUri != null) {
            HomeSeparator()
            UseDefaultTransferFolderRow(store::useDefaultDirectory)
        }
        HomeSeparator()
        SyncFolderRow(
            path = syncSettings.displayPath,
            status =
                when {
                    syncStatus.error != null -> stringResource(R.string.settings_sync_folder_error)
                    syncStatus.syncing -> stringResource(R.string.settings_sync_folder_syncing)
                    syncStatus.pendingChanges > 0 ->
                        stringResource(R.string.settings_sync_folder_pending, syncStatus.pendingChanges)
                    syncStatus.lastSyncedAt != null -> stringResource(R.string.settings_sync_folder_ready)
                    syncSettings.enabled -> stringResource(R.string.settings_sync_folder_waiting)
                    else -> stringResource(R.string.settings_sync_folder_disabled)
                },
            onChoose = { syncFolderPicker.launch(syncSettings.treeUri?.let(android.net.Uri::parse)) },
            onDisable = {
                syncManager.disable()
            },
        )
    }
}

@Composable
private fun SyncFolderRow(
    path: String?,
    status: String,
    onChoose: () -> Unit,
    onDisable: () -> Unit,
) {
    Column {
        SettingsActionRow(
            stringResource(R.string.settings_sync_folder_title),
            path ?: stringResource(R.string.settings_sync_folder_description, activePeerLabel()),
            onChoose,
        )
        Text(
            status,
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.padding(start = 14.dp, end = 14.dp, bottom = 10.dp),
        )
        if (path !=
            null
        ) {
            SettingsTextAction(
                stringResource(R.string.settings_sync_folder_disable),
                onDisable,
                MaterialTheme.colorScheme.error,
            )
        }
    }
}

@Composable
private fun FileDestinationRow(
    displayPath: String,
    onClick: () -> Unit,
) {
    SettingsActionRow(stringResource(R.string.settings_files_destination), displayPath, onClick)
}

@Composable
private fun CreateTransferFolderRow(
    checked: Boolean,
    onClick: () -> Unit,
) {
    SettingsToggleRow(
        stringResource(R.string.settings_files_create_folder),
        checked,
        hint = stringResource(R.string.settings_files_create_folder_hint),
        onCheckedChange = { onClick() },
    )
}

@Composable
private fun UseDefaultTransferFolderRow(onClick: () -> Unit) {
    SettingsTextAction(stringResource(R.string.settings_files_use_default), onClick)
}

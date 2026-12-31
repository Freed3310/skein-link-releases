package com.skeinlink.app

import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.features.mirror.MirrorScreenshotStorage

@Composable
internal fun MirrorScreenshotSettingsSection() {
    val context = LocalContext.current
    val store = remember { MirrorScreenshotStorage.getInstance(context) }
    val settings by store.settings.collectAsStateWithLifecycle()
    val folderPicker =
        rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { uri ->
            uri?.let(store::selectDirectory)
        }
    val path = settings.displayPath ?: stringResource(R.string.settings_mirror_screenshots_default_path)

    SettingsSection(stringResource(R.string.settings_mirror_screenshots_section)) {
        SettingsActionRow(stringResource(R.string.settings_mirror_screenshots_destination), path) {
            folderPicker.launch(settings.treeUri?.let(Uri::parse))
        }
        if (settings.treeUri != null) {
            HomeSeparator()
            SettingsTextAction(stringResource(R.string.settings_files_use_default), store::useDefaultDirectory)
        }
    }
}

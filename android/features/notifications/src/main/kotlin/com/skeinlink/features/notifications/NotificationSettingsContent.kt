package com.skeinlink.features.notifications

import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@Composable
fun NotificationSettingsContent(content: @Composable (NotificationSettingsPresentation) -> Unit) {
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val scope = rememberCoroutineScope()
    val store = remember { NotificationMirrorSettingsStore.getInstance(context) }
    val repository = remember { InstalledAppsRepository(context) }
    val settings by store.settings.collectAsStateWithLifecycle(initialValue = NotificationMirrorSettings())
    var accessGranted by remember { mutableStateOf(isNotificationAccessGranted(context)) }
    var apps by remember { mutableStateOf<List<InstalledApp>>(emptyList()) }

    LaunchedEffect(repository) {
        apps = withContext(Dispatchers.IO) { repository.load() }
    }
    DisposableEffect(lifecycleOwner) {
        val observer =
            LifecycleEventObserver { _, event ->
                if (event == Lifecycle.Event.ON_RESUME) {
                    accessGranted = isNotificationAccessGranted(context)
                }
            }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    val ui =
        NotificationSettingsPresentation(
            accessGranted,
            settings.enabled,
            apps,
            settings.disabledPackages,
            onOpenSettings = { openNotificationAccessSettings(context) },
            onMirroringChanged = { enabled -> scope.launch { store.setEnabled(enabled) } },
            onAllAppsChanged = { allowed ->
                val packages = apps.mapTo(mutableSetOf()) { it.packageName }
                scope.launch { store.setPackagesAllowed(packages, allowed) }
            },
            onPackageAllowed = { packageName, allowed ->
                scope.launch { store.setPackageAllowed(packageName, allowed) }
            },
        )
    content(ui)
}

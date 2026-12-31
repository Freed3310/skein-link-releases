package com.skeinlink.features.clipboard

import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect

@Composable
fun ClipboardSyncEffect(
    coordinator: ClipboardCoordinator,
    onLocalChange: (LocalClipboardChange) -> Unit,
) {
    DisposableEffect(coordinator) {
        val unregister = coordinator.observeLocalChanges(onLocalChange)
        onDispose { unregister() }
    }
}

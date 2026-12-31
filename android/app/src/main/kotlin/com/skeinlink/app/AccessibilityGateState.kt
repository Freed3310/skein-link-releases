package com.skeinlink.app

import android.content.Context
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.skeinlink.features.control.AccessibilityAccessScreen
import com.skeinlink.features.control.AccessibilityAlertBanner
import com.skeinlink.features.control.isAccessibilityServiceEnabled
import com.skeinlink.features.control.openAccessibilitySettings

internal class AccessibilityGateState(
    context: Context,
) {
    var enabled by mutableStateOf(isAccessibilityServiceEnabled(context))
        private set
    var promptVisible by mutableStateOf(
        shouldShowAccessibilityPrompt(enabled, AccessibilityPromptStore.hasShown(context)),
    )
        private set

    init {
        if (enabled || promptVisible) AccessibilityPromptStore.markShown(context)
    }

    fun refresh(context: Context) {
        enabled = isAccessibilityServiceEnabled(context)
        if (enabled) promptVisible = false
    }

    fun dismiss() {
        promptVisible = false
    }
}

internal fun shouldShowAccessibilityPrompt(
    enabled: Boolean,
    hasShown: Boolean,
): Boolean = !enabled && !hasShown

@Composable
private fun rememberAccessibilityGateState(context: Context): AccessibilityGateState {
    val state = remember { AccessibilityGateState(context) }
    val lifecycleOwner = LocalLifecycleOwner.current
    DisposableEffect(lifecycleOwner) {
        val observer =
            LifecycleEventObserver { _, event ->
                if (event == Lifecycle.Event.ON_RESUME) state.refresh(context)
            }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }
    return state
}

@Composable
internal fun rememberHomeAccessibilityGate(context: Context): AccessibilityGateState =
    rememberAccessibilityGateState(context)

@Composable
internal fun AccessibilityPromptScreen(gate: AccessibilityGateState) {
    val context = LocalContext.current
    AccessibilityAccessScreen(
        onOpenSettings = { openAccessibilitySettings(context) },
        onDismiss = gate::dismiss,
    )
}

@Composable
internal fun AccessibilityAlertIfMissing(
    gate: AccessibilityGateState,
    modifier: Modifier = Modifier,
) {
    val context = LocalContext.current
    if (!gate.enabled) {
        AccessibilityAlertBanner(onClick = { openAccessibilitySettings(context) }, modifier = modifier)
    }
}

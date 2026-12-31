package com.skeinlink.app

import android.content.Context
import android.util.Log
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.core.pairing.PairingPayload
import com.skeinlink.core.pairing.PairingRegistry
import com.skeinlink.core.pairing.SavedMac
import com.skeinlink.core.pairing.desktopShortLabel
import com.skeinlink.core.pairing.resolvedDesktopType
import com.skeinlink.design.SkeinLinkScreen
import com.skeinlink.features.pairing.AdditionalMacEnrollment
import com.skeinlink.features.pairing.PairedDeviceDataStore
import com.skeinlink.features.pairing.PairingScreen
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.flow.catch
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import java.io.IOException

@Composable
internal fun ChooseSavedMacScreen() {
    val context = LocalContext.current
    LaunchedEffect(context) { ConnectionService.start(context, "") }
    HomeDesignTheme {
        SkeinLinkScreen {
            Column(
                Modifier
                    .fillMaxSize()
                    .safeDrawingPadding()
                    .verticalScroll(rememberScrollState())
                    .padding(20.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
            ) {
                Text(
                    stringResource(R.string.home_connected_macs),
                    style = MaterialTheme.typography.titleLarge,
                )
                HomeConnectedMacsPanel(stringResource(R.string.home_connected_mac_waiting))
            }
        }
    }
}

@Composable
internal fun HomeConnectedMacsPanel(activeStatus: String) {
    val context = LocalContext.current.applicationContext
    val scope = rememberCoroutineScope()
    val store = remember(context) { PairedDeviceDataStore(context) }
    val panel = remember(context, scope) { MacListActions(context, scope) }
    val registryFlow =
        remember(store) {
            store.registry.map { Result.success(it) }.catch { error ->
                if (error !is IOException && error !is IllegalArgumentException) throw error
                emit(Result.failure(error))
            }
        }
    val snapshot by registryFlow.collectAsStateWithLifecycle(initialValue = null)
    val registry = snapshot?.getOrNull()

    val canForget = registry?.let(::shouldShowConnectedMacForgetAction) == true
    LaunchedEffect(canForget) {
        if (!canForget) panel.forgetPrompt = null
    }

    MacListContent(snapshot == null, registry, activeStatus, panel)
    if (panel.scanning && registry != null) {
        AdditionalPairingDialog(store, onDismiss = { panel.scanning = false }) { offer, alreadySaved ->
            panel.scanning = false
            panel.select(
                MacSwitchConfirmation(
                    macId = offer.macDeviceId,
                    name = offer.macName,
                    previousName = registry.activeMac?.device?.name,
                    revision = registry.selectionRevision,
                    candidate = offer.takeUnless { alreadySaved },
                ),
            )
        }
    }
    panel.confirmation?.let { request ->
        MacSwitchDialog(
            request,
            panel.busy,
            onCancel = panel::cancelSwitch,
            onConfirm = { panel.select(request, request.operations) },
        )
    }
    val forgetting = panel.forgetPrompt
    if (forgetting != null && registry != null && canForget) {
        val replacement =
            registry.macs.firstOrNull {
                forgetting.device.id == registry.activeMacId && it.device.id != forgetting.device.id
            }
        ForgetMacDialog(
            forgetting.device.name,
            replacement?.device?.name,
            onDismiss = { panel.forgetPrompt = null },
            onConfirm = {
                panel.forgetPrompt = null
                panel.forget(forgetting.device.id, registry.selectionRevision)
            },
        )
    }
}

private class MacListActions(
    private val context: Context,
    private val scope: CoroutineScope,
) {
    var scanning by mutableStateOf(false)
    var busy by mutableStateOf(false)
        private set
    var failed by mutableStateOf(false)
        private set
    var confirmation by mutableStateOf<MacSwitchConfirmation?>(null)
        private set
    var forgetPrompt by mutableStateOf<SavedMac?>(null)

    fun select(
        request: MacSwitchConfirmation,
        acknowledged: Set<MacSwitchOperation> = emptySet(),
    ) = change(onFailure = { cancelSwitch(request.candidate) }) {
        val running =
            ConnectionService.selectMac(
                request.macId,
                request.candidate,
                request.revision,
                acknowledged,
            )
        confirmation = if (running.isEmpty()) null else request.copy(operations = running)
    }

    fun forget(
        id: String,
        revision: Long,
    ) = change {
        ConnectionService.forgetMac(id, revision)
    }

    fun cancelSwitch() = cancelSwitch(confirmation?.candidate)

    private fun cancelSwitch(candidate: PairingPayload?) {
        confirmation = null
        if (candidate == null) return
        scope.launch {
            try {
                AdditionalMacEnrollment(context).abort(candidate)
            } catch (e: IOException) {
                Log.w("ConnectedMacs", "Failed to abort prepared Mac", e)
            } catch (_: TimeoutCancellationException) {
                Log.w("ConnectedMacs", "Timed out aborting prepared Mac")
            }
        }
    }

    private fun change(
        onFailure: () -> Unit = {},
        action: suspend () -> Unit,
    ) {
        if (busy) return
        failed = false
        busy = true
        scope.launch {
            try {
                action()
            } catch (e: IOException) {
                Log.w("ConnectedMacs", "Could not change Mac selection", e)
                onFailure()
                failed = true
            } catch (e: IllegalStateException) {
                Log.w("ConnectedMacs", "Selection changed", e)
                onFailure()
                failed = true
            } finally {
                busy = false
            }
        }
    }
}

@Composable
private fun MacListContent(
    loading: Boolean,
    registry: PairingRegistry?,
    activeStatus: String,
    panel: MacListActions,
) {
    Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
        if (registry?.let { it.activeMac == null && it.macs.isNotEmpty() } == true) {
            HomeInfoBox(stringResource(R.string.home_connected_macs_select_replacement))
        }
        when {
            loading -> CircularProgressIndicator(Modifier.padding(16.dp).size(24.dp))
            registry == null -> HomeInfoBox(stringResource(R.string.home_connected_macs_load_error))
            registry.macs.isEmpty() ->
                HomeList {
                    HomeConnectedMacRow(
                        name = stringResource(R.string.home_connected_macs_empty),
                        detail = stringResource(R.string.home_connected_macs_empty_detail),
                        active = false,
                    )
                }
            else -> SavedMacRows(registry, activeStatus, panel)
        }
        if (registry?.activeMac != null) {
            HomePrimaryButton(
                stringResource(R.string.home_connected_macs_add),
                onClick = { panel.scanning = true },
                enabled = !panel.busy,
            )
        }
        if (panel.failed) HomeInfoBox(stringResource(R.string.home_connected_macs_switch_error))
    }
}

@Composable
private fun SavedMacRows(
    registry: PairingRegistry,
    activeStatus: String,
    panel: MacListActions,
) {
    val showForget = shouldShowConnectedMacForgetAction(registry)
    HomeList {
        registry.macs.forEachIndexed { index, mac ->
            key(mac.device.id) {
                val active = mac.device.id == registry.activeMacId
                if (index > 0) HomeSeparator()
                HomeConnectedMacRow(
                    name = mac.device.name,
                    detail =
                        "${mac.device.resolvedDesktopType().desktopShortLabel()} · " +
                            if (active) {
                                stringResource(R.string.home_connected_mac_active, activeStatus)
                            } else {
                                stringResource(R.string.home_connected_mac_saved)
                            },
                    active = active,
                    onClick =
                        if (active || panel.busy) {
                            null
                        } else {
                            {
                                panel.select(
                                    MacSwitchConfirmation(
                                        mac.device.id,
                                        mac.device.name,
                                        registry.activeMac?.device?.name,
                                        registry.selectionRevision,
                                    ),
                                )
                            }
                        },
                    onForget = if (showForget) ({ panel.forgetPrompt = mac }) else null,
                    forgetEnabled = !panel.busy,
                )
            }
        }
    }
}

internal fun shouldShowConnectedMacForgetAction(registry: PairingRegistry): Boolean =
    registry.macs.size > 1 || (registry.macs.size == 1 && registry.activeMac == null)

@Composable
private fun AdditionalPairingDialog(
    store: PairedDeviceDataStore,
    onDismiss: () -> Unit,
    onPrepared: (PairingPayload, Boolean) -> Unit,
) {
    val context = LocalContext.current
    val mediaImport by remember(context) { MediaImportSettingsStore.getInstance(context).settings }
        .collectAsStateWithLifecycle()
    val settingsCopyInfo =
        stringResource(
            when {
                !mediaImport.enabled -> R.string.home_connected_macs_copy_settings
                mediaImport.mode == MediaImportMode.ALL -> R.string.home_connected_macs_copy_import_all
                else -> R.string.home_connected_macs_copy_import_new
            },
        )
    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false),
    ) {
        PairingScreen(
            store = store,
            onBack = onDismiss,
            onPaired = {},
            additionalInfo = settingsCopyInfo,
            onPrepared = onPrepared,
        )
    }
}

@Composable
private fun ForgetMacDialog(
    name: String,
    replacementName: String?,
    onDismiss: () -> Unit,
    onConfirm: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = MaterialTheme.colorScheme.surface,
        title = { Text(stringResource(R.string.home_connected_macs_forget_title, name)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.home_connected_macs_forget_detail))
                if (replacementName != null) {
                    Text(stringResource(R.string.home_connected_macs_auto_replacement, replacementName))
                }
            }
        },
        confirmButton = {
            UnlinkMacButton(onClick = onConfirm)
        },
        dismissButton = {
            TextButton(onClick = onDismiss) { Text(stringResource(android.R.string.cancel)) }
        },
    )
}

@Composable
private fun HomeConnectedMacRow(
    name: String,
    detail: String,
    active: Boolean,
    onClick: (() -> Unit)? = null,
    onForget: (() -> Unit)? = null,
    forgetEnabled: Boolean = true,
) {
    HomeSurface(
        Modifier.fillMaxWidth(),
        radius = 0,
        selected = active,
        bordered = false,
        transparent = true,
        onClick = onClick,
    ) {
        Row(
            Modifier.fillMaxWidth().heightIn(min = 74.dp).padding(16.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(13.dp),
        ) {
            Icon(HomeIcons.Laptop, null, Modifier.size(22.dp))
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(name, fontSize = 14.sp, lineHeight = 20.sp, fontWeight = FontWeight.SemiBold)
                Text(
                    detail,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    fontSize = 12.sp,
                    lineHeight = 17.sp,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            if (active || onForget != null) {
                Icon(
                    HomeIcons.Check,
                    null,
                    Modifier.size(18.dp).alpha(if (active) 1f else 0f),
                    tint = MaterialTheme.colorScheme.primary,
                )
            }
            if (onForget != null) {
                UnlinkMacButton(onClick = onForget, enabled = forgetEnabled)
            }
        }
    }
}

private data class MacSwitchConfirmation(
    val macId: String,
    val name: String,
    val previousName: String?,
    val revision: Long,
    val candidate: PairingPayload? = null,
    val operations: Set<MacSwitchOperation> = emptySet(),
)

@Composable
private fun MacSwitchDialog(
    request: MacSwitchConfirmation,
    busy: Boolean,
    onCancel: () -> Unit,
    onConfirm: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = { if (!busy) onCancel() },
        containerColor = MaterialTheme.colorScheme.surface,
        title = { Text(stringResource(R.string.home_connected_macs_switch_title, request.name)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.home_connected_macs_switch_detail, request.previousName.orEmpty()))
                request.operations.map(MacSwitchOperation::kind).distinct().forEach {
                    val label =
                        when (it) {
                            MacSwitchOperation.Kind.FILES -> R.string.home_connected_macs_operation_files
                            MacSwitchOperation.Kind.SCREEN -> R.string.home_connected_macs_operation_screen
                            MacSwitchOperation.Kind.MEDIA -> R.string.home_connected_macs_operation_media
                            MacSwitchOperation.Kind.SCAN -> R.string.home_connected_macs_operation_scan
                        }
                    HomeNote(stringResource(label), inset = false)
                }
            }
        },
        confirmButton = {
            HomePrimaryButton(
                stringResource(R.string.home_connected_macs_switch_confirm),
                onClick = onConfirm,
                enabled = !busy,
            )
        },
        dismissButton = {
            TextButton(onClick = onCancel, enabled = !busy) {
                Text(stringResource(android.R.string.cancel))
            }
        },
    )
}

@Composable
private fun UnlinkMacButton(
    onClick: () -> Unit,
    enabled: Boolean = true,
) {
    TextButton(
        onClick = onClick,
        enabled = enabled,
        colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error),
    ) {
        Text(stringResource(R.string.home_connected_macs_forget))
    }
}

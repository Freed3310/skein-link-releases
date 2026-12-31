package com.skeinlink.app

import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInWindow
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.core.protocol.TransportPriority
import com.skeinlink.core.transport.ActiveTransportHolder

@Composable
internal fun TransportPrioritySection() {
    val context = LocalContext.current
    val storedOrder by TransportPriorityStore.order.collectAsStateWithLifecycle()
    val cloudFallbackEnabled by TransportPriorityStore.cloudFallbackEnabled.collectAsStateWithLifecycle()
    val hotspotStatus by HotspotStateHolder.status.collectAsStateWithLifecycle()
    val activeTransport by ActiveTransportHolder.current.collectAsStateWithLifecycle()
    val startHotspot = rememberHotspotStarter()

    var dragOrder by remember { mutableStateOf<List<String>?>(null) }
    var dragging by remember { mutableStateOf<String?>(null) }

    var orderAtDragStart by remember { mutableStateOf<List<String>?>(null) }

    val rowBounds = remember { mutableMapOf<String, ClosedFloatingPointRange<Float>>() }
    val displayedOrder = dragOrder ?: TransportPriority.visibleOrder(storedOrder)

    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        SettingsSection(stringResource(R.string.settings_transport_section)) {
            displayedOrder.forEachIndexed { index, id ->
                if (index > 0) HomeSeparator()
                key(id) {
                    TransportRow(
                        id = id,
                        position = index + 1,
                        isDragging = dragging == id,
                        onBounds = { top, bottom -> rowBounds[id] = top..bottom },
                        onDragStart = {
                            val visibleOrder = TransportPriority.visibleOrder(storedOrder)
                            dragging = id
                            orderAtDragStart = visibleOrder
                            dragOrder = visibleOrder
                        },
                        onDragTo = { pointerY ->
                            val current = dragOrder ?: return@TransportRow
                            dragOrder = reorderedBy(current, id, pointerY, rowBounds)
                        },
                        onDragEnd = {
                            val updated = dragOrder
                            dragging = null
                            dragOrder = null
                            if (updated != null && updated != orderAtDragStart) {
                                TransportPriorityStore.setOrder(context, updated)
                            }
                            orderAtDragStart = null
                        },
                    )
                }
            }
            HomeSeparator()
            CloudFallbackRow(cloudFallbackEnabled) { enabled ->
                TransportPriorityStore.setCloudFallbackEnabled(context, enabled)
                ConnectionService.restart(context)
            }
        }
        AnimatedHotspotHint(
            visible = shouldShowHotspotHint(activeTransport?.kind, hotspotStatus, isDismissed = false),
            onTurnOn = startHotspot,
            onDismiss = null,
        )
    }
}

@Composable
private fun CloudFallbackRow(
    enabled: Boolean,
    onEnabledChange: (Boolean) -> Unit,
) {
    Column {
        SettingsToggleRow(stringResource(R.string.settings_cloud_fallback), enabled, onEnabledChange)
        Text(
            text = stringResource(R.string.settings_mobile_data_charges),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp),
        )
        if (enabled) {
            HomeSeparator()
            RelayAddressRow()
        }
    }
}

internal fun reorderedBy(
    order: List<String>,
    id: String,
    pointerY: Float,
    bounds: Map<String, ClosedFloatingPointRange<Float>>,
): List<String> {
    val targetId = bounds.entries.firstOrNull { pointerY in it.value }?.key
    val from = order.indexOf(id)
    val to = targetId?.let(order::indexOf) ?: -1
    return if (targetId == id || from < 0 || to < 0) {
        order
    } else {
        order.toMutableList().apply { add(to, removeAt(from)) }
    }
}

@Composable
private fun TransportRow(
    id: String,
    position: Int,
    isDragging: Boolean,
    onBounds: (Float, Float) -> Unit,
    onDragStart: () -> Unit,
    onDragTo: (Float) -> Unit,
    onDragEnd: () -> Unit,
) {
    val highlight =
        if (isDragging) {
            MaterialTheme.colorScheme.onSurface.copy(alpha = 0.08f)
        } else {
            androidx.compose.ui.graphics.Color.Transparent
        }
    Row(
        modifier =
            Modifier
                .fillMaxWidth()
                .onGloballyPositioned { coordinates ->
                    val top = coordinates.positionInWindow().y
                    onBounds(top, top + coordinates.size.height)
                }.clip(RoundedCornerShape(14.dp))
                .background(highlight)
                .padding(horizontal = 12.dp, vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        DragHandle(onDragStart = onDragStart, onDragTo = onDragTo, onDragEnd = onDragEnd)
        PositionBadge(position)
        Column(modifier = Modifier.weight(1f)) {
            Text(stringResource(transportTitleRes(id)), style = MaterialTheme.typography.bodyLarge)
            Text(
                peerAwareString(transportHintRes(id)),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

@Composable
private fun DragHandle(
    onDragStart: () -> Unit,
    onDragTo: (Float) -> Unit,
    onDragEnd: () -> Unit,
) {
    var handleTop by remember { mutableStateOf(0f) }
    val currentOnDragStart by rememberUpdatedState(onDragStart)
    val currentOnDragTo by rememberUpdatedState(onDragTo)
    val currentOnDragEnd by rememberUpdatedState(onDragEnd)

    var pointerY by remember { mutableStateOf(0f) }
    Icon(
        painter = painterResource(R.drawable.ic_drag_handle),
        contentDescription = stringResource(R.string.settings_transport_reorder),
        tint = MaterialTheme.colorScheme.onSurfaceVariant,
        modifier =
            Modifier
                .padding(horizontal = 6.dp, vertical = 8.dp)
                .size(24.dp)
                .onGloballyPositioned { handleTop = it.positionInWindow().y }
                .pointerInput(Unit) {
                    detectDragGestures(
                        onDragStart = { offset ->
                            pointerY = handleTop + offset.y
                            currentOnDragStart()
                        },
                        onDragEnd = { currentOnDragEnd() },
                        onDragCancel = { currentOnDragEnd() },
                    ) { change, dragAmount ->
                        change.consume()
                        pointerY += dragAmount.y
                        currentOnDragTo(pointerY)
                    }
                },
    )
}

@Composable
private fun PositionBadge(position: Int) {
    Box(
        modifier =
            Modifier
                .padding(start = 10.dp, end = 12.dp)
                .size(22.dp)
                .clip(RoundedCornerShape(7.dp))
                .background(MaterialTheme.colorScheme.onSurface.copy(alpha = 0.10f)),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = "$position",
            style = MaterialTheme.typography.labelSmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

private fun transportTitleRes(id: String): Int =
    when (id) {
        TransportPriority.LAN -> R.string.settings_transport_internet
        TransportPriority.USB -> R.string.settings_transport_usb
        else -> R.string.settings_transport_ble_only
    }

private fun transportHintRes(id: String): Int =
    when (id) {
        TransportPriority.LAN -> R.string.settings_transport_internet_hint
        TransportPriority.USB -> R.string.settings_transport_usb_hint
        else -> R.string.settings_transport_ble_hint
    }

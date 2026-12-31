package com.skeinlink.app

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.core.transport.TransportKind

@Composable
internal fun AnimatedHotspotHint(
    visible: Boolean,
    onTurnOn: () -> Unit,
    onDismiss: (() -> Unit)?,
    modifier: Modifier = Modifier,
) {
    AnimatedVisibility(
        visible = visible,
        enter =
            fadeIn(tween(240, easing = FastOutSlowInEasing)) +
                expandVertically(
                    animationSpec = tween(240, easing = FastOutSlowInEasing),
                    expandFrom = Alignment.Top,
                ),
        exit =
            fadeOut(tween(200, easing = FastOutSlowInEasing)) +
                shrinkVertically(
                    animationSpec = tween(200, easing = FastOutSlowInEasing),
                    shrinkTowards = Alignment.Top,
                ),
    ) {
        val hotspotStatus by HotspotStateHolder.status.collectAsStateWithLifecycle()
        HotspotHintCard(
            status = hotspotStatus,
            onTurnOn = onTurnOn,
            onDismiss = onDismiss,
            modifier = modifier.fillMaxWidth(),
        )
    }
}

@Composable
internal fun HotspotHintCard(
    status: HotspotStatus,
    onTurnOn: () -> Unit,
    onDismiss: (() -> Unit)?,
    modifier: Modifier = Modifier,
) {
    val accent = MaterialTheme.colorScheme.tertiary
    Row(
        modifier =
            modifier
                .clip(RoundedCornerShape(18.dp))
                .background(accent.copy(alpha = 0.10f))
                .border(1.dp, accent.copy(alpha = 0.28f), RoundedCornerShape(18.dp))
                .padding(start = 16.dp, top = 12.dp, end = 8.dp, bottom = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                stringResource(R.string.hotspot_hint_title),
                style = MaterialTheme.typography.titleSmall,
            )
            Text(
                text = hotspotStatusText(status) ?: stringResource(R.string.hotspot_hint_body),
                style = MaterialTheme.typography.bodySmall,
                color =
                    if (status is HotspotStatus.Failed) {
                        MaterialTheme.colorScheme.error
                    } else {
                        MaterialTheme.colorScheme.onSurfaceVariant
                    },
            )
        }
        if (status is HotspotStatus.Requesting) {
            CircularProgressIndicator(modifier = Modifier.size(20.dp), strokeWidth = 2.dp)
        } else {
            TextButton(onClick = onTurnOn) {
                Text(
                    stringResource(
                        if (status == HotspotStatus.AwaitingConnection) {
                            R.string.hotspot_hint_open_settings
                        } else {
                            R.string.hotspot_hint_action
                        },
                    ),
                )
            }
        }
        if (onDismiss != null) {
            IconButton(onClick = onDismiss) {
                Icon(
                    painter = painterResource(R.drawable.ic_close),
                    contentDescription = stringResource(R.string.hotspot_hint_dismiss),
                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
    }
}

@Composable
internal fun hotspotStatusText(status: HotspotStatus): String? =
    when (status) {
        HotspotStatus.Idle -> null
        HotspotStatus.Requesting -> stringResource(R.string.hotspot_status_requesting)
        HotspotStatus.AwaitingConnection ->
            stringResource(
                R.string.hotspot_status_awaiting_connection,
                activePeerLabel(),
            )
        HotspotStatus.Active -> stringResource(R.string.hotspot_status_active)
        is HotspotStatus.Failed ->
            if (status.reason == "hotspot_permission_missing") {
                stringResource(R.string.hotspot_status_permission)
            } else {
                stringResource(R.string.hotspot_status_failed)
            }
    }

internal fun shouldShowHotspotHint(
    activeTransport: TransportKind?,
    status: HotspotStatus,
    isDismissed: Boolean,
): Boolean = activeTransport == TransportKind.BLE && status != HotspotStatus.Active && !isDismissed

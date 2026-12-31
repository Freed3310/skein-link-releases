package com.skeinlink.app

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsFocusedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.design.SkeinLinkButton
import com.skeinlink.transportcloud.checkCloudRelay
import kotlinx.coroutines.launch
import java.io.IOException

@Composable
internal fun RelayAddressRow() {
    val context = LocalContext.current
    val setting by TransportPriorityStore.relaySetting.collectAsStateWithLifecycle()
    val saved = setting?.address
    var draft by remember(saved) { mutableStateOf(saved.orEmpty()) }
    val normalized = relayAddress(draft)
    val endpoint = normalized.relayEndpoint()
    val scope = rememberCoroutineScope()
    var checking by remember { mutableStateOf(false) }
    var result by remember(normalized) { mutableStateOf<Int?>(null) }
    Column(
        Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 12.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        SettingsRowCopy(
            stringResource(R.string.settings_relay_address),
            stringResource(R.string.settings_relay_description),
        )
        RelayAddressField(draft, { draft = it }, invalid = normalized == null)
        RelayAddressActions(
            canSave = normalized != null && normalized != saved.orEmpty(),
            canCheck = endpoint != null && !checking,
            checking = checking,
            onSave = {
                if (normalized != null) {
                    TransportPriorityStore.setRelayAddress(context, normalized)
                    if (normalized.isNotEmpty()) TransportPriorityStore.setCloudFallbackEnabled(context, true)
                    ConnectionService.restart(context)
                }
            },
            onCheck = {
                if (endpoint != null) {
                    scope.launch {
                        checking = true
                        try {
                            checkCloudRelay(endpoint)
                            result = R.string.settings_relay_available
                        } catch (_: IOException) {
                            result = R.string.settings_relay_unavailable
                        } finally {
                            checking = false
                        }
                    }
                }
            },
        )
        RelayStatus(invalid = normalized == null, result = result)
        val guideAnchor = stringResource(R.string.settings_relay_guide_anchor)
        TextButton(onClick = { context.openGitHubPage("$APP_RELEASE_REPOSITORY#$guideAnchor") }) {
            Text(stringResource(R.string.settings_relay_guide), textDecoration = TextDecoration.Underline)
        }
    }
}

@Composable
private fun RelayAddressActions(
    canSave: Boolean,
    canCheck: Boolean,
    checking: Boolean,
    onSave: () -> Unit,
    onCheck: () -> Unit,
) {
    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        SkeinLinkButton(onClick = onSave, enabled = canSave, modifier = Modifier.weight(1f)) {
            Text(stringResource(R.string.settings_relay_save))
        }
        SkeinLinkButton(onClick = onCheck, enabled = canCheck, secondary = true, modifier = Modifier.weight(1f)) {
            Text(stringResource(if (checking) R.string.settings_relay_checking else R.string.settings_relay_check))
        }
    }
}

@Composable
private fun RelayStatus(
    invalid: Boolean,
    result: Int?,
) {
    val status = if (invalid) R.string.settings_relay_invalid else result
    if (status != null) {
        val colors = MaterialTheme.colorScheme
        Text(
            stringResource(status),
            color = if (invalid) colors.error else colors.onSurfaceVariant,
            style = MaterialTheme.typography.bodySmall,
        )
    }
}

@Composable
private fun RelayAddressField(
    draft: String,
    onChange: (String) -> Unit,
    invalid: Boolean,
) {
    val label = stringResource(R.string.settings_relay_address)
    val colors = MaterialTheme.colorScheme
    val interaction = remember { MutableInteractionSource() }
    val focused by interaction.collectIsFocusedAsState()
    val shape = RoundedCornerShape(15.dp)
    val border =
        when {
            invalid -> colors.error
            focused -> colors.primary
            else -> colors.outlineVariant
        }
    BasicTextField(
        value = draft,
        onValueChange = onChange,
        modifier = Modifier.fillMaxWidth().semantics { contentDescription = label },
        interactionSource = interaction,
        textStyle = MaterialTheme.typography.bodyMedium.copy(color = colors.onSurface),
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
        cursorBrush = SolidColor(colors.primary),
        singleLine = true,
    ) { inner ->
        Box(
            Modifier
                .fillMaxWidth()
                .heightIn(min = 50.dp)
                .background(colors.surfaceContainer, shape)
                .border(1.dp, border, shape)
                .padding(horizontal = 12.dp, vertical = 10.dp),
            contentAlignment = Alignment.CenterStart,
        ) {
            if (draft.isEmpty()) {
                Text(
                    "relay.example.com:58000",
                    color = colors.onSurfaceVariant,
                    style = MaterialTheme.typography.bodyMedium,
                )
            }
            inner()
        }
    }
}

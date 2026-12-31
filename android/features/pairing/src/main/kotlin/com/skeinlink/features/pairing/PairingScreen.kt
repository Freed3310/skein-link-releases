package com.skeinlink.features.pairing

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import com.skeinlink.core.pairing.PairedDeviceStore
import com.skeinlink.core.pairing.PairingPayload
import com.skeinlink.design.SkeinLinkAnimatedScreen
import com.skeinlink.design.SkeinLinkButton
import com.skeinlink.design.SkeinLinkScreen
import com.skeinlink.features.pairing.ui.ConfirmCodeScreen
import com.skeinlink.features.pairing.ui.PairingSuccessScreen
import com.skeinlink.features.pairing.ui.ScanQrScreen

@Composable
fun PairingScreen(
    store: PairedDeviceStore,
    onBack: () -> Unit,
    onPaired: () -> Unit,
    onPrepared: ((PairingPayload, alreadySaved: Boolean) -> Unit)? = null,
    additionalInfo: String? = null,
) {
    val viewModel = pairingScreenViewModel(store, additional = onPrepared != null)
    val state by viewModel.state.collectAsStateWithLifecycle()

    DisposableEffect(viewModel) {
        onDispose {
            viewModel.onRejectOrRetry(onlyIfCompleted = onPrepared == null)
        }
    }

    SkeinLinkAnimatedScreen(
        targetState = state,
        isForward = { initial, target -> target.navigationIndex >= initial.navigationIndex },
        modifier = Modifier.fillMaxSize(),
        contentKey = { it::class },
    ) { current ->
        when (current) {
            is PairingUiState.Scanning ->
                ScanQrScreen(
                    onBack = onBack,
                    onQrScanned = viewModel::onQrScanned,
                )
            is PairingUiState.Verifying ->
                ConnectingScreen(
                    deviceName = current.payload.macName,
                    onCancel = { viewModel.onRejectOrRetry() },
                )
            is PairingUiState.Confirming ->
                ConfirmCodeScreen(
                    deviceName = current.payload.macName,
                    code = current.code,
                    onConfirm = viewModel::onConfirm,
                    onReject = { viewModel.onRejectOrRetry() },
                    additionalInfo = additionalInfo,
                )
            is PairingUiState.Paired ->
                PairingSuccessScreen(
                    deviceName = current.device.name,
                    onContinue = onPaired,
                )
            is PairingUiState.Prepared ->
                LaunchedEffect(
                    current,
                ) { onPrepared?.invoke(current.payload, current.alreadySaved) }
            is PairingUiState.Failed ->
                FailedScreen(
                    reason = current.reason,
                    onRetry = { viewModel.onRejectOrRetry() },
                )
        }
    }
}

@Composable
private fun pairingScreenViewModel(
    store: PairedDeviceStore,
    additional: Boolean,
): PairingViewModel {
    val appContext = LocalContext.current.applicationContext
    return viewModel<PairingViewModel>(
        key = if (additional) "additional-mac" else "first-pairing",
        factory =
            viewModelFactory {
                initializer {
                    if (!additional) {
                        PairingViewModel(store, blePairingBootstrap = BlePairingBootstrap(appContext))
                    } else {
                        PairingViewModel(store, additionalEnrollment = AdditionalMacEnrollment(appContext))
                    }
                }
            },
    )
}

private val PairingUiState.navigationIndex: Int
    get() =
        when (this) {
            is PairingUiState.Scanning -> 0
            is PairingUiState.Verifying -> 1
            is PairingUiState.Confirming -> 2
            is PairingUiState.Paired -> 3
            is PairingUiState.Prepared -> 3
            is PairingUiState.Failed -> 1
        }

@Composable
private fun ConnectingScreen(
    deviceName: String,
    onCancel: () -> Unit,
) {
    SkeinLinkScreen {
        Box(
            modifier =
                Modifier
                    .fillMaxSize()
                    .windowInsetsPadding(WindowInsets.safeDrawing)
                    .verticalScroll(rememberScrollState())
                    .padding(24.dp),
            contentAlignment = Alignment.Center,
        ) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                CircularProgressIndicator()
                Text(
                    stringResource(R.string.pairing_connecting, deviceName),
                    modifier = Modifier.padding(top = 16.dp),
                    color = MaterialTheme.colorScheme.onSurface,
                )
                SkeinLinkButton(onClick = onCancel, secondary = true, modifier = Modifier.padding(top = 24.dp)) {
                    Text(stringResource(R.string.pairing_cancel))
                }
            }
        }
    }
}

@Composable
private fun FailedScreen(
    reason: PairingFailureReason,
    onRetry: () -> Unit,
) {
    SkeinLinkScreen {
        Box(
            modifier =
                Modifier
                    .fillMaxSize()
                    .windowInsetsPadding(WindowInsets.safeDrawing)
                    .verticalScroll(rememberScrollState())
                    .padding(24.dp),
            contentAlignment = Alignment.Center,
        ) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Text(
                    stringResource(reason.messageRes),
                    color = MaterialTheme.colorScheme.error,
                    textAlign = TextAlign.Center,
                )
                SkeinLinkButton(onClick = onRetry, modifier = Modifier.padding(top = 16.dp)) {
                    Text(stringResource(R.string.pairing_retry))
                }
            }
        }
    }
}

private val PairingFailureReason.messageRes: Int
    get() =
        when (this) {
            PairingFailureReason.INVALID_QR -> R.string.pairing_failed_invalid_qr
            PairingFailureReason.UNSUPPORTED_PROTOCOL_VERSION -> R.string.pairing_failed_unsupported_version
            PairingFailureReason.EXPIRED_QR -> R.string.pairing_failed_expired_qr
            PairingFailureReason.FINGERPRINT_MISMATCH -> R.string.pairing_failed_fingerprint_mismatch
            PairingFailureReason.CONNECTION_FAILED -> R.string.pairing_failed_connection
        }

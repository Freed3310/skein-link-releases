package com.skeinlink.features.pairing

import android.util.Log
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.skeinlink.core.pairing.BootstrapFingerprintFetcher
import com.skeinlink.core.pairing.FingerprintFetcher
import com.skeinlink.core.pairing.InvalidPairingPayload
import com.skeinlink.core.pairing.LanPairingPreparation
import com.skeinlink.core.pairing.PairedDeviceStore
import com.skeinlink.core.pairing.PairingPayload
import com.skeinlink.core.pairing.PairingPayloadCodec
import com.skeinlink.core.pairing.UnsupportedPairingProtocolVersion
import com.skeinlink.core.pairing.computeSasTranscript
import com.skeinlink.core.pairing.deriveShortCode
import com.skeinlink.core.pairing.hexBleKeyToBytes
import com.skeinlink.core.pairing.hexFingerprintToBytes
import com.skeinlink.core.pairing.hexNonceToBytes
import com.skeinlink.identity.AndroidClientIdentity
import com.skeinlink.identity.AndroidKeystoreIdentityProvider
import com.skeinlink.identity.LocalIdentityProvider
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.serialization.SerializationException
import java.io.IOException

private const val TAG = "PairingViewModel"
private const val BLE_HANDSHAKE_TIMEOUT_MS = 8_000L

class PairingViewModel(
    private val store: PairedDeviceStore,
    private val fingerprintFetcher: FingerprintFetcher =
        BootstrapFingerprintFetcher(AndroidClientIdentity::keyManagers),
    private val localIdentity: LocalIdentityProvider = AndroidKeystoreIdentityProvider(),
    private val blePairingBootstrap: BlePairingBootstrap? = null,
    private val backgroundDispatcher: CoroutineDispatcher = Dispatchers.Default,
    private val clock: () -> Long = { System.currentTimeMillis() },
    private val additionalEnrollment: AdditionalMacEnrollment? = null,
) : ViewModel() {
    private val _state = MutableStateFlow<PairingUiState>(PairingUiState.Scanning)
    val state: StateFlow<PairingUiState> = _state.asStateFlow()
    private var pairingJob: Job? = null
    private var stagedOffer: PairingPayload? = null

    private var confirmingViaBle = false

    fun onQrScanned(rawBytes: ByteArray) {
        if (_state.value != PairingUiState.Scanning) return
        val payload = decodeOrFail(rawBytes) ?: return

        val now = clock()
        if (payload.isExpired(now)) {
            _state.value = PairingUiState.Failed(PairingFailureReason.EXPIRED_QR)
        } else if (!payload.isWithinValidityWindow(now)) {
            _state.value = PairingUiState.Failed(PairingFailureReason.INVALID_QR)
        } else {
            _state.value = PairingUiState.Verifying(payload)
            pairingJob = viewModelScope.launch { verify(payload) }
        }
    }

    private fun decodeOrFail(rawBytes: ByteArray): PairingPayload? =
        try {
            PairingPayloadCodec.decode(rawBytes)
        } catch (e: UnsupportedPairingProtocolVersion) {
            Log.w(TAG, "Unsupported pairing protocol version", e)
            _state.value = PairingUiState.Failed(PairingFailureReason.UNSUPPORTED_PROTOCOL_VERSION)
            null
        } catch (e: SerializationException) {
            Log.w(TAG, "Invalid QR payload", e)
            _state.value = PairingUiState.Failed(PairingFailureReason.INVALID_QR)
            null
        } catch (e: InvalidPairingPayload) {
            Log.w(TAG, "QR payload failed validation", e)
            _state.value = PairingUiState.Failed(PairingFailureReason.INVALID_QR)
            null
        }

    @Suppress("TooGenericExceptionCaught")
    private suspend fun verify(payload: PairingPayload) {
        confirmingViaBle = false
        blePairingBootstrap?.start()
        _state.value =
            try {
                if (additionalEnrollment ==
                    null
                ) {
                    verifyOverLanThenBle(payload)
                } else {
                    verifyAdditional(payload, additionalEnrollment)
                }
            } catch (_: TimeoutCancellationException) {
                PairingUiState.Failed(PairingFailureReason.CONNECTION_FAILED)
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                Log.w(TAG, "Trust bootstrap failed", e)
                PairingUiState.Failed(PairingFailureReason.CONNECTION_FAILED)
            }
        if (_state.value !is PairingUiState.Confirming || !confirmingViaBle) {
            blePairingBootstrap?.stop()
        }
    }

    private suspend fun verifyAdditional(
        payload: PairingPayload,
        enrollment: AdditionalMacEnrollment,
    ): PairingUiState {
        val registry = (store as PairedDeviceDataStore).registry.first()
        val saved = registry.macs.firstOrNull { it.device.id == payload.macDeviceId }
        return when {
            saved?.device?.tlsFingerprint?.equals(payload.macCertFingerprint, ignoreCase = true) == true ->
                PairingUiState.Prepared(payload, alreadySaved = true)
            saved != null -> PairingUiState.Failed(PairingFailureReason.FINGERPRINT_MISMATCH)
            payload.macBleStaticKey == null -> PairingUiState.Failed(PairingFailureReason.CONNECTION_FAILED)
            else -> {
                stagedOffer = payload
                if (enrollment.prepare(payload) == LanPairingPreparation.REJECTED) {
                    PairingUiState.Failed(PairingFailureReason.CONNECTION_FAILED)
                } else {
                    val fingerprint = withContext(backgroundDispatcher) { localIdentity.getCertificateFingerprint() }
                    confirmingOrExpired(payload, payload.macCertFingerprint.hexFingerprintToBytes(), fingerprint, clock)
                }
            }
        }
    }

    @Suppress("TooGenericExceptionCaught")
    private suspend fun verifyOverLanThenBle(payload: PairingPayload): PairingUiState {
        val lanFingerprint =
            try {
                fingerprintFetcher.fetchFingerprint(payload.macHost, payload.macPort)
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                Log.w(TAG, "LAN fingerprint fetch failed, trying the BLE fallback", e)
                null
            }
        val expectedFingerprint = payload.macCertFingerprint.hexFingerprintToBytes()
        return when {
            lanFingerprint == null -> verifyOverBleOrFail(payload)
            !lanFingerprint.contentEquals(
                expectedFingerprint,
            ) -> PairingUiState.Failed(PairingFailureReason.FINGERPRINT_MISMATCH)
            else -> {
                val androidFingerprint =
                    withContext(backgroundDispatcher) { localIdentity.getCertificateFingerprint() }
                confirmingOrExpired(
                    payload,
                    macIdentityBytes = lanFingerprint,
                    androidIdentityBytes = androidFingerprint,
                    clock = clock,
                )
            }
        }
    }

    private suspend fun verifyOverBleOrFail(payload: PairingPayload): PairingUiState {
        val bootstrap = blePairingBootstrap
        val expectedBleKey = payload.macBleStaticKey?.hexBleKeyToBytes()
        val remoteBleKey =
            if (bootstrap != null && expectedBleKey != null) {
                bootstrap.awaitHandshake(BLE_HANDSHAKE_TIMEOUT_MS)
            } else {
                null
            }
        return when {
            bootstrap == null || expectedBleKey == null || remoteBleKey == null ->
                PairingUiState.Failed(PairingFailureReason.CONNECTION_FAILED)
            !remoteBleKey.contentEquals(expectedBleKey) ->
                PairingUiState.Failed(PairingFailureReason.FINGERPRINT_MISMATCH)
            else -> {
                confirmingViaBle = true
                confirmingOrExpired(
                    payload,
                    macIdentityBytes = remoteBleKey,
                    androidIdentityBytes = bootstrap.localStaticPublicKey(),
                    clock = clock,
                )
            }
        }
    }

    fun onConfirm() {
        val current = _state.value
        if (current !is PairingUiState.Confirming) return

        pairingJob?.cancel()
        if (additionalEnrollment != null) {
            _state.value = PairingUiState.Verifying(current.payload)
            pairingJob = viewModelScope.launch { waitForMac(current.payload, additionalEnrollment) }
            return
        }
        pairingJob =
            viewModelScope.launch {
                val now = clock()
                if (current.payload.isExpired(now)) {
                    _state.value = PairingUiState.Failed(PairingFailureReason.EXPIRED_QR)
                    return@launch
                }
                val device = current.payload.toDeviceInfo(pairedAt = now, lastSeen = now)
                store.save(device)
                currentCoroutineContext().ensureActive()
                if (_state.value == current) {
                    _state.value = PairingUiState.Paired(device)
                    blePairingBootstrap?.stop()
                }
            }
    }

    private suspend fun waitForMac(
        payload: PairingPayload,
        enrollment: AdditionalMacEnrollment,
    ) {
        try {
            while (!payload.isExpired(clock())) {
                when (enrollment.prepare(payload)) {
                    LanPairingPreparation.PREPARED -> {
                        stagedOffer = null
                        _state.value = PairingUiState.Prepared(payload, alreadySaved = false)
                        return
                    }
                    LanPairingPreparation.REJECTED -> throw IOException("Mac rejected enrollment")
                    LanPairingPreparation.WAITING_FOR_MAC -> delay(500)
                }
            }
            _state.value = PairingUiState.Failed(PairingFailureReason.EXPIRED_QR)
        } catch (e: IOException) {
            Log.w(TAG, "Additional Mac preparation failed", e)
            _state.value = PairingUiState.Failed(PairingFailureReason.CONNECTION_FAILED)
        } catch (_: TimeoutCancellationException) {
            _state.value = PairingUiState.Failed(PairingFailureReason.CONNECTION_FAILED)
        }
    }

    fun onRejectOrRetry(onlyIfCompleted: Boolean = false) {
        if (onlyIfCompleted && _state.value !is PairingUiState.Paired) return
        pairingJob?.cancel()
        pairingJob = null
        stagedOffer?.let { payload ->
            stagedOffer = null
            viewModelScope.launch {
                try {
                    additionalEnrollment?.abort(payload)
                } catch (e: IOException) {
                    Log.w(TAG, "Mac preparation could not be revoked", e)
                } catch (_: TimeoutCancellationException) {
                    Log.w(TAG, "Timed out revoking Mac preparation")
                }
            }
        }
        if (confirmingViaBle) {
            blePairingBootstrap?.clearPeerIdentity()
            confirmingViaBle = false
        }
        blePairingBootstrap?.stop()
        _state.value = PairingUiState.Scanning
    }

    override fun onCleared() {
        blePairingBootstrap?.stop()
    }
}

private fun confirmingOrExpired(
    payload: PairingPayload,
    macIdentityBytes: ByteArray,
    androidIdentityBytes: ByteArray,
    clock: () -> Long,
): PairingUiState {
    val transcript =
        computeSasTranscript(
            nonce = payload.pairingNonce.hexNonceToBytes(),
            macIdentityBytes = macIdentityBytes,
            androidIdentityBytes = androidIdentityBytes,
        )
    return if (payload.isExpired(clock())) {
        PairingUiState.Failed(PairingFailureReason.EXPIRED_QR)
    } else {
        PairingUiState.Confirming(payload, deriveShortCode(transcript))
    }
}

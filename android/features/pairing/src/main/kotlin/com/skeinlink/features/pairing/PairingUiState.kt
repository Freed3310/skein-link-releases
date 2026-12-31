package com.skeinlink.features.pairing

import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.PairingPayload

sealed interface PairingUiState {
    data object Scanning : PairingUiState

    data class Verifying(
        val payload: PairingPayload,
    ) : PairingUiState

    data class Confirming(
        val payload: PairingPayload,
        val code: String,
    ) : PairingUiState

    data class Paired(
        val device: DeviceInfo,
    ) : PairingUiState

    data class Prepared(
        val payload: PairingPayload,
        val alreadySaved: Boolean,
    ) : PairingUiState

    data class Failed(
        val reason: PairingFailureReason,
    ) : PairingUiState
}

enum class PairingFailureReason {
    INVALID_QR,
    UNSUPPORTED_PROTOCOL_VERSION,
    EXPIRED_QR,
    FINGERPRINT_MISMATCH,
    CONNECTION_FAILED,
}

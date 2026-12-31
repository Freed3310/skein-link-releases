package com.skeinlink.features.files

import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.res.stringResource
import com.skeinlink.core.pairing.ActivePeerPlatformHolder
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.pairing.desktopShortLabel

@Composable
internal fun failureText(stored: String?): String {
    val failure = FileTransferFailure.entries.firstOrNull { it.name == stored }
    val label =
        when (failure) {
            FileTransferFailure.UNREACHABLE -> R.string.files_failure_unreachable
            FileTransferFailure.REJECTED -> R.string.files_failure_rejected
            FileTransferFailure.INTERRUPTED -> R.string.files_failure_interrupted
            FileTransferFailure.SERVER -> R.string.files_failure_server
            FileTransferFailure.LOCAL -> R.string.files_failure_local
            FileTransferFailure.UNKNOWN -> R.string.files_failure_unknown
            null -> R.string.files_failure_unknown
        }
    val peerType by ActivePeerPlatformHolder.activeType.collectAsState()
    val peerLabel = (peerType ?: DeviceType.MAC).desktopShortLabel()
    return when (failure) {
        FileTransferFailure.UNREACHABLE,
        FileTransferFailure.REJECTED,
        FileTransferFailure.SERVER,
        -> stringResource(label, peerLabel)
        else -> stringResource(label)
    }
}

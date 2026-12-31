package com.skeinlink.features.files

import com.skeinlink.core.pairing.DeviceInfo

internal fun manualRetryPeerId(
    item: FileTransferItem,
    currentPeer: DeviceInfo?,
): String? = item.peerId ?: currentPeer?.takeIf { it.name == item.peerName }?.id

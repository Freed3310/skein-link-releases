package com.skeinlink.features.files

import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceType
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class FileTransferRetryTest {
    @Test
    fun `legacy manual retry resolves matching connected Mac`() {
        assertEquals("paired-mac", manualRetryPeerId(item(), peer("My Mac")))
        assertNull(manualRetryPeerId(item(), peer("Another Mac")))
        assertNull(manualRetryPeerId(item(), null))
    }

    @Test
    fun `known identity remains bound while disconnected or on another peer`() {
        assertEquals("original-mac", manualRetryPeerId(item("original-mac"), null))
        assertEquals("original-mac", manualRetryPeerId(item("original-mac"), peer("Another Mac")))
    }

    private fun item(peerId: String? = null) =
        FileTransferItem(
            id = "legacy-upload",
            fileName = "photo.png",
            mimeType = "image/png",
            sizeBytes = 123L,
            direction = FileTransferDirection.SENT,
            peerName = "My Mac",
            progress = 0f,
            state = FileTransferState.FAILED,
            timestamp = 1L,
            sourcePath = "/original/photo.png",
            peerId = peerId,
        )

    private fun peer(name: String) =
        DeviceInfo("paired-mac", name, DeviceType.MAC, "mac.local", 57_996, "pin", 1L, 1L, true)
}

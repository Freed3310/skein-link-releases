package com.skeinlink.transportble

import com.skeinlink.core.transport.BleFrameCodec
import com.skeinlink.core.transport.chunkPayload
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

private const val BLE_FRAME_HEADER_SIZE = 6
private const val MAXIMUM_GATT_ATTRIBUTE_VALUE_BYTES = 512

class BleNotificationChunkSizeTest {
    @Test
    fun `minimum MTU leaves 14 bytes for encrypted frame data`() {
        assertEquals(14, maximumBleChunkDataSize(23))
    }

    @Test
    fun `common negotiated MTU uses its full ATT value capacity`() {
        assertEquals(176, maximumBleChunkDataSize(185))
    }

    @Test
    fun `MTU 517 never exceeds Android maximum attribute length`() {
        val encodedFrameSize = maximumBleChunkDataSize(517) + BLE_FRAME_HEADER_SIZE

        assertEquals(MAXIMUM_GATT_ATTRIBUTE_VALUE_BYTES, encodedFrameSize)
        assertTrue(encodedFrameSize <= MAXIMUM_GATT_ATTRIBUTE_VALUE_BYTES)
    }

    @Test
    fun `long saved text is split into valid MTU 517 notifications`() {
        val payload = ByteArray(2_009)
        val chunks = chunkPayload(7, payload, maximumBleChunkDataSize(517))

        assertTrue(chunks.size > 1)
        assertTrue(
            chunks.all { chunk ->
                BleFrameCodec.encode(chunk).size <= MAXIMUM_GATT_ATTRIBUTE_VALUE_BYTES
            },
        )
    }
}

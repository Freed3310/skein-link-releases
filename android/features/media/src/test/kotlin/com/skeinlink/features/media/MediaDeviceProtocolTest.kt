package com.skeinlink.features.media

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Test
import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder

class MediaDeviceProtocolTest {
    @Test
    fun microphoneStreamUsesPcmHeaderAndLengthPrefix() {
        val output = ByteArrayOutputStream()
        val writer = MicrophoneStreamWriter(output)

        writer.writeHeader(sampleRate = 48_000, channels = 1, bytesPerSample = 2)
        writer.writePcm(byteArrayOf(4, 5, 6, 7), size = 3)

        val buffer = ByteBuffer.wrap(output.toByteArray()).order(ByteOrder.BIG_ENDIAN)
        assertEquals(MICROPHONE_STREAM_MAGIC, buffer.int)
        assertEquals(MEDIA_STREAM_VERSION, buffer.int)
        assertEquals(48_000, buffer.int)
        assertEquals(1, buffer.int)
        assertEquals(2, buffer.int)
        assertEquals(3, buffer.int)
        val payload = ByteArray(buffer.remaining()).also(buffer::get)
        assertArrayEquals(byteArrayOf(4, 5, 6), payload)
    }
}

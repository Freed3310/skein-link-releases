package com.skeinlink.features.mirror

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.DataInputStream

class MirrorStreamWriterTest {
    @Test
    fun `writes viewer hello compatible with the Mac listener`() {
        val bytes = ByteArrayOutputStream()

        writeMirrorViewerHello(bytes)

        val input = DataInputStream(ByteArrayInputStream(bytes.toByteArray()))
        assertEquals(MIRROR_VIEWER_MAGIC, input.readInt())
        assertEquals(MIRROR_STREAM_VERSION, input.readInt())
        assertEquals(0, input.readInt())
        assertEquals(0, input.readInt())
        assertEquals(0, input.readInt())
    }

    @Test
    fun `writes versioned big-endian header and access unit`() {
        val bytes = ByteArrayOutputStream()
        val writer = MirrorStreamWriter(bytes)

        writer.writeHeader(width = 720, height = 1280, rotationDegrees = 0)
        writer.writeAccessUnit(byteArrayOf(1, 2, 3), presentationTimeUs = 42L, flags = 7)

        val input = DataInputStream(ByteArrayInputStream(bytes.toByteArray()))
        assertEquals(MIRROR_STREAM_MAGIC, input.readInt())
        assertEquals(MIRROR_STREAM_VERSION, input.readInt())
        assertEquals(720, input.readInt())
        assertEquals(1280, input.readInt())
        assertEquals(0, input.readInt())
        assertEquals(3, input.readInt())
        assertEquals(42L, input.readLong())
        assertEquals(7, input.readInt())
        assertArrayEquals(byteArrayOf(1, 2, 3), input.readNBytes(3))
    }
}

package com.skeinlink.features.mirror

import java.io.DataOutputStream
import java.io.OutputStream

internal const val MIRROR_STREAM_PORT = 57_998
internal const val MIRROR_STREAM_MAGIC = 0x534B4D52
internal const val MIRROR_VIEWER_MAGIC = 0x534B4D56
internal const val MIRROR_STREAM_VERSION = 1

internal fun writeMirrorViewerHello(outputStream: OutputStream) {
    DataOutputStream(outputStream).apply {
        writeInt(MIRROR_VIEWER_MAGIC)
        writeInt(MIRROR_STREAM_VERSION)
        writeInt(0)
        writeInt(0)
        writeInt(0)
        flush()
    }
}

internal class MirrorStreamWriter(
    outputStream: OutputStream,
) {
    private val output = DataOutputStream(outputStream)

    fun writeHeader(
        width: Int,
        height: Int,
        rotationDegrees: Int,
    ) {
        output.writeInt(MIRROR_STREAM_MAGIC)
        output.writeInt(MIRROR_STREAM_VERSION)
        output.writeInt(width)
        output.writeInt(height)
        output.writeInt(rotationDegrees)
        output.flush()
    }

    fun writeAccessUnit(
        data: ByteArray,
        presentationTimeUs: Long,
        flags: Int,
    ) {
        output.writeInt(data.size)
        output.writeLong(presentationTimeUs)
        output.writeInt(flags)
        output.write(data)
        output.flush()
    }
}

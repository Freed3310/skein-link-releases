package com.skeinlink.features.media

import java.io.DataOutputStream
import java.io.OutputStream

internal const val MICROPHONE_STREAM_PORT = 58_002
internal const val MICROPHONE_STREAM_MAGIC = 0x534B4155
internal const val MEDIA_STREAM_VERSION = 1

internal class MicrophoneStreamWriter(
    outputStream: OutputStream,
) {
    private val output = DataOutputStream(outputStream)

    fun writeHeader(
        sampleRate: Int,
        channels: Int,
        bytesPerSample: Int,
    ) {
        output.writeInt(MICROPHONE_STREAM_MAGIC)
        output.writeInt(MEDIA_STREAM_VERSION)
        output.writeInt(sampleRate)
        output.writeInt(channels)
        output.writeInt(bytesPerSample)
        output.flush()
    }

    fun writePcm(
        data: ByteArray,
        size: Int,
    ) {
        output.writeInt(size)
        output.write(data, 0, size)
        output.flush()
    }
}

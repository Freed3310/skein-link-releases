package com.skeinlink.core.transport

object MuxFrame {
    const val KIND_CONTROL: Byte = 0

    const val KIND_OPEN: Byte = 1

    const val KIND_DATA: Byte = 2

    const val KIND_CLOSE: Byte = 3

    const val HEADER_SIZE = 5

    const val CONTROL_STREAM_ID = 0

    fun firstStreamId(isInitiator: Boolean): Int = if (isInitiator) 2 else 3

    fun nextStreamId(previous: Int): Int = previous + 2

    fun encode(
        kind: Byte,
        streamId: Int,
        payload: ByteArray,
    ): ByteArray {
        val out = ByteArray(HEADER_SIZE + payload.size)
        out[0] = kind
        out[1] = (streamId ushr 24).toByte()
        out[2] = (streamId ushr 16).toByte()
        out[3] = (streamId ushr 8).toByte()
        out[4] = streamId.toByte()
        payload.copyInto(out, HEADER_SIZE)
        return out
    }

    fun control(payload: ByteArray): ByteArray = encode(KIND_CONTROL, CONTROL_STREAM_ID, payload)

    data class Decoded(
        val kind: Byte,
        val streamId: Int,
        val payload: ByteArray,
    ) {
        override fun equals(other: Any?): Boolean =
            other is Decoded &&
                kind == other.kind &&
                streamId == other.streamId &&
                payload.contentEquals(other.payload)

        override fun hashCode(): Int = (kind * 31 + streamId) * 31 + payload.contentHashCode()
    }

    fun decode(frame: ByteArray): Decoded {
        require(frame.size >= HEADER_SIZE) { "Mux frame shorter than its header: ${frame.size}" }
        val kind = frame[0]
        require(kind in KIND_CONTROL..KIND_CLOSE) { "Unknown mux frame kind: $kind" }
        val streamId =
            ((frame[1].toInt() and 0xFF) shl 24) or
                ((frame[2].toInt() and 0xFF) shl 16) or
                ((frame[3].toInt() and 0xFF) shl 8) or
                (frame[4].toInt() and 0xFF)
        return Decoded(kind, streamId, frame.copyOfRange(HEADER_SIZE, frame.size))
    }
}

package com.skeinlink.core.transport

import com.skeinlink.core.protocol.Frame

object BleFrameCodec {
    private const val HEADER_SIZE_BYTES = 6
    private const val UINT16_MAX = 0xFFFF

    fun encode(frame: Frame): ByteArray {
        require(frame.msgId in 0..UINT16_MAX) { "msgId must fit in 16 bits" }
        require(frame.seq in 0..UINT16_MAX) { "seq must fit in 16 bits" }
        require(frame.total in 0..UINT16_MAX) { "total must fit in 16 bits" }
        val out = ByteArray(HEADER_SIZE_BYTES + frame.data.size)
        writeUInt16(out, 0, frame.msgId)
        writeUInt16(out, 2, frame.seq)
        writeUInt16(out, 4, frame.total)
        frame.data.copyInto(out, HEADER_SIZE_BYTES)
        return out
    }

    fun decode(bytes: ByteArray): Frame {
        require(bytes.size >= HEADER_SIZE_BYTES) { "BLE frame chunk shorter than the header itself" }
        return Frame(
            msgId = readUInt16(bytes, 0),
            seq = readUInt16(bytes, 2),
            total = readUInt16(bytes, 4),
            data = bytes.copyOfRange(HEADER_SIZE_BYTES, bytes.size),
        )
    }

    private fun writeUInt16(
        out: ByteArray,
        offset: Int,
        value: Int,
    ) {
        out[offset] = (value shr 8).toByte()
        out[offset + 1] = value.toByte()
    }

    private fun readUInt16(
        bytes: ByteArray,
        offset: Int,
    ): Int = ((bytes[offset].toInt() and 0xFF) shl 8) or (bytes[offset + 1].toInt() and 0xFF)
}

fun chunkPayload(
    msgId: Int,
    payload: ByteArray,
    maxChunkDataSize: Int,
): List<Frame> {
    require(msgId in 0..0xFFFF) { "msgId must fit in 16 bits" }
    require(maxChunkDataSize > 0) { "maxChunkDataSize must be positive" }
    if (payload.isEmpty()) {
        return listOf(Frame(msgId = msgId, seq = 0, total = 1, data = ByteArray(0)))
    }
    val total = (payload.size + maxChunkDataSize - 1) / maxChunkDataSize
    require(total <= 0xFFFF) { "BLE payload requires too many chunks" }
    return (0 until total).map { seq ->
        val start = seq * maxChunkDataSize
        val end = minOf(start + maxChunkDataSize, payload.size)
        Frame(msgId = msgId, seq = seq, total = total, data = payload.copyOfRange(start, end))
    }
}

class BleFrameReassembler(
    private val maximumPendingMessages: Int = 8,
    private val maximumChunksPerMessage: Int = 4_096,
    private val maximumPayloadSize: Int = 16 * 1024 * 1024,
) {
    init {
        require(maximumPendingMessages > 0)
        require(maximumChunksPerMessage > 0)
        require(maximumPayloadSize > 0)
    }

    private val pending = mutableMapOf<Int, Array<ByteArray?>>()

    fun accept(frame: Frame): ByteArray? {
        require(frame.total > 0) { "A frame's total chunk count must be positive" }
        require(frame.seq in 0 until frame.total) { "seq ${frame.seq} out of range for total ${frame.total}" }
        require(frame.total <= maximumChunksPerMessage) { "BLE chunk count exceeds the configured limit" }
        require(pending.containsKey(frame.msgId) || pending.size < maximumPendingMessages) {
            "Too many incomplete BLE messages"
        }

        var slots = pending.getOrPut(frame.msgId) { arrayOfNulls(frame.total) }
        if (slots.size != frame.total) {
            slots = arrayOfNulls(frame.total)
            pending[frame.msgId] = slots
        }
        slots[frame.seq] = frame.data
        if (slots.sumOf { it?.size ?: 0 } > maximumPayloadSize) {
            pending.remove(frame.msgId)
            throw IllegalArgumentException("BLE payload exceeds the configured limit")
        }

        return if (slots.any { it == null }) {
            null
        } else {
            pending.remove(frame.msgId)
            slots.fold(ByteArray(0)) { acc, chunk -> acc + chunk!! }
        }
    }

    fun reset() {
        pending.clear()
    }
}

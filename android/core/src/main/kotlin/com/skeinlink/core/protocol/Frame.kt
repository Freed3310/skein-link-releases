package com.skeinlink.core.protocol

import kotlinx.serialization.Serializable

@Serializable
class Frame(
    val msgId: Int,
    val seq: Int,
    val total: Int,
    val data: ByteArray,
) {
    override fun equals(other: Any?): Boolean {
        if (this === other) return true
        if (other !is Frame) return false
        return msgId == other.msgId &&
            seq == other.seq &&
            total == other.total &&
            data.contentEquals(other.data)
    }

    override fun hashCode(): Int {
        var result = msgId
        result = 31 * result + seq
        result = 31 * result + total
        result = 31 * result + data.contentHashCode()
        return result
    }
}

package com.skeinlink.core.transport

import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.EOFException

private const val MAX_FRAME_SIZE = 16 * 1024 * 1024

fun DataOutputStream.writeFrame(payload: ByteArray) {
    writeInt(payload.size)
    write(payload)
    flush()
}

@Suppress("SwallowedException")
fun DataInputStream.readFrame(maxFrameSize: Int = MAX_FRAME_SIZE): ByteArray? {
    require(maxFrameSize in 0..MAX_FRAME_SIZE)
    val length =
        try {
            readInt()
        } catch (e: EOFException) {
            return null
        }
    require(length in 0..maxFrameSize) { "Frame length $length out of bounds" }
    return ByteArray(length).also { readFully(it) }
}

package com.skeinlink.transportusb

import java.io.InputStream
import java.io.OutputStream

class UsbMuxStream internal constructor(
    val streamId: Int,
    val input: InputStream,
    private val onWrite: suspend (ByteArray) -> Unit,
    private val onClose: suspend () -> Unit,
) {
    suspend fun write(bytes: ByteArray) = onWrite(bytes)

    suspend fun close() = onClose()
}

internal class BlockingStreamAdapter(
    private val write: (ByteArray) -> Unit,
    private val close: () -> Unit,
) : OutputStream() {
    override fun write(b: Int) = write(byteArrayOf(b.toByte()))

    override fun write(
        b: ByteArray,
        off: Int,
        len: Int,
    ) = write(b.copyOfRange(off, off + len))

    override fun close() = close.invoke()
}

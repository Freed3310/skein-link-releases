package com.skeinlink.transportble

internal object BleUnlockReply {
    private val request = "SLUNLK1?".toByteArray()
    private val presence = "SLUNLK2?".toByteArray()
    private const val NONCE_SIZE = 32

    fun isRequest(frame: ByteArray): Boolean = matches(frame, request) || matches(frame, presence)

    private fun matches(
        frame: ByteArray,
        request: ByteArray,
    ): Boolean = frame.size == request.size + NONCE_SIZE && request.indices.all { frame[it] == request[it] }

    fun create(
        frame: ByteArray,
        trustedWindows: Boolean,
        phoneReady: Boolean,
        secureAndStarted: Boolean = false,
    ): ByteArray? {
        if (!trustedWindows || !isRequest(frame)) return null
        val allowed = if (matches(frame, presence)) secureAndStarted else phoneReady
        return frame.copyOf().apply {
            this[request.lastIndex] = (if (allowed) '!' else '-').code.toByte()
        }
    }
}

package com.skeinlink.core.pairing

import java.io.IOException

internal object LanPeerCheckWire {
    const val ALPN = "skeinlink-peer-check/1"
    private const val HELLO: Byte = 1
    private const val PROOF: Byte = 2
    private const val RESULT: Byte = 3
    private const val PREPARE: Byte = 4
    private const val ABORT: Byte = 5
    private const val PREPARATION: Byte = 6
    private const val REVOKE: Byte = 9
    private const val REVOCATION: Byte = 10
    private const val ID_LENGTH_LIMIT = 128
    private const val CHALLENGE_LENGTH = 32
    const val MAX_FRAME_SIZE = 2 + ID_LENGTH_LIMIT + CHALLENGE_LENGTH
    private val macIdPattern = Regex("[A-Za-z0-9_-]{1,$ID_LENGTH_LIMIT}")

    fun readHello(frame: ByteArray): Pair<String, ByteArray> {
        val nameLength = frame.getOrNull(1)?.toInt()?.and(0xff) ?: 0
        if (frame.firstOrNull() != HELLO || frame.size != 2 + nameLength + CHALLENGE_LENGTH) {
            throw IOException("Invalid peer-check hello")
        }
        val macId = frame.decodeToString(startIndex = 2, endIndex = 2 + nameLength)
        if (!macIdPattern.matches(macId)) throw IOException("Invalid peer-check Mac ID")
        return macId to frame.copyOfRange(2 + nameLength, frame.size)
    }

    fun proof(challenge: ByteArray): ByteArray {
        require(challenge.size == CHALLENGE_LENGTH)
        return byteArrayOf(PROOF) + challenge
    }

    fun prepare(
        challenge: ByteArray,
        nonce: ByteArray,
        androidPublicKey: ByteArray,
        expectedMacPublicKey: ByteArray,
    ): ByteArray {
        require(challenge.size == CHALLENGE_LENGTH && nonce.size == PAIRING_NONCE_SIZE_BYTES)
        require(androidPublicKey.size == BLE_KEY_SIZE_BYTES && expectedMacPublicKey.size == BLE_KEY_SIZE_BYTES)
        return byteArrayOf(PREPARE) + challenge + nonce + androidPublicKey + expectedMacPublicKey
    }

    fun abort(
        challenge: ByteArray,
        nonce: ByteArray,
    ): ByteArray {
        require(challenge.size == CHALLENGE_LENGTH && nonce.size == PAIRING_NONCE_SIZE_BYTES)
        return byteArrayOf(ABORT) + challenge + nonce
    }

    fun revoke(
        challenge: ByteArray,
        nonce: ByteArray?,
    ): ByteArray {
        require(challenge.size == CHALLENGE_LENGTH)
        require(nonce == null || nonce.size == PAIRING_NONCE_SIZE_BYTES)
        return byteArrayOf(REVOKE) + challenge + (nonce ?: byteArrayOf())
    }

    fun readRevocation(
        frame: ByteArray,
        challenge: ByteArray,
    ): Boolean =
        when (readStatus(frame, REVOCATION, challenge)) {
            0 -> false
            1 -> true
            else -> throw IOException("Unknown LAN revocation status")
        }

    fun readPreparation(
        frame: ByteArray,
        challenge: ByteArray,
    ): LanPairingPreparation =
        when (readStatus(frame, PREPARATION, challenge)) {
            0 -> LanPairingPreparation.WAITING_FOR_MAC
            1 -> LanPairingPreparation.PREPARED
            2 -> LanPairingPreparation.REJECTED
            else -> throw IOException("Unknown LAN pairing preparation status")
        }

    fun readResult(
        frame: ByteArray,
        challenge: ByteArray,
    ): LanPeerCheckResult =
        when (readStatus(frame, RESULT, challenge)) {
            0 -> LanPeerCheckResult.NOT_ENROLLED
            1 -> LanPeerCheckResult.ENROLLED
            else -> throw IOException("Unknown peer-check enrollment state")
        }

    private fun readStatus(
        frame: ByteArray,
        opcode: Byte,
        challenge: ByteArray,
    ): Int {
        require(challenge.size == CHALLENGE_LENGTH)
        if (frame.size != 2 + CHALLENGE_LENGTH ||
            frame[0] != opcode ||
            !frame.copyOfRange(2, frame.size).contentEquals(challenge)
        ) {
            throw IOException("Invalid peer-check result")
        }
        return frame[1].toInt()
    }
}

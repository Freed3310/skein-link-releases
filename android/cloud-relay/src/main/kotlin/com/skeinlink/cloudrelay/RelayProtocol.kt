package com.skeinlink.cloudrelay

import java.io.DataInputStream
import java.io.DataOutputStream
import java.net.Socket
import java.security.MessageDigest
import java.util.Base64

internal object RelayProtocol {
    val HELLO_MAGIC = "SKLNK-E2".toByteArray(Charsets.US_ASCII)
    val MAGIC = "SKLNK-R2".toByteArray(Charsets.US_ASCII)
    const val CHANNEL_ID_BYTES = 32
    const val PROOF_BYTES = 32
    const val ROLE_MAC: Int = 1
    const val ROLE_ANDROID: Int = 2
    const val READY: Int = 1

    fun writeHello(
        socket: Socket,
        epoch: Long,
    ) {
        DataOutputStream(socket.getOutputStream()).apply {
            write(HELLO_MAGIC)
            writeLong(epoch)
            flush()
        }
    }

    fun readRegistration(
        socket: Socket,
        expectedEpoch: Long,
    ): RelayRegistration = readRegistration(DataInputStream(socket.getInputStream()), expectedEpoch)

    internal fun readRegistration(
        input: DataInputStream,
        expectedEpoch: Long,
    ): RelayRegistration {
        val magic = ByteArray(MAGIC.size).also(input::readFully)
        require(magic.contentEquals(MAGIC)) { "Unsupported relay protocol" }
        val role = input.readUnsignedByte()
        require(role == ROLE_MAC || role == ROLE_ANDROID) { "Unknown relay role $role" }
        val channelId = ByteArray(CHANNEL_ID_BYTES).also(input::readFully)
        val proof = ByteArray(PROOF_BYTES).also(input::readFully)
        require(MessageDigest.isEqual(channelId, channelIdForProof(proof))) { "Invalid relay proof" }
        val epoch = DataInputStream(proof.copyOfRange(0, EPOCH_BYTES).inputStream()).readLong()
        require(epoch == expectedEpoch) { "Relay proof has an unexpected epoch" }
        val pairEpochId = proof.copyOfRange(EPOCH_BYTES, EPOCH_BYTES + PAIR_EPOCH_ID_BYTES)
        val service = RelayService.fromWireId(proof[SERVICE_OFFSET].toInt() and 0xFF)
        return RelayRegistration(
            channelId = channelId,
            role = role,
            epoch = epoch,
            pairKey = Base64.getEncoder().encodeToString(pairEpochId),
            service = service,
        )
    }

    internal fun channelIdForProof(proof: ByteArray): ByteArray {
        require(proof.size == PROOF_BYTES) { "Relay proof must be $PROOF_BYTES bytes" }
        return MessageDigest.getInstance("SHA-256").digest(proof)
    }

    private const val EPOCH_BYTES = Long.SIZE_BYTES
    private const val PAIR_EPOCH_ID_BYTES = 12
    private const val SERVICE_OFFSET = EPOCH_BYTES + PAIR_EPOCH_ID_BYTES
}

internal data class RelayRegistration(
    val channelId: ByteArray,
    val role: Int,
    val epoch: Long,
    val pairKey: String,
    val service: RelayService,
)

internal enum class RelayService(
    val wireId: Int,
) {
    CONTROL(0),
    FILES(1),
    MIRROR(2),
    MICROPHONE(3),
    CAMERA(4),
    ;

    val isControl: Boolean get() = this == CONTROL

    companion object {
        fun fromWireId(wireId: Int): RelayService =
            entries.firstOrNull { it.wireId == wireId }
                ?: throw IllegalArgumentException("Unknown relay service $wireId")
    }
}

internal object RelayEpoch {
    const val DURATION_MILLIS: Long = 24L * 60 * 60 * 1_000
    const val OVERLAP_MILLIS: Long = 30L * 60 * 1_000

    fun advertisedEpoch(nowMillis: Long = System.currentTimeMillis()): Long {
        require(nowMillis >= 0) { "Relay time must not be negative" }
        val current = nowMillis / DURATION_MILLIS
        val elapsed = nowMillis % DURATION_MILLIS
        return if (elapsed < OVERLAP_MILLIS && current > 0) current - 1 else current
    }
}

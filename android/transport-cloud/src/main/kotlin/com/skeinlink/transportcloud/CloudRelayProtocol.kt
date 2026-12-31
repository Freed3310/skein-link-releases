package com.skeinlink.transportcloud

import com.skeinlink.core.crypto.CloudRelayCredential
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.EOFException
import java.io.IOException
import java.net.SocketTimeoutException

internal class CloudPeerWaitExpiredException(
    cause: IOException,
    waitedMillis: Long,
) : IOException("Peer has not joined the relay", cause) {
    val standbyExpired = cause is SocketTimeoutException || waitedMillis >= 20_000
}

internal object CloudRelayProtocol {
    private val HELLO_MAGIC = "SKLNK-E2".toByteArray(Charsets.US_ASCII)
    private val MAGIC = "SKLNK-R2".toByteArray(Charsets.US_ASCII)
    private const val ROLE_ANDROID = 2
    private const val READY = 1

    fun register(
        input: DataInputStream,
        output: DataOutputStream,
        onRegistered: () -> Unit = {},
        credentialForEpoch: (Long) -> CloudRelayCredential,
    ) {
        val epoch = readEpoch(input)
        val credential = credentialForEpoch(epoch)
        require(credential.channelId.size == 32) { "Relay channel id must be 32 bytes" }
        require(credential.proof.size == 32) { "Relay proof must be 32 bytes" }
        output.write(MAGIC)
        output.writeByte(ROLE_ANDROID)
        output.write(credential.channelId)
        output.write(credential.proof)
        output.flush()
        onRegistered()
        val waitStarted = System.nanoTime()
        try {
            readReady(input)
        } catch (error: EOFException) {
            throw CloudPeerWaitExpiredException(error, (System.nanoTime() - waitStarted) / 1_000_000)
        } catch (error: SocketTimeoutException) {
            throw CloudPeerWaitExpiredException(error, (System.nanoTime() - waitStarted) / 1_000_000)
        }
    }

    internal fun readEpoch(input: DataInputStream): Long {
        val helloMagic = ByteArray(HELLO_MAGIC.size).also(input::readFully)
        if (!helloMagic.contentEquals(HELLO_MAGIC)) throw IOException("Unsupported relay hello")
        val epoch = input.readLong()
        if (epoch < 0) throw IOException("Invalid relay epoch")
        return epoch
    }

    private fun readReady(input: DataInputStream) {
        if (input.readUnsignedByte() != READY) throw IOException("Relay rejected the cloud channel")
    }
}

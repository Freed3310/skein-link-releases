package com.skeinlink.core.protocol

import kotlinx.serialization.ExperimentalSerializationApi
import kotlinx.serialization.Serializable
import kotlinx.serialization.cbor.Cbor
import kotlinx.serialization.decodeFromByteArray
import kotlinx.serialization.encodeToByteArray

const val CURRENT_MESSAGE_ENVELOPE_VERSION = 1

@Serializable
private data class MessageEnvelope(
    val protocolVersion: Int,
    val message: Message,
)

class UnsupportedMessageEnvelopeVersion(
    val foundVersion: Int,
) : Exception(
        "Unsupported message envelope version: $foundVersion " +
            "(this build supports $CURRENT_MESSAGE_ENVELOPE_VERSION)",
    )

@OptIn(ExperimentalSerializationApi::class)
object MessageCodec {
    fun encode(message: Message): ByteArray = encodeForVersion(message, CURRENT_MESSAGE_ENVELOPE_VERSION)

    internal fun encodeForVersion(
        message: Message,
        protocolVersion: Int,
    ): ByteArray = Cbor.encodeToByteArray(MessageEnvelope(protocolVersion, message))

    fun decode(bytes: ByteArray): Message {
        val envelope = Cbor.decodeFromByteArray<MessageEnvelope>(bytes)
        if (envelope.protocolVersion != CURRENT_MESSAGE_ENVELOPE_VERSION) {
            throw UnsupportedMessageEnvelopeVersion(envelope.protocolVersion)
        }
        return envelope.message
    }
}

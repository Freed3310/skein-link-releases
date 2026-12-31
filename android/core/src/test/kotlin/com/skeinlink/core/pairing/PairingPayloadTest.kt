package com.skeinlink.core.pairing

import kotlinx.serialization.SerializationException
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class PairingPayloadTest {
    private val fingerprint = ByteArray(FINGERPRINT_SIZE_BYTES) { it.toByte() }.toHexFingerprint()
    private val nonce = ByteArray(PAIRING_NONCE_SIZE_BYTES) { (it + 1).toByte() }.toHexNonce()

    private val sample =
        PairingPayload(
            protocolVersion = CURRENT_PAIRING_PROTOCOL_VERSION,
            macDeviceId = "mac-1",
            macName = "MacBook Pro",
            macHost = "192.168.1.42",
            macPort = 53100,
            macCertFingerprint = fingerprint,
            pairingNonce = nonce,
            expiresAt = 10_000L,
        )

    @Test
    fun `round-trips through CBOR`() {
        val decoded = PairingPayloadCodec.decode(PairingPayloadCodec.encode(sample))

        assertEquals(sample, decoded)
    }

    @Test
    fun `rejects a payload with an unsupported protocol version`() {
        val future = sample.copy(protocolVersion = CURRENT_PAIRING_PROTOCOL_VERSION + 1)

        val exception =
            assertThrows(UnsupportedPairingProtocolVersion::class.java) {
                PairingPayloadCodec.decode(PairingPayloadCodec.encode(future))
            }
        assertEquals(CURRENT_PAIRING_PROTOCOL_VERSION + 1, exception.foundVersion)
    }

    @Test
    fun `rejects garbage bytes instead of crashing`() {
        assertThrows(SerializationException::class.java) {
            PairingPayloadCodec.decode(byteArrayOf(1, 2, 3))
        }
    }

    @Test
    fun `isExpired is true once now has passed expiresAt`() {
        assertTrue(sample.isExpired(nowMillis = 10_000L))
        assertTrue(sample.isExpired(nowMillis = 10_001L))
        assertEquals(false, sample.isExpired(nowMillis = 9_999L))
    }

    @Test
    fun `toDeviceInfo carries over only the durable fields`() {
        val device = sample.toDeviceInfo(pairedAt = 1L, lastSeen = 2L)

        assertEquals(sample.macDeviceId, device.id)
        assertEquals(sample.macName, device.name)
        assertEquals(sample.macHost, device.host)
        assertEquals(sample.macPort, device.port)
        assertEquals(sample.macCertFingerprint, device.tlsFingerprint)
        assertEquals(1L, device.pairedAt)
        assertEquals(2L, device.lastSeen)
        assertEquals(true, device.isReachable)
    }

    @Test
    fun `rejects malformed or wrong-sized cryptographic fields`() {
        assertThrows(InvalidPairingPayload::class.java) {
            sample.copy(macCertFingerprint = "AA:BB")
        }
        assertThrows(InvalidPairingPayload::class.java) {
            sample.copy(pairingNonce = "deadbeef")
        }
    }

    @Test
    fun `rejects blank identity fields and invalid ports`() {
        assertThrows(InvalidPairingPayload::class.java) { sample.copy(macDeviceId = " ") }
        assertThrows(InvalidPairingPayload::class.java) { sample.copy(macHost = "") }
        assertThrows(InvalidPairingPayload::class.java) { sample.copy(macPort = 0) }
        assertThrows(InvalidPairingPayload::class.java) { sample.copy(macPort = 65_536) }
    }

    @Test
    fun `validity window rejects offers that live implausibly far into the future`() {
        val now = 1_000L

        assertTrue(sample.copy(expiresAt = now + MAX_PAIRING_OFFER_LIFETIME_MS).isWithinValidityWindow(now))
        assertEquals(
            false,
            sample.copy(expiresAt = now + MAX_PAIRING_OFFER_LIFETIME_MS + 1).isWithinValidityWindow(now),
        )
    }
}

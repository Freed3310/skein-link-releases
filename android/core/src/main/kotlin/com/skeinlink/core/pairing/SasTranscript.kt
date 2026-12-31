package com.skeinlink.core.pairing

import java.security.MessageDigest

private val SAS_DOMAIN_SEPARATOR = "SkeinLink-SAS-v1".toByteArray(Charsets.US_ASCII)

fun computeSasTranscript(
    nonce: ByteArray,
    macIdentityBytes: ByteArray,
    androidIdentityBytes: ByteArray,
): ByteArray {
    require(nonce.size == PAIRING_NONCE_SIZE_BYTES) {
        "nonce must be exactly $PAIRING_NONCE_SIZE_BYTES bytes, was ${nonce.size}"
    }
    require(macIdentityBytes.size == FINGERPRINT_SIZE_BYTES) {
        "macIdentityBytes must be exactly $FINGERPRINT_SIZE_BYTES bytes, was ${macIdentityBytes.size}"
    }
    require(androidIdentityBytes.size == FINGERPRINT_SIZE_BYTES) {
        "androidIdentityBytes must be exactly $FINGERPRINT_SIZE_BYTES bytes, was ${androidIdentityBytes.size}"
    }
    return MessageDigest.getInstance("SHA-256").run {
        update(SAS_DOMAIN_SEPARATOR)
        update(nonce)
        update(macIdentityBytes)
        update(androidIdentityBytes)
        digest()
    }
}

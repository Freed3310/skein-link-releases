package com.skeinlink.core.pairing

import java.security.MessageDigest
import java.security.cert.Certificate

fun sha256Fingerprint(certificate: Certificate): ByteArray =
    MessageDigest.getInstance("SHA-256").digest(certificate.encoded)

private val HEX_COLON_PATTERN = Regex("^[0-9A-Fa-f]{2}(?::[0-9A-Fa-f]{2})*$")

private fun hexColonEncode(bytes: ByteArray): String = bytes.joinToString(":") { "%02X".format(it) }

private fun hexColonDecode(hex: String): ByteArray {
    require(HEX_COLON_PATTERN.matches(hex)) { "Expected colon-separated two-digit hex octets" }
    return hex.split(":").map { it.toInt(16).toByte() }.toByteArray()
}

fun ByteArray.toHexFingerprint(): String = hexColonEncode(this)

fun String.hexFingerprintToBytes(): ByteArray = hexColonDecode(this)

fun ByteArray.toHexNonce(): String = hexColonEncode(this)

fun String.hexNonceToBytes(): ByteArray = hexColonDecode(this)

fun ByteArray.toHexBleKey(): String = hexColonEncode(this)

fun String.hexBleKeyToBytes(): ByteArray = hexColonDecode(this)

internal fun String.hexDecodedSizeOrNull(decode: (String) -> ByteArray): Int? =
    runCatching { decode(this) }.getOrNull()?.size

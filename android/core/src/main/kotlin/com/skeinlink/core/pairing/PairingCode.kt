package com.skeinlink.core.pairing

private const val CODE_ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"
private const val CODE_LENGTH = 6

fun deriveShortCode(fingerprint: ByteArray): String {
    require(fingerprint.size >= 4) { "Fingerprint too short to derive a short code" }

    var bits = 0L
    for (i in 0 until 4) {
        bits = (bits shl 8) or (fingerprint[i].toLong() and 0xFF)
    }
    bits = bits shl 8

    val builder = StringBuilder(CODE_LENGTH)
    for (i in 0 until CODE_LENGTH) {
        val shift = 40 - 5 * (i + 1)
        val index = (bits shr shift).toInt() and 0x1F
        builder.append(CODE_ALPHABET[index])
    }
    return builder.toString()
}

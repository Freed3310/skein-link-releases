package com.skeinlink.app

import java.nio.ByteBuffer
import java.nio.ByteOrder

internal const val MAX_REMOTE_SCAN_VALUE_CHARS = 16 * 1024
internal const val MAX_REMOTE_SCAN_REQUEST_TTL_MS = 60_000L
internal const val DOCUMENT_SCAN_REQUEST_TTL_MS = 600_000L
private const val REMOTE_SCAN_CLOCK_SKEW_MS = 30_000L

internal enum class RemoteScanRequestDecision {
    ACCEPT,
    DUPLICATE,
    EXPIRED,
}

internal class RemoteScanRequestGate(
    private val maxRemembered: Int = 128,
) {
    private val seenRequestIds = LinkedHashSet<String>()

    @Synchronized
    fun evaluate(
        requestId: String,
        expiresAt: Long,
        now: Long,
        ttlMs: Long = MAX_REMOTE_SCAN_REQUEST_TTL_MS,
    ): RemoteScanRequestDecision {
        if (requestId.isBlank() || !seenRequestIds.add(requestId)) {
            return RemoteScanRequestDecision.DUPLICATE
        }
        if (seenRequestIds.size > maxRemembered) seenRequestIds.remove(seenRequestIds.first())
        val remainingMs = expiresAt - now
        val allowedRemainingMs =
            -REMOTE_SCAN_CLOCK_SKEW_MS..(ttlMs + REMOTE_SCAN_CLOCK_SKEW_MS)
        return if (remainingMs !in allowedRemainingMs) {
            RemoteScanRequestDecision.EXPIRED
        } else {
            RemoteScanRequestDecision.ACCEPT
        }
    }
}

internal data class RemoteScanPayload(
    val kind: String,
    val format: String,
    val value: String,
)

internal data class RawNdefRecord(
    val tnf: Short,
    val type: ByteArray,
    val payload: ByteArray,
)

internal object NfcPayloadDecoder {
    private const val TNF_WELL_KNOWN: Short = 1
    private const val TNF_MIME_MEDIA: Short = 2
    private const val WSC_MIME = "application/vnd.wfa.wsc"

    private val uriPrefixes =
        listOf(
            "",
            "http://www.",
            "https://www.",
            "http://",
            "https://",
            "tel:",
            "mailto:",
            "ftp://anonymous:anonymous@",
            "ftp://ftp.",
            "ftps://",
            "sftp://",
            "smb://",
            "nfs://",
            "ftp://",
            "dav://",
            "news:",
            "telnet://",
            "imap:",
            "rtsp://",
            "urn:",
            "pop:",
            "sip:",
            "sips:",
            "tftp:",
            "btspp://",
            "btl2cap://",
            "btgoep://",
            "tcpobex://",
            "irdaobex://",
            "file://",
            "urn:epc:id:",
            "urn:epc:tag:",
            "urn:epc:pat:",
            "urn:epc:raw:",
            "urn:epc:",
            "urn:nfc:",
        )

    fun decode(
        records: List<RawNdefRecord>,
        tagId: ByteArray,
    ): RemoteScanPayload {
        records.forEach { record ->
            decodeRecord(record)?.let { return it }
        }
        return RemoteScanPayload(
            kind = "nfc_serial",
            format = "NFC_UID",
            value = tagId.joinToString(separator = "") { byte -> "%02X".format(byte.toInt() and 0xFF) },
        )
    }

    private fun decodeRecord(record: RawNdefRecord): RemoteScanPayload? {
        val type = record.type.toString(Charsets.US_ASCII)
        return when {
            record.tnf == TNF_WELL_KNOWN && type == "U" -> decodeUri(record.payload)
            record.tnf == TNF_WELL_KNOWN && type == "T" -> decodeText(record.payload)
            record.tnf == TNF_MIME_MEDIA && type.equals(WSC_MIME, ignoreCase = true) -> decodeWifiWsc(record.payload)
            record.tnf == TNF_MIME_MEDIA ->
                record.payload.decodePrintableUtf8()?.let { value ->
                    RemoteScanPayload(kind = "nfc_text", format = type.ifBlank { "NDEF_MIME" }, value = value)
                }
            else -> null
        }
    }

    private fun decodeUri(payload: ByteArray): RemoteScanPayload? {
        if (payload.isEmpty()) return null
        val prefix = uriPrefixes.getOrNull(payload[0].toInt() and 0xFF) ?: ""
        return payload.copyOfRange(1, payload.size).decodePrintableUtf8()?.let { suffix ->
            bounded(RemoteScanPayload("nfc_uri", "NDEF_URI", prefix + suffix))
        }
    }

    private fun decodeText(payload: ByteArray): RemoteScanPayload? {
        if (payload.isEmpty()) return null
        val status = payload[0].toInt() and 0xFF
        val languageLength = status and 0x3F
        return if (payload.size <= languageLength + 1) {
            null
        } else {
            val charset = if (status and 0x80 != 0) Charsets.UTF_16 else Charsets.UTF_8
            val value =
                runCatching { payload.copyOfRange(languageLength + 1, payload.size).toString(charset) }.getOrNull()
            value?.takeIf(String::isNotBlank)?.let {
                bounded(RemoteScanPayload("nfc_text", "NDEF_TEXT", it))
            }
        }
    }

    private fun decodeWifiWsc(payload: ByteArray): RemoteScanPayload? {
        val topLevel = parseTlvs(payload)
        val credential = topLevel[WSC_CREDENTIAL]?.firstOrNull()?.let(::parseTlvs) ?: topLevel
        val ssid =
            credential[WSC_SSID]
                ?.firstOrNull()
                ?.toString(Charsets.UTF_8)
                ?.takeIf(String::isNotBlank)
                ?: return null
        val password = credential[WSC_NETWORK_KEY]?.firstOrNull()?.toString(Charsets.UTF_8).orEmpty()
        val authType = credential[WSC_AUTH_TYPE]?.firstOrNull()?.unsignedShort() ?: WSC_AUTH_OPEN
        val security =
            when {
                authType and (WSC_AUTH_WPA_PSK or WSC_AUTH_WPA2_PSK or WSC_AUTH_SAE) != 0 -> "WPA"
                authType and WSC_AUTH_SHARED != 0 -> "WEP"
                else -> "nopass"
            }
        val qr =
            buildString {
                append("WIFI:S:")
                    .append(escapeWifiQr(ssid))
                    .append(";T:")
                    .append(security)
                    .append(';')
                if (security != "nopass") append("P:").append(escapeWifiQr(password)).append(';')
                append(';')
            }
        return bounded(RemoteScanPayload("wifi", "NDEF_WIFI_WSC", qr))
    }

    private fun parseTlvs(bytes: ByteArray): Map<Int, List<ByteArray>> {
        val result = linkedMapOf<Int, MutableList<ByteArray>>()
        var offset = 0
        while (offset + 4 <= bytes.size) {
            val type = ((bytes[offset].toInt() and 0xFF) shl 8) or (bytes[offset + 1].toInt() and 0xFF)
            val length = ((bytes[offset + 2].toInt() and 0xFF) shl 8) or (bytes[offset + 3].toInt() and 0xFF)
            offset += 4
            if (length > bytes.size - offset) break
            result.getOrPut(type) { mutableListOf() }.add(bytes.copyOfRange(offset, offset + length))
            offset += length
        }
        return result
    }

    private fun ByteArray.unsignedShort(): Int? =
        takeIf { it.size >= 2 }?.let {
            ByteBuffer
                .wrap(it, 0, 2)
                .order(ByteOrder.BIG_ENDIAN)
                .short
                .toInt() and 0xFFFF
        }

    private fun ByteArray.decodePrintableUtf8(): String? =
        runCatching { toString(Charsets.UTF_8) }
            .getOrNull()
            ?.takeIf { value ->
                value.isNotBlank() &&
                    value.none { character ->
                        character == '\uFFFD' ||
                            (character.isISOControl() && !character.isWhitespace())
                    }
            }

    private fun bounded(payload: RemoteScanPayload): RemoteScanPayload? =
        payload.takeIf { it.value.length in 1..MAX_REMOTE_SCAN_VALUE_CHARS }

    private fun escapeWifiQr(value: String): String =
        buildString(value.length) {
            value.forEach { character ->
                if (character in charArrayOf('\\', ';', ',', ':', '"')) append('\\')
                append(character)
            }
        }

    private const val WSC_CREDENTIAL = 0x100E
    private const val WSC_AUTH_TYPE = 0x1003
    private const val WSC_NETWORK_KEY = 0x1027
    private const val WSC_SSID = 0x1045
    private const val WSC_AUTH_OPEN = 0x0001
    private const val WSC_AUTH_WPA_PSK = 0x0002
    private const val WSC_AUTH_SHARED = 0x0004
    private const val WSC_AUTH_WPA2_PSK = 0x0020
    private const val WSC_AUTH_SAE = 0x0040
}

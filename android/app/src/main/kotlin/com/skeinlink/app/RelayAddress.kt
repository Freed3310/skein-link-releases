package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import com.skeinlink.transportcloud.CloudRelayEndpoint
import java.util.Locale

// Пустой адрес отключает relay.
private const val DEFAULT_RELAY_PORT = 58_000
private val addressPattern = Regex("([A-Za-z0-9]+(?:[-.][A-Za-z0-9]+)*)(?::([0-9]+))?")

// Если порт не указан, используем 58000.
internal fun relayAddress(value: String): String? {
    val address = value.trim()
    if (address.isEmpty()) return ""
    return addressPattern.matchEntire(address)?.let { match ->
        val (host, portText) = match.destructured
        val port = if (portText.isEmpty()) DEFAULT_RELAY_PORT else portText.toIntOrNull()
        if (host.length <= 253 && port != null && port in 1..65_535) {
            "${host.lowercase(Locale.ROOT)}:$port"
        } else {
            null
        }
    }
}

internal fun String?.relayEndpoint(): CloudRelayEndpoint? =
    this?.takeIf(String::isNotEmpty)?.let { address ->
        CloudRelayEndpoint(address.substringBefore(':'), address.substringAfter(':').toInt())
    }

internal data class RelaySetting(
    val address: String,
    val updatedAt: Long,
)

// При одинаковом времени оба устройства выбирают один и тот же адрес.
internal fun receiveRelaySetting(
    address: String?,
    updatedAt: Long?,
    current: RelaySetting?,
): RelaySetting? {
    val normalized = address?.let(::relayAddress)
    if (normalized == null || updatedAt == null || updatedAt !in 1 until Long.MAX_VALUE) return null
    return RelaySetting(normalized, updatedAt).takeIf {
        current == null ||
            updatedAt > current.updatedAt ||
            (updatedAt == current.updatedAt && normalized > current.address)
    }
}

internal fun Message.SyncSettings.withRelay(setting: RelaySetting?): Message.SyncSettings =
    copy(relayAddress = setting?.address, relayUpdatedAt = setting?.updatedAt)

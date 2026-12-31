package com.skeinlink.core.protocol

object TransportPriority {
    const val LAN = "lan"
    const val HOTSPOT = "hotspot"
    const val USB = "usb"
    const val BLE = "ble"

    const val CLOUD = "cloud"

    val DEFAULT: List<String> = listOf(USB, LAN, CLOUD, BLE)

    val LEGACY_DEFAULT: List<String> = listOf(LAN, USB, BLE, HOTSPOT)

    fun migrateDefault(stored: List<String>): List<String> =
        if (stored.distinct() == LEGACY_DEFAULT) DEFAULT else normalize(stored)

    val ALL: Set<String> = (DEFAULT + HOTSPOT).toSet()

    fun normalize(order: List<String>): List<String> {
        val visible = LinkedHashSet<String>()
        for (id in order) {
            if (id !in ALL) continue
            val displayId = if (id == CLOUD) LAN else id
            if (displayId != HOTSPOT) visible.add(displayId)
        }
        for (id in listOf(USB, LAN, BLE)) {
            visible.add(id)
        }
        return visible.flatMap { if (it == LAN) listOf(LAN, CLOUD) else listOf(it) }
    }

    fun visibleOrder(order: List<String>): List<String> = normalize(order).filterNot { it == CLOUD }

    @Suppress("FunctionOnlyReturningConstant")
    fun asksAboutAutoHotspot(
        @Suppress("UNUSED_PARAMETER") order: List<String>,
    ): Boolean = false

    fun fromLegacyPreference(legacyName: String?): List<String> =
        when (legacyName) {
            "BLUETOOTH_ONLY", "bluetoothOnly" -> normalize(listOf(BLE, LAN, USB))
            else -> DEFAULT
        }
}

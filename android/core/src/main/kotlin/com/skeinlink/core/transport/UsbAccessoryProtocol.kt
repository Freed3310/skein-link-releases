package com.skeinlink.core.transport

object UsbAccessoryProtocol {
    const val MANUFACTURER = "Skein Link"
    const val MODEL = "Skein Link Android"
    const val DESCRIPTION = "Skein Link cable transport"
    const val VERSION = "1.0"
    const val URI = "https://skeinlink.local"

    const val STRING_INDEX_MANUFACTURER = 0
    const val STRING_INDEX_MODEL = 1
    const val STRING_INDEX_DESCRIPTION = 2
    const val STRING_INDEX_VERSION = 3
    const val STRING_INDEX_URI = 4
    const val STRING_INDEX_SERIAL = 5

    const val SERIAL = "0000000000000001"

    const val REQUEST_GET_PROTOCOL = 51
    const val REQUEST_SEND_STRING = 52
    const val REQUEST_START = 53

    const val ACCESSORY_VENDOR_ID = 0x18D1

    const val ACCESSORY_PRODUCT_ID = 0x2D00

    const val ACCESSORY_PRODUCT_ID_WITH_ADB = 0x2D01

    val ACCESSORY_PRODUCT_IDS = setOf(ACCESSORY_PRODUCT_ID, ACCESSORY_PRODUCT_ID_WITH_ADB)

    const val MIN_SUPPORTED_PROTOCOL = 1

    fun stringPayload(value: String): ByteArray = value.toByteArray(Charsets.US_ASCII) + 0

    val IDENTIFYING_STRINGS: List<Pair<Int, String>> =
        listOf(
            STRING_INDEX_MANUFACTURER to MANUFACTURER,
            STRING_INDEX_MODEL to MODEL,
            STRING_INDEX_DESCRIPTION to DESCRIPTION,
            STRING_INDEX_VERSION to VERSION,
            STRING_INDEX_URI to URI,
            STRING_INDEX_SERIAL to SERIAL,
        )

    fun supportsAccessoryMode(protocolVersion: Int): Boolean = protocolVersion >= MIN_SUPPORTED_PROTOCOL

    fun isAccessoryMode(
        vendorId: Int,
        productId: Int,
    ): Boolean = vendorId == ACCESSORY_VENDOR_ID && productId in ACCESSORY_PRODUCT_IDS
}

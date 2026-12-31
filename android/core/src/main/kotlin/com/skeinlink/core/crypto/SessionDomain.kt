package com.skeinlink.core.crypto

object SessionDomain {
    val BLE: ByteArray = "SkeinLink-BLE-Session-v1".toByteArray(Charsets.US_ASCII)

    val USB: ByteArray = "SkeinLink-USB-Session-v1".toByteArray(Charsets.US_ASCII)

    val CLOUD: ByteArray = "SkeinLink-Cloud-Session-v1".toByteArray(Charsets.US_ASCII)

    val BLE_V2: ByteArray = "SkeinLink-BLE-Session-v2".toByteArray(Charsets.US_ASCII)
    val USB_V2: ByteArray = "SkeinLink-USB-Session-v2".toByteArray(Charsets.US_ASCII)
    val CLOUD_V2: ByteArray = "SkeinLink-Cloud-Session-v2".toByteArray(Charsets.US_ASCII)
}

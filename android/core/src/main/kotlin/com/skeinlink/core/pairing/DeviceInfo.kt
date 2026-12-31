package com.skeinlink.core.pairing

import kotlinx.serialization.Serializable

enum class DeviceType { ANDROID, MAC, WINDOWS }

fun resolveDesktopDeviceType(
    peerPlatform: String? = null,
    deviceId: String? = null,
    fallback: DeviceType? = null,
): DeviceType {
    val platform = peerPlatform?.trim()?.lowercase()
    val id = deviceId?.lowercase().orEmpty()
    return when {
        platform in setOf("windows", "pc", "win") -> DeviceType.WINDOWS
        platform in setOf("mac", "macos", "osx") -> DeviceType.MAC
        id.startsWith("win-") -> DeviceType.WINDOWS
        id.startsWith("mac-") -> DeviceType.MAC
        fallback == DeviceType.WINDOWS -> DeviceType.WINDOWS
        else -> DeviceType.MAC
    }
}

fun DeviceType.desktopShortLabel(): String = if (this == DeviceType.WINDOWS) "PC" else "Mac"

fun DeviceInfo.resolvedDesktopType(): DeviceType = resolveDesktopDeviceType(deviceId = id, fallback = deviceType)

@Serializable
data class DeviceInfo(
    val id: String,
    val name: String,
    val deviceType: DeviceType,
    val host: String,
    val port: Int,
    val tlsFingerprint: String,
    val pairedAt: Long,
    val lastSeen: Long,
    val isReachable: Boolean,
    val batteryLevel: Int? = null,
)

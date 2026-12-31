package com.skeinlink.features.mirror

internal enum class MirrorSource {
    ANDROID,
    MAC,
}

internal fun resolveMirrorSource(
    current: MirrorSource?,
    initialSource: String?,
    androidActive: Boolean,
    macActive: Boolean,
): MirrorSource? =
    when {
        macActive -> MirrorSource.MAC
        androidActive -> MirrorSource.ANDROID
        current != null -> current
        initialSource == "android_to_mac" -> MirrorSource.ANDROID
        initialSource == "mac_to_android" -> MirrorSource.MAC
        else -> null
    }

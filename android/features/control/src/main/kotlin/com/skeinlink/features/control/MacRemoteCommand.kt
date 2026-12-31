package com.skeinlink.features.control

data class MacRemoteCommand(
    val action: String,
    val modifierMask: Int = 0,
    val deltaX: Int = 0,
    val deltaY: Int = 0,
    val text: String = "",
)

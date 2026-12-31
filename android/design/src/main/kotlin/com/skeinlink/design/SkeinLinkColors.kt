package com.skeinlink.design

import androidx.compose.runtime.Composable
import androidx.compose.runtime.ReadOnlyComposable
import androidx.compose.ui.graphics.Color

object SkeinLinkColors {
    val WarningBackground: Color
        @Composable @ReadOnlyComposable
        get() = if (LocalSkeinLinkDarkTheme.current) Color(0xFF3A2F16) else Color(0xFFFFF2D6)

    val WarningForeground: Color
        @Composable @ReadOnlyComposable
        get() = if (LocalSkeinLinkDarkTheme.current) Color(0xFFF4C874) else Color(0xFF7A5200)

    val BrandInk: Color
        @Composable @ReadOnlyComposable
        get() = if (LocalSkeinLinkDarkTheme.current) Color(0xFF5EEAD4) else Color(0xFF2563EB)

    val ConnectedDot: Color
        @Composable @ReadOnlyComposable
        get() = if (LocalSkeinLinkDarkTheme.current) Color(0xFF34D399) else Color(0xFF0F7A55)
}

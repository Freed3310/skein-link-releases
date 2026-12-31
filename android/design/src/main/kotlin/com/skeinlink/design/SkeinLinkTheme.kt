package com.skeinlink.design

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.staticCompositionLocalOf

val LocalSkeinLinkDarkTheme = staticCompositionLocalOf { true }

@Composable
fun SkeinLinkTheme(
    choice: AppThemeChoice = AppThemeChoice.DARK,
    content: @Composable () -> Unit,
) {
    val dark =
        when (choice) {
            AppThemeChoice.SYSTEM -> isSystemInDarkTheme()
            AppThemeChoice.LIGHT -> false
            AppThemeChoice.DARK -> true
        }
    CompositionLocalProvider(LocalSkeinLinkDarkTheme provides dark) {
        MaterialTheme(
            colorScheme = if (dark) darkColorScheme() else lightColorScheme(),
            content = { SkeinLinkBrandTheme(content) },
        )
    }
}

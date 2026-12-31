package com.skeinlink.design

import androidx.compose.foundation.Canvas
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.unit.dp

class SkeinLinkPalette(
    val dark: Boolean,
) {
    val top = if (dark) Color(0xFF211429) else Color(0xFFF7F8FB)
    val middle = if (dark) Color(0xFF0D2B3B) else Color(0xFFEEF2F7)
    val bottom = if (dark) Color(0xFF0F1433) else Color(0xFFE8EDF5)
    val ink = if (dark) Color.White else Color(0xFF0F172A)
    val muted = ink.copy(alpha = 0.68f)
    val surface = ink.copy(alpha = if (dark) 0.07f else 0.033f)
    val stroke = ink.copy(alpha = if (dark) 0.12f else 0.05f)
    val glassBorder = ink.copy(alpha = if (dark) 0.25f else 0.138f)
    val selection = if (dark) Color(0xFF5EEAD4) else Color(0xFF4A78C8)
    val actionFill = if (dark) Color.White else ink
    val actionLabel = if (dark) Color(0xFF141726) else Color.White
    val danger = if (dark) Color(0xFFFF9EA6) else Color(0xFFC62828)
    val tealGlow = if (dark) Color(0xFF5EEAD4).copy(alpha = 0.18f) else Color(0xFF2DD4BF).copy(alpha = 0.16f)
    val indigoGlow = Color(0xFF818CF8).copy(alpha = if (dark) 0.24f else 0.14f)
    val sheet = Brush.linearGradient(listOf(lerp(middle, ink, 0.03f), bottom))
}

@Composable
fun skeinLinkPalette(): SkeinLinkPalette = SkeinLinkPalette(LocalSkeinLinkDarkTheme.current)

@Composable
fun SkeinLinkBrandTheme(content: @Composable () -> Unit) {
    val p = skeinLinkPalette()
    MaterialTheme(
        colorScheme =
            MaterialTheme.colorScheme.copy(
                background = p.middle,
                onBackground = p.ink,
                surface = p.middle,
                onSurface = p.ink,
                onSurfaceVariant = p.muted,
                surfaceContainer = p.surface,
                surfaceContainerLow = p.middle,
                surfaceContainerHigh = p.ink.copy(alpha = 0.08f),
                surfaceContainerHighest = p.ink.copy(alpha = 0.18f),
                outline = p.ink.copy(alpha = 0.48f),
                outlineVariant = p.stroke,
                primary = p.selection,
                onPrimary = p.actionLabel,
                primaryContainer = p.surface,
                onPrimaryContainer = p.ink,
                secondary = p.selection,
                onSecondary = p.actionLabel,
                secondaryContainer = p.ink.copy(alpha = 0.09f),
                onSecondaryContainer = p.ink,
                tertiary = p.selection,
                onTertiary = p.actionLabel,
                tertiaryContainer = p.surface,
                onTertiaryContainer = p.ink,
                surfaceTint = p.selection,
                error = p.danger,
                errorContainer = p.danger.copy(alpha = 0.12f),
                onErrorContainer = p.danger,
                inverseSurface = p.ink,
                inverseOnSurface = p.middle,
                surfaceContainerLowest = p.bottom,
                surfaceVariant = p.surface,
            ),
        content = { CompositionLocalProvider(LocalContentColor provides p.ink, content = content) },
    )
}

@Composable
fun SkeinLinkBackdrop(modifier: Modifier) {
    val p = skeinLinkPalette()
    Canvas(modifier) {
        drawRect(
            Brush.linearGradient(
                listOf(p.top, p.middle, p.bottom),
                start = Offset((size.width - size.height) / 2, (size.height - size.width) / 2),
                end = Offset((size.width + size.height) / 2, (size.width + size.height) / 2),
            ),
        )
        drawRect(
            Brush.radialGradient(
                listOf(p.tealGlow, p.tealGlow.copy(alpha = 0f)),
                center = Offset(size.width, 0f),
                radius = 520.dp.toPx(),
            ),
        )
        drawRect(
            Brush.radialGradient(
                listOf(p.indigoGlow, p.indigoGlow.copy(alpha = 0f)),
                center = Offset(size.width / 2, size.height),
                radius = 580.dp.toPx(),
            ),
        )
    }
}

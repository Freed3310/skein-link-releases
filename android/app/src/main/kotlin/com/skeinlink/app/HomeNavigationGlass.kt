package com.skeinlink.app

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.unit.DpOffset
import androidx.compose.ui.unit.dp
import com.kyant.backdrop.Backdrop
import com.kyant.backdrop.drawBackdrop
import com.kyant.backdrop.effects.blur
import com.kyant.backdrop.effects.lens
import com.kyant.backdrop.highlight.Highlight
import com.kyant.backdrop.highlight.HighlightStyle
import com.kyant.backdrop.shadow.InnerShadow
import com.kyant.backdrop.shadow.Shadow

@Composable
internal fun Modifier.homeNavigationGlass(
    backdrop: Backdrop,
    shape: RoundedCornerShape,
): Modifier {
    val palette = homePalette()
    val light = if (palette.dark) palette.ink else palette.actionLabel
    val tint =
        Brush.verticalGradient(
            listOf(
                palette.ink.copy(alpha = if (palette.dark) 0.11f else 0.012f),
                palette.ink.copy(alpha = if (palette.dark) 0.09f else 0.018f),
            ),
        )
    val edge =
        Highlight(
            width = 1.dp,
            blurRadius = 0.6.dp,
            style =
                HighlightStyle.Default(
                    color = light.copy(alpha = if (palette.dark) 0.18f else 0.22f),
                    blendMode = BlendMode.SrcOver,
                ),
        )
    val shadowColor = if (palette.dark) palette.bottom else palette.ink
    val rim =
        Brush.verticalGradient(
            0f to light.copy(alpha = if (palette.dark) 0.22f else 0.42f),
            0.45f to light.copy(alpha = 0.04f),
            1f to shadowColor.copy(alpha = if (palette.dark) 0.32f else 0.12f),
        )
    return drawBackdrop(
        backdrop = backdrop,
        shape = { shape },
        effects = {
            blur(2.5.dp.toPx())
            lens(
                12.dp.toPx(),
                6.dp.toPx(),
            )
        },
        highlight = { edge },
        shadow = {
            Shadow(radius = 6.dp, offset = DpOffset(0.dp, 2.dp), color = shadowColor.copy(alpha = 0.08f))
        },
        innerShadow = {
            InnerShadow(
                radius = 1.5.dp,
                offset = DpOffset(0.dp, (-1).dp),
                color = shadowColor.copy(alpha = if (palette.dark) 0.3f else 0.08f),
            )
        },
        onDrawSurface = {
            drawRect(palette.bottom.copy(alpha = 0.62f))
            drawRect(tint)
        },
    ).border(0.75.dp, rim, shape)
}

@Composable
internal fun Modifier.homeNavigationFade(): Modifier {
    val color = homePalette().bottom
    return background(
        Brush.verticalGradient(
            0f to color.copy(alpha = 0f),
            0.45f to color.copy(alpha = 0.22f),
            0.75f to color.copy(alpha = 0.72f),
            1f to color,
        ),
    )
}

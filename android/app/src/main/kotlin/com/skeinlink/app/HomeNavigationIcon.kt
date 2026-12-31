package com.skeinlink.app

import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ColorFilter
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.clipRect
import androidx.compose.ui.graphics.drawscope.withTransform
import androidx.compose.ui.graphics.painter.Painter
import androidx.compose.ui.graphics.vector.rememberVectorPainter
import androidx.compose.ui.unit.dp

@Composable
internal fun HomeNavigationIcon(
    tab: HomeTab,
    selected: Boolean,
    color: Color,
) {
    val time = remember(tab) { Animatable(-1f) }
    var previouslySelected by remember(tab) { mutableStateOf(selected) }
    LaunchedEffect(tab, selected) {
        val changed = previouslySelected != selected
        previouslySelected = selected
        time.snapTo(-1f)
        if (changed && selected) {
            time.snapTo(0f)
            time.animateTo(
                HomeNavigationMotion.DURATION_MILLIS.toFloat(),
                tween(HomeNavigationMotion.DURATION_MILLIS, easing = LinearEasing),
            )
            time.snapTo(-1f)
        }
    }
    val painter = rememberVectorPainter(tab.icon)
    val parts = navigationIconParts(tab)
    val tint = ColorFilter.tint(color)
    Canvas(Modifier.size(22.dp)) {
        val pose = if (selected) HomeNavigationMotion.sample(tab, time.value) else HomeNavigationMotion.Rest
        val unit = size.height / 17f
        when {
            pose == HomeNavigationMotion.Rest -> drawNavigationPart(painter, tint)
            tab == HomeTab.FILES -> {
                drawNavigationPart(parts[0], tint)
                clipRect(left = size.width * 3 / 24, right = size.width * 21 / 24) {
                    withTransform({
                        translate(top = pose.lipOffset * unit)
                        scale(pose.lipScale, 1f)
                    }) { drawNavigationPart(parts[1], tint) }
                }
            }
            tab == HomeTab.MORE -> {
                parts.forEachIndexed { index, part ->
                    withTransform({ translate(top = pose.dotOffsets[index] * unit) }) {
                        drawNavigationPart(part, tint)
                    }
                }
            }
            else -> {
                withTransform({
                    translate(top = pose.offsetY * unit)
                    rotate(pose.rotation)
                    scale(pose.scaleX, pose.scaleY)
                }) { drawNavigationPart(painter, tint) }
            }
        }
    }
}

@Composable
private fun navigationIconParts(tab: HomeTab): List<Painter> =
    when (tab) {
        HomeTab.FILES ->
            listOf(
                rememberVectorPainter(HomeIcons.NavigationFolderBody),
                rememberVectorPainter(HomeIcons.NavigationFolderLip),
            )
        HomeTab.MORE -> HomeIcons.NavigationDots.map { rememberVectorPainter(it) }
        else -> emptyList()
    }

private fun DrawScope.drawNavigationPart(
    painter: Painter,
    tint: ColorFilter,
) {
    with(painter) { draw(size = size, colorFilter = tint) }
}

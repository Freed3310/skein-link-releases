package com.skeinlink.design

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.ContentTransform
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.togetherWith
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier

private const val ENTER_DURATION_MILLIS = 320
private const val EXIT_DURATION_MILLIS = 220
private const val FADE_DURATION_MILLIS = 180
private const val ENTER_OFFSET_DIVISOR = 7
private const val EXIT_OFFSET_DIVISOR = 10

@Composable
fun <S> SkeinLinkAnimatedScreen(
    targetState: S,
    isForward: (initial: S, target: S) -> Boolean,
    modifier: Modifier = Modifier,
    contentKey: (S) -> Any? = { it },
    content: @Composable (S) -> Unit,
) {
    AnimatedContent(
        targetState = targetState,
        modifier = modifier,
        transitionSpec = {
            screenTransform(forward = isForward(initialState, targetState))
        },
        contentKey = contentKey,
        label = "SkeinLinkScreen",
        content = { state -> content(state) },
    )
}

private fun screenTransform(forward: Boolean): ContentTransform {
    val direction = if (forward) 1 else -1
    val enter =
        slideInHorizontally(
            animationSpec = tween(ENTER_DURATION_MILLIS, easing = FastOutSlowInEasing),
            initialOffsetX = { width -> direction * width / ENTER_OFFSET_DIVISOR },
        ) + fadeIn(animationSpec = tween(FADE_DURATION_MILLIS, delayMillis = 60))
    val exit =
        slideOutHorizontally(
            animationSpec = tween(EXIT_DURATION_MILLIS, easing = FastOutSlowInEasing),
            targetOffsetX = { width -> -direction * width / EXIT_OFFSET_DIVISOR },
        ) + fadeOut(animationSpec = tween(FADE_DURATION_MILLIS))
    return enter togetherWith exit
}

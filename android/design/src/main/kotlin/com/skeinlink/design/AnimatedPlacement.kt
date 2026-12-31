package com.skeinlink.design

import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.VectorConverter
import androidx.compose.animation.core.spring
import androidx.compose.foundation.layout.offset
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.composed
import androidx.compose.ui.layout.onPlaced
import androidx.compose.ui.layout.positionInParent
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.round
import kotlinx.coroutines.launch

fun Modifier.animatedPlacement(): Modifier =
    composed {
        val scope = rememberCoroutineScope()
        var targetOffset by remember { mutableStateOf(IntOffset.Zero) }
        var animatable by remember { mutableStateOf<Animatable<IntOffset, *>?>(null) }
        this
            .onPlaced { targetOffset = it.positionInParent().round() }
            .offset {
                val current =
                    animatable ?: Animatable(targetOffset, IntOffset.VectorConverter).also { animatable = it }
                if (current.targetValue != targetOffset) {
                    scope.launch { current.animateTo(targetOffset, spring(stiffness = Spring.StiffnessMediumLow)) }
                }
                current.value - targetOffset
            }
    }

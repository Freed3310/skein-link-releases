package com.skeinlink.app

import android.content.res.Configuration
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.core.tween
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.runtime.Composable
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.layout
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

internal fun homeChildStack(
    stack: List<HomePanel>,
    next: HomePanel,
): ArrayList<HomePanel> =
    when (stack.lastOrNull()) {
        next -> ArrayList(stack)
        HomePanel.TOOLS, HomePanel.SYNC, HomePanel.SYNC_SETTINGS -> ArrayList(stack + next)
        HomePanel.DEVICE -> if (next == HomePanel.CONNECTED_MACS) ArrayList(stack + next) else arrayListOf(next)
        else -> arrayListOf(next)
    }

internal fun homePanelSizeTransform(
    initial: List<HomePanel>,
    target: List<HomePanel>,
): SizeTransform? =
    if (initial == target || initial.last() == HomePanel.CONTROL || target.last() == HomePanel.CONTROL) {
        null
    } else {
        SizeTransform { _, _ -> tween(240, easing = HomeEasing) }
    }

@Composable
internal fun Modifier.homePanelViewportHeight(
    preferredHeight: Dp,
    followsKeyboard: Boolean,
): Modifier {
    val ime = WindowInsets.ime
    val navigation = WindowInsets.navigationBars
    return layout { measurable, constraints ->
        val keyboard = if (followsKeyboard) (ime.getBottom(this) - navigation.getBottom(this)).coerceAtLeast(0) else 0
        val minimum = if (followsKeyboard) minOf(128.dp.roundToPx(), constraints.maxHeight) else 0
        val height = (preferredHeight.roundToPx() - keyboard).coerceIn(minimum, constraints.maxHeight)
        val placeable =
            measurable.measure(
                constraints.copy(minHeight = minOf(constraints.minHeight, height), maxHeight = height),
            )
        layout(placeable.width, placeable.height) { placeable.placeRelative(0, 0) }
    }
}

@Composable
internal fun homeControlKeyboardLandscape(panel: HomePanel): Boolean =
    panel == HomePanel.CONTROL &&
        LocalConfiguration.current.orientation == Configuration.ORIENTATION_LANDSCAPE &&
        WindowInsets.ime.getBottom(LocalDensity.current) > 0

@Composable
internal fun rememberHomePanelStack(macListRequest: Int): androidx.compose.runtime.MutableState<ArrayList<HomePanel>> {
    val stack = rememberSaveable { mutableStateOf(arrayListOf<HomePanel>()) }
    androidx.compose.runtime.LaunchedEffect(macListRequest) {
        if (macListRequest > 0) stack.value = arrayListOf(HomePanel.DEVICE, HomePanel.CONNECTED_MACS)
    }
    return stack
}

package com.skeinlink.app

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.kyant.backdrop.Backdrop

@Composable
internal fun HomeBottomNavigation(
    selected: HomeTab,
    onSelect: (HomeTab) -> Unit,
    backdrop: Backdrop,
) {
    Box(
        Modifier
            .fillMaxWidth()
            .padding(start = 20.dp, end = 20.dp, top = 12.dp, bottom = 4.dp)
            .homeNavigationGlass(backdrop, RoundedCornerShape(29.dp))
            .padding(4.dp),
    ) {
        HomeNavigationSelection(selected, Modifier.matchParentSize())
        Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
            HomeTab.entries.forEach { tab ->
                HomeSurface(
                    modifier = Modifier.weight(1f).heightIn(min = 54.dp).semantics { this.selected = tab == selected },
                    radius = 25,
                    bordered = false,
                    transparent = true,
                    onClick = { onSelect(tab) },
                ) {
                    HomeNavigationLabel(tab, tab == selected)
                }
            }
        }
    }
}

@Composable
private fun HomeNavigationSelection(
    selected: HomeTab,
    modifier: Modifier,
) {
    val palette = homePalette()
    BoxWithConstraints(modifier) {
        val width = (maxWidth - 4.dp * (HomeTab.entries.size - 1)) / HomeTab.entries.size
        val target = (width + 4.dp) * selected.ordinal
        val offset by animateDpAsState(
            target,
            tween(240, easing = HomeEasing),
            label = "navigation-selection",
        )
        Box(
            Modifier
                .offset(x = offset)
                .width(width)
                .fillMaxHeight()
                .background(palette.ink.copy(alpha = 0.075f), RoundedCornerShape(25.dp)),
        )
    }
}

@Composable
private fun HomeNavigationLabel(
    tab: HomeTab,
    selected: Boolean,
) {
    val palette = homePalette()
    val color by animateColorAsState(
        if (selected) palette.ink else palette.muted,
        tween(180, easing = HomeEasing),
        label = "navigation-label",
    )
    Column(
        Modifier.fillMaxWidth().padding(horizontal = 4.dp, vertical = 6.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(5.dp),
    ) {
        HomeNavigationIcon(tab, selected, color)
        Text(stringResource(tab.title), color = color, fontSize = 10.sp, lineHeight = 15.sp)
    }
}

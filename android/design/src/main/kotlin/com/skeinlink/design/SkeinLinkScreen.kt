package com.skeinlink.design

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp

@Composable
fun SkeinLinkScreen(
    modifier: Modifier = Modifier,
    camera: Boolean = false,
    content: @Composable BoxScope.() -> Unit,
) {
    SkeinLinkSystemBars(camera)
    Box(modifier.fillMaxSize()) {
        SkeinLinkBackdrop(Modifier.matchParentSize())
        content()
    }
}

@Composable
fun SkeinLinkCenteredColumn(
    modifier: Modifier = Modifier,
    safeDrawing: Boolean = true,
    verticalArrangement: androidx.compose.foundation.layout.Arrangement.Vertical =
        androidx.compose.foundation.layout.Arrangement.Center,
    content: @Composable androidx.compose.foundation.layout.ColumnScope.() -> Unit,
) {
    androidx.compose.foundation.layout.BoxWithConstraints(
        modifier.fillMaxSize().then(
            if (safeDrawing) Modifier.windowInsetsPadding(WindowInsets.safeDrawing) else Modifier,
        ),
    ) {
        androidx.compose.foundation.layout.Column(
            Modifier
                .verticalScroll(rememberScrollState())
                .heightIn(min = maxHeight)
                .padding(horizontal = 24.dp, vertical = 28.dp)
                .fillMaxWidth(),
            horizontalAlignment = androidx.compose.ui.Alignment.CenterHorizontally,
            verticalArrangement = verticalArrangement,
            content = content,
        )
    }
}

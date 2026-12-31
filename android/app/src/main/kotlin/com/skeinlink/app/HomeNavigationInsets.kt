package com.skeinlink.app

import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.ui.Modifier

internal fun Modifier.homeNavigationInsets(extendBackdrop: Boolean): Modifier =
    if (extendBackdrop) this else navigationBarsPadding()

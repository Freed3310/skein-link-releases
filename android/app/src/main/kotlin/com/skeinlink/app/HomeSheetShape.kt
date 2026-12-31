package com.skeinlink.app

import android.view.RoundedCorner
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.shape.AbsoluteRoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.unit.dp

@Composable
internal fun homeSheetShape(): AbsoluteRoundedCornerShape {
    val insets = LocalView.current.rootWindowInsets
    return with(LocalDensity.current) {
        val keyboardVisible = WindowInsets.ime.getBottom(this) > 0
        AbsoluteRoundedCornerShape(
            topLeft = 28.dp,
            topRight = 28.dp,
            bottomLeft =
                if (keyboardVisible) {
                    0.dp
                } else {
                    (
                        insets?.getRoundedCorner(RoundedCorner.POSITION_BOTTOM_LEFT)?.radius
                            ?: 0
                    ).toDp()
                },
            bottomRight =
                if (keyboardVisible) {
                    0.dp
                } else {
                    (
                        insets?.getRoundedCorner(RoundedCorner.POSITION_BOTTOM_RIGHT)?.radius
                            ?: 0
                    ).toDp()
                },
        )
    }
}

package com.skeinlink.design

import android.app.Activity
import android.graphics.drawable.ColorDrawable
import android.view.WindowInsetsController
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.platform.LocalView

@Composable
internal fun SkeinLinkSystemBars(camera: Boolean) {
    val view = LocalView.current
    val dark = LocalSkeinLinkDarkTheme.current
    val background = if (camera) Color.Black else skeinLinkPalette().middle
    DisposableEffect(view, dark, camera, background) {
        val window = (view.context as? Activity)?.window
        val controller = window?.insetsController
        val previous = controller?.systemBarsAppearance
        val previousBackground = window?.decorView?.background
        val mask =
            WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS or
                WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS
        controller?.setSystemBarsAppearance(if (dark || camera) 0 else mask, mask)
        window?.setBackgroundDrawable(ColorDrawable(background.toArgb()))
        onDispose {
            if (previous != null) controller.setSystemBarsAppearance(previous, mask)
            window?.setBackgroundDrawable(previousBackground)
        }
    }
}

package com.skeinlink.features.clipboard.ui

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.PathParser
import androidx.compose.ui.unit.dp

internal object ClipboardIcons {
    val Pin by lazy { outline("Pin", "m8 3 8 0-1 7 3 4H6l3-4Zm4 11v8") }
    val PinFilled by lazy {
        ImageVector
            .Builder("PinFilled", 24.dp, 24.dp, 24f, 24f)
            .addPath(
                pathData = PathParser().parsePathString("m8 3 8 0-1 7 3 4H6l3-4Z").toNodes(),
                fill = SolidColor(Color.White),
                stroke = SolidColor(Color.White),
                strokeLineWidth = 1.7f,
                strokeLineJoin = StrokeJoin.Round,
            ).addPath(
                pathData = PathParser().parsePathString("M12 14v8").toNodes(),
                stroke = SolidColor(Color.White),
                strokeLineWidth = 1.7f,
                strokeLineCap = StrokeCap.Round,
            ).build()
    }
    val Down by lazy { outline("Down", "m6 9 6 6 6-6") }
    val Up by lazy { outline("Up", "m6 15 6-6 6 6") }
    val Close by lazy { outline("Close", "m6 6 12 12M6 18 18 6") }
    val Search by lazy {
        outline("Search", "M4,10.5a6.5,6.5 0 1,0 13,0a6.5,6.5 0 1,0 -13,0", "m16 16 5 5")
    }
    val Image by lazy {
        outline(
            "Image",
            "M5,3H19a2,2 0 0 1 2,2V19a2,2 0 0 1 -2,2H5a2,2 0 0 1 -2,-2V5a2,2 0 0 1 2,-2Z",
            "m3 17 6-6 4 4 3-3 5 5",
            "M7,7h.1",
        )
    }
    val Clipboard by lazy {
        outline(
            "Clipboard",
            "M7,5H17a2,2 0 0 1 2,2V19a2,2 0 0 1 -2,2H7a2,2 0 0 1 -2,-2V7a2,2 0 0 1 2,-2Z",
            "M9 3h6v4H9ZM9 12h6m-6 4h4",
        )
    }

    private fun outline(
        name: String,
        vararg paths: String,
    ): ImageVector =
        ImageVector
            .Builder(name, 24.dp, 24.dp, 24f, 24f)
            .apply {
                paths.forEach { data ->
                    addPath(
                        pathData = PathParser().parsePathString(data).toNodes(),
                        fill = null,
                        stroke = SolidColor(Color.White),
                        strokeLineWidth = 1.7f,
                        strokeLineCap = StrokeCap.Round,
                        strokeLineJoin = StrokeJoin.Round,
                    )
                }
            }.build()
}

package com.skeinlink.design

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.PathParser
import androidx.compose.ui.unit.dp

object SkeinLinkIcons {
    val FindPhone by lazy {
        outline(
            "FindPhone",
            "M10 3h4a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2h-4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2Z",
            "M11 18h2M5 8a7 7 0 0 0 0 8m-3-11a12 12 0 0 0 0 14M19 8a7 7 0 0 1 0 8m3-11a12 12 0 0 1 0 14",
        )
    }
    val Nfc by lazy {
        outline(
            "Nfc",
            "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2Z",
            "M8 16V8h3v8h5V8h-2M8 12H6",
        )
    }
    val Back by lazy { outline("Back", "m15 5-7 7 7 7") }
    val Laptop by lazy {
        outline("Laptop", "M5 3h14a1 1 0 0 1 1 1v12H4V4a1 1 0 0 1 1-1ZM4 16l-2 4h20l-2-4")
    }
    val Document by lazy {
        outline(
            "Document",
            "M8 3H4a1 1 0 0 0-1 1v4m13-5h4a1 1 0 0 1 1 1v4M3 16v4a1 1 0 0 0 1 1h4m8 0h4a1 1 0 0 0 1-1v-4",
            "M8.5 6h7a1.5 1.5 0 0 1 1.5 1.5v9a1.5 1.5 0 0 1-1.5 1.5h-7A1.5 1.5 0 0 1 7 16.5v-9A1.5 1.5 0 0 1 8.5 6Z",
            "M10 10h4m-4 4h4",
        )
    }

    private fun outline(
        name: String,
        vararg paths: String,
    ): ImageVector {
        val builder = ImageVector.Builder(name, 24.dp, 24.dp, 24f, 24f)
        paths.forEach { path ->
            builder.addPath(
                pathData = PathParser().parsePathString(path).toNodes(),
                stroke =
                    androidx.compose.ui.graphics
                        .SolidColor(Color.Black),
                strokeLineWidth = 1.7f,
                strokeLineCap = StrokeCap.Round,
                strokeLineJoin = StrokeJoin.Round,
            )
        }
        return builder.build()
    }
}

package com.skeinlink.app

import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Settings
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.PathParser
import androidx.compose.ui.unit.dp

private const val FOLDER_BODY_PATH = "M3 7V5a1 1 0 0 1 1-1h6l2 3h8a1 1 0 0 1 1 1v11a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1Z"

internal object HomeIcons {
    val Back: ImageVector by lazy { outline("Back", "m15 5-7 7 7 7") }
    val Call: ImageVector by lazy {
        outline("Call", "m5 3 4 1 1 4-3 2a15 15 0 0 0 7 7l2-3 4 1 1 4-3 2C10 20 4 14 3 6Z")
    }
    val Sun: ImageVector by lazy {
        outline(
            "Sun",
            "M8,12a4,4 0 1,0 8,0a4,4 0 1,0 -8,0",
            "M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1 1m12 12 1 1M5 19l1-1M18 6l1-1",
        )
    }
    val Down: ImageVector by lazy { outline("Down", "m6 9 6 6 6-6") }
    val Check: ImageVector by lazy { outline("Check", "m5 12 4 4L19 6") }
    val Home: ImageVector by lazy { outline("Home", "m3 10 9-7 9 7v10a1 1 0 0 1-1 1h-5v-7H9v7H4a1 1 0 0 1-1-1Z") }
    val Clipboard: ImageVector by lazy {
        outline(
            "Clipboard",
            "M7,5H17a2,2 0 0 1 2,2V19a2,2 0 0 1 -2,2H7a2,2 0 0 1 -2,-2V7a2,2 0 0 1 2,-2Z",
            "M10,2H14a1,1 0 0 1 1,1V6a1,1 0 0 1 -1,1H10a1,1 0 0 1 -1,-1V3a1,1 0 0 1 1,-1Z",
            "M9 12h6m-6 4h4",
        )
    }
    val Folder: ImageVector by lazy {
        outline("Folder", "${FOLDER_BODY_PATH}m0 2h18")
    }
    val NavigationFolderBody: ImageVector by lazy { outline("NavigationFolderBody", FOLDER_BODY_PATH) }
    val NavigationFolderLip: ImageVector by lazy { outline("NavigationFolderLip", "M3 9h18") }
    private val morePaths =
        listOf(
            "M4.0,12.0a1.0,1.0 0 1,0 2.0,0a1.0,1.0 0 1,0 -2.0,0",
            "M11.0,12.0a1.0,1.0 0 1,0 2.0,0a1.0,1.0 0 1,0 -2.0,0",
            "M18.0,12.0a1.0,1.0 0 1,0 2.0,0a1.0,1.0 0 1,0 -2.0,0",
        )
    val More: ImageVector by lazy { outline("More", morePaths[0], morePaths[1], morePaths[2]) }
    val NavigationDots: List<ImageVector> by lazy {
        morePaths.mapIndexed { index, path -> outline("NavigationDot$index", path) }
    }
    val Settings: ImageVector get() = Icons.Outlined.Settings
    val File: ImageVector by lazy {
        outline("File", "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8Zm0 0v6h6M8 13h8m-8 4h6")
    }
    val Photo: ImageVector by lazy {
        outline(
            "Photo",
            "M5,3H19a2,2 0 0 1 2,2V19a2,2 0 0 1 -2,2H5a2,2 0 0 1 -2,-2V5a2,2 0 0 1 2,-2Z",
            "m3 17 6-6 4 4 3-3 5 5M7.5,7.5a1,1 0 1,0 2,0a1,1 0 1,0 -2,0",
        )
    }
    val Play: ImageVector by lazy { outline("Play", "m8 4 12 8-12 8Z") }
    val Pause: ImageVector by lazy { outline("Pause", "M8 4v16M16 4v16") }
    val Send: ImageVector by lazy { outline("Send", "M12 16V3m-5 5 5-5 5 5M5 13v7a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-7") }
    val Screen: ImageVector by lazy {
        outline(
            "Screen",
            "M4,3H20a2,2 0 0 1 2,2V15a2,2 0 0 1 -2,2H4a2,2 0 0 1 -2,-2V5a2,2 0 0 1 2,-2Z",
            "M8 21h8M12 17v4m-4-10 4-4 4 4m-4-4v7",
        )
    }
    val Tools: ImageVector by lazy {
        outline(
            "Tools",
            "M5,3H8a2,2 0 0 1 2,2V8a2,2 0 0 1 -2,2H5a2,2 0 0 1 -2,-2V5a2,2 0 0 1 2,-2Z",
            "M16,3H19a2,2 0 0 1 2,2V8a2,2 0 0 1 -2,2H16a2,2 0 0 1 -2,-2V5a2,2 0 0 1 2,-2Z",
            "M5,14H8a2,2 0 0 1 2,2V19a2,2 0 0 1 -2,2H5a2,2 0 0 1 -2,-2V16a2,2 0 0 1 2,-2Z",
            "M16,14H19a2,2 0 0 1 2,2V19a2,2 0 0 1 -2,2H16a2,2 0 0 1 -2,-2V16a2,2 0 0 1 2,-2Z",
        )
    }
    val Sync: ImageVector by lazy {
        outline(
            "Sync",
            "M20 10a8 8 0 0 0-14-4L3 9m0-5v5h5m-4 5a8 8 0 0 0 14 4l3-3m0 5v-5h-5",
        )
    }
    val Chevron: ImageVector by lazy { outline("Chevron", "m9 5 7 7-7 7") }
    val Arrow: ImageVector by lazy { outline("Arrow", "M5 19 19 5M8 5h11v11") }
    val Info: ImageVector by lazy {
        outline("Info", "M3.0,12.0a9.0,9.0 0 1,0 18.0,0a9.0,9.0 0 1,0 -18.0,0", "M12 11v6M12 7v.1")
    }
    val Close: ImageVector by lazy { outline("Close", "m6 6 12 12M6 18 18 6") }
    val Search: ImageVector by lazy {
        outline("Search", "M4.0,10.5a6.5,6.5 0 1,0 13.0,0a6.5,6.5 0 1,0 -13.0,0", "m16 16 5 5")
    }
    val Laptop: ImageVector by lazy {
        outline(
            "Laptop",
            "M6,3H18a2,2 0 0 1 2,2V14a2,2 0 0 1 -2,2H6a2,2 0 0 1 -2,-2V5a2,2 0 0 1 2,-2Z",
            "M2 20h20l-2-4H4Zm7-4h6",
        )
    }
    val Mic: ImageVector by lazy {
        outline(
            "Mic",
            "M12,2H12a3,3 0 0 1 3,3V12a3,3 0 0 1 -3,3H12a3,3 0 0 1 -3,-3V5a3,3 0 0 1 3,-3Z",
            "M5 10v2a7 7 0 0 0 14 0v-2M12 19v3m-4 0h8",
        )
    }
    val Control: ImageVector by lazy {
        outline(
            "Control",
            "M7,2H17a3,3 0 0 1 3,3V19a3,3 0 0 1 -3,3H7a3,3 0 0 1 -3,-3V5a3,3 0 0 1 3,-3Z",
            "M8.0,9.0a4.0,4.0 0 1,0 8.0,0a4.0,4.0 0 1,0 -8.0,0",
            "M12 5v8m-4-4h8m-2 9h1",
        )
    }
    val Wifi: ImageVector by lazy {
        outline(
            "Wifi",
            "M2 8a16 16 0 0 1 20 0M5 12a11 11 0 0 1 14 0m-10 4a5 5 0 0 1 6 0",
            "M11.5,20.0a0.5,0.5 0 1,0 1.0,0a0.5,0.5 0 1,0 -1.0,0",
        )
    }
    val OneTimeCode: ImageVector by lazy {
        outline("OneTimeCode", "M3 5h18v14H3z", "M7 12h2m2 0h2m2 0h2")
    }
    val Bell: ImageVector by lazy { outline("Bell", "M6 9a6 6 0 0 1 12 0v6l2 3H4l2-3Zm4 12h4") }
    val Calendar: ImageVector by lazy {
        outline(
            "Calendar",
            "M5,5H19a2,2 0 0 1 2,2V19a2,2 0 0 1 -2,2H5a2,2 0 0 1 -2,-2V7a2,2 0 0 1 2,-2Z",
            "M7 3v5m10-5v5M3 11h18m-14 4h2m3 0h2m3 0h1m-11 3h2m3 0h2",
        )
    }
    val Stop: ImageVector by lazy {
        outline(
            "Stop",
            "M8.0,6.0H16.0Q18.0,6.0 18.0,8.0V16.0Q18.0,18.0 16.0,18.0H8.0Q6.0,18.0 6.0,16.0V8.0Q6.0,6.0 8.0,6.0Z",
        )
    }
    val Phone: ImageVector by lazy {
        outline(
            "Phone",
            "M9,2H15a3,3 0 0 1 3,3V19a3,3 0 0 1 -3,3H9a3,3 0 0 1 -3,-3V5a3,3 0 0 1 3,-3Z",
            "M10 5h4M11 19h2",
        )
    }

    private fun outline(
        name: String,
        vararg paths: String,
    ): ImageVector =
        ImageVector
            .Builder(name, 24.dp, 24.dp, 24f, 24f)
            .apply {
                paths.forEach { path ->
                    addPath(
                        pathData = PathParser().parsePathString(path).toNodes(),
                        fill = null,
                        stroke =
                            androidx.compose.ui.graphics
                                .SolidColor(Color.White),
                        strokeLineWidth = 1.7f,
                        strokeLineCap = StrokeCap.Round,
                        strokeLineJoin = StrokeJoin.Round,
                    )
                }
            }.build()
}

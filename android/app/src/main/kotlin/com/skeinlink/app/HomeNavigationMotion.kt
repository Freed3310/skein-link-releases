package com.skeinlink.app

import kotlin.math.cos

internal object HomeNavigationMotion {
    const val DURATION_MILLIS = 780
    val Rest = HomeNavigationPose()

    private val homeY = floatArrayOf(0f, 0f, .08f, 1f, .23f, -10f / 3, .42f, 2f / 3, .59f, -1f / 3, .74f, 0f)
    private val homeXScale = floatArrayOf(0f, 1f, .08f, 1.12f, .23f, .96f, .42f, 1.04f, .74f, 1f)
    private val homeYScale = floatArrayOf(0f, 1f, .08f, .83f, .23f, 1.08f, .42f, .96f, .74f, 1f)
    private val clipboardY = floatArrayOf(0f, 0f, .17f, -11f / 3, .35f, .5f, .50f, -2f / 3, .72f, 0f)
    private val clipboardAngle = floatArrayOf(0f, 0f, .15f, 8f, .34f, -4f, .51f, 1.5f, .72f, 0f)
    private val lipY = floatArrayOf(0f, 0f, .18f, 2f, .35f, -2f / 3, .53f, 1f / 3, .72f, 0f)
    private val lipScale = floatArrayOf(0f, 1f, .18f, 1.06f, .35f, .98f, .72f, 1f)
    private val dotY = floatArrayOf(0f, 0f, .13f, -3f, .28f, .5f, .40f, 0f)

    fun sample(
        tab: HomeTab,
        elapsedMillis: Float,
    ): HomeNavigationPose {
        if (!elapsedMillis.isFinite() || elapsedMillis <= 0 || elapsedMillis >= DURATION_MILLIS) return Rest
        val time = elapsedMillis / 1_000f
        return when (tab) {
            HomeTab.HOME ->
                HomeNavigationPose(
                    offsetY = curve(time, homeY),
                    scaleX = curve(time, homeXScale),
                    scaleY = curve(time, homeYScale),
                )
            HomeTab.CLIPBOARD ->
                HomeNavigationPose(offsetY = curve(time, clipboardY), rotation = curve(time, clipboardAngle))
            HomeTab.FILES ->
                HomeNavigationPose(lipOffset = curve(time, lipY), lipScale = curve(time, lipScale))
            HomeTab.MORE ->
                HomeNavigationPose(dotOffsets = List(3) { curve(time - it * .085f, dotY) })
        }
    }

    private fun curve(
        time: Float,
        frames: FloatArray,
    ): Float {
        val right = (2 until frames.size step 2).firstOrNull { time <= frames[it] }
        return when {
            time <= frames[0] -> frames[1]
            right == null -> frames.last()
            else -> {
                val fraction = (time - frames[right - 2]) / (frames[right] - frames[right - 2])
                val easing = ((1 - cos(Math.PI * fraction)) / 2).toFloat()
                frames[right - 1] + (frames[right + 1] - frames[right - 1]) * easing
            }
        }
    }
}

internal data class HomeNavigationPose(
    val scaleX: Float = 1f,
    val scaleY: Float = 1f,
    val offsetY: Float = 0f,
    val rotation: Float = 0f,
    val lipOffset: Float = 0f,
    val lipScale: Float = 1f,
    val dotOffsets: List<Float> = listOf(0f, 0f, 0f),
)

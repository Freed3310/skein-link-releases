package com.skeinlink.app

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.drawable.AdaptiveIconDrawable
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.assertTrue
import org.junit.Test

class BrandIconRenderingTest {
    @Test
    fun manifestAndRoundIconsKeepTheEntireMarkAtSmallSystemSizes() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        assertTrue(context.applicationInfo.icon in listOf(R.mipmap.ic_launcher, R.mipmap.ic_launcher_round))
        for (edge in listOf(32, 48, 64, 96)) {
            val icon = context.packageManager.getApplicationIcon(context.packageName)
            assertTrue(icon is AdaptiveIconDrawable)
            val bitmap = Bitmap.createBitmap(edge, edge, Bitmap.Config.ARGB_8888)
            icon.setBounds(0, 0, edge, edge)
            icon.draw(Canvas(bitmap))
            val round = requireNotNull(context.getDrawable(R.mipmap.ic_launcher_round))
            val roundBitmap = Bitmap.createBitmap(edge, edge, Bitmap.Config.ARGB_8888)
            round.setBounds(0, 0, edge, edge)
            round.draw(Canvas(roundBitmap))
            assertTrue("Default and round icons differ at $edge px", bitmap.sameAs(roundBitmap))
            var colored = 0
            for (y in 0 until edge) {
                for (x in 0 until edge) {
                    val pixel = bitmap.getPixel(x, y)
                    if (Color.blue(pixel) > Color.red(pixel) + 20 && Color.alpha(pixel) > 128) {
                        colored++
                        assertTrue(
                            "Mark touches the mask edge at $edge px",
                            x > 0 && y > 0 && x < edge - 1 && y < edge - 1,
                        )
                    }
                }
            }
            assertTrue("Mark is absent at $edge px", colored > edge * edge / 20)
            bitmap.recycle()
            roundBitmap.recycle()
        }
    }
}

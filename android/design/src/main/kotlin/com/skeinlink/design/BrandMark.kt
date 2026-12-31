package com.skeinlink.design

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.FilterQuality
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.painter.BitmapPainter
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

private const val BRAND_SUPERSAMPLING = 4

@Composable
fun BrandMark(
    modifier: Modifier = Modifier,
    size: Dp = 40.dp,
) {
    val resources = LocalContext.current.resources
    val configuration = LocalConfiguration.current
    val pixels = with(LocalDensity.current) { size.roundToPx().coerceAtLeast(1) }
    val painter =
        remember(resources, configuration, pixels) {
            val renderedPixels = pixels * BRAND_SUPERSAMPLING
            val bitmap = Bitmap.createBitmap(renderedPixels, renderedPixels, Bitmap.Config.ARGB_8888)
            resources.getDrawable(R.drawable.skeinlink_brand_vector, null).apply {
                setBounds(0, 0, renderedPixels, renderedPixels)
                draw(Canvas(bitmap))
            }
            BitmapPainter(averageBrandSamples(bitmap, pixels).asImageBitmap(), filterQuality = FilterQuality.High)
        }
    Image(
        painter = painter,
        contentDescription = null,
        modifier = modifier.size(size),
        contentScale = ContentScale.Fit,
    )
}

private fun averageBrandSamples(
    source: Bitmap,
    edge: Int,
): Bitmap {
    val renderedEdge = source.width
    val input = IntArray(renderedEdge * renderedEdge)
    source.getPixels(input, 0, renderedEdge, 0, 0, renderedEdge, renderedEdge)
    val output = IntArray(edge * edge)
    for (index in output.indices) {
        val x = index % edge
        val y = index / edge
        var alpha = 0
        var red = 0
        var green = 0
        var blue = 0
        for (sampleY in 0 until BRAND_SUPERSAMPLING) {
            val row = (y * BRAND_SUPERSAMPLING + sampleY) * renderedEdge + x * BRAND_SUPERSAMPLING
            for (sampleX in 0 until BRAND_SUPERSAMPLING) {
                val color = input[row + sampleX]
                val coverage = Color.alpha(color)
                alpha += coverage
                red += Color.red(color) * coverage
                green += Color.green(color) * coverage
                blue += Color.blue(color) * coverage
            }
        }
        output[index] =
            if (alpha == 0) {
                Color.TRANSPARENT
            } else {
                Color.argb(
                    alpha / (BRAND_SUPERSAMPLING * BRAND_SUPERSAMPLING),
                    red / alpha,
                    green / alpha,
                    blue / alpha,
                )
            }
    }
    source.recycle()
    return Bitmap.createBitmap(output, edge, edge, Bitmap.Config.ARGB_8888)
}

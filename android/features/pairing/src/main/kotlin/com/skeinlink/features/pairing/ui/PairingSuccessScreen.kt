package com.skeinlink.features.pairing.ui

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skeinlink.design.SkeinLinkButton
import com.skeinlink.design.SkeinLinkCenteredColumn
import com.skeinlink.design.SkeinLinkEasing
import com.skeinlink.design.SkeinLinkGradientEnd
import com.skeinlink.design.SkeinLinkGradientStart
import com.skeinlink.design.SkeinLinkScreen
import com.skeinlink.features.pairing.R

@Composable
fun PairingSuccessScreen(
    deviceName: String,
    onContinue: () -> Unit,
) {
    SkeinLinkScreen {
        SkeinLinkCenteredColumn {
            SuccessCheckmark()
            Spacer(Modifier.height(28.dp))
            Text(
                stringResource(R.string.pairing_success_title, deviceName),
                style =
                    MaterialTheme.typography.headlineSmall.copy(
                        fontSize = 22.sp,
                        lineHeight = 28.sp,
                        fontWeight = FontWeight.Bold,
                    ),
                color = MaterialTheme.colorScheme.onSurface,
                textAlign = TextAlign.Center,
            )
            Spacer(Modifier.height(10.dp))
            Text(
                stringResource(R.string.pairing_success_body),
                style = MaterialTheme.typography.bodyLarge.copy(fontSize = 16.sp, lineHeight = 22.sp),
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                textAlign = TextAlign.Center,
            )
            Spacer(Modifier.height(36.dp))
            SkeinLinkButton(
                onClick = onContinue,
                modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
            ) {
                Text(
                    stringResource(R.string.pairing_success_done),
                    style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.SemiBold),
                )
            }
        }
    }
}

@Composable
private fun SuccessCheckmark() {
    var revealed by androidx.compose.runtime.remember { androidx.compose.runtime.mutableStateOf(false) }
    androidx.compose.runtime.LaunchedEffect(Unit) { revealed = true }
    val scale by androidx.compose.animation.core.animateFloatAsState(
        if (revealed) 1f else 0.88f,
        androidx.compose.animation.core
            .tween(320, easing = SkeinLinkEasing),
        label = "success-entry",
    )
    val ringBrush = Brush.linearGradient(listOf(SkeinLinkGradientStart, SkeinLinkGradientEnd))
    val glowBrush =
        Brush.radialGradient(
            listOf(SkeinLinkGradientStart.copy(alpha = 0.28f), SkeinLinkGradientEnd.copy(alpha = 0.12f)),
        )
    Surface(
        modifier =
            Modifier
                .size(96.dp)
                .graphicsLayer {
                    scaleX = scale
                    scaleY = scale
                }.clip(CircleShape)
                .background(glowBrush),
        color = Color.Transparent,
    ) {
        Canvas(modifier = Modifier.fillMaxSize().padding(2.dp)) {
            drawCircle(brush = ringBrush, style = Stroke(width = 2.dp.toPx()))

            val checkStroke = Stroke(width = 6.dp.toPx(), cap = StrokeCap.Round, join = StrokeJoin.Round)
            val w = size.width
            val h = size.height
            val path =
                Path().apply {
                    moveTo(w * 0.30f, h * 0.52f)
                    lineTo(w * 0.44f, h * 0.66f)
                    lineTo(w * 0.72f, h * 0.36f)
                }
            drawPath(path, brush = ringBrush, style = checkStroke)
        }
    }
}

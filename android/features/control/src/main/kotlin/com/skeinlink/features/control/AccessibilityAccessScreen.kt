package com.skeinlink.features.control

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skeinlink.design.SkeinLinkButton
import com.skeinlink.design.SkeinLinkCenteredColumn
import com.skeinlink.design.SkeinLinkColors
import com.skeinlink.design.SkeinLinkGradientEnd
import com.skeinlink.design.SkeinLinkGradientStart
import com.skeinlink.design.SkeinLinkScreen

private val AccessibilityGradient = Brush.linearGradient(listOf(SkeinLinkGradientStart, SkeinLinkGradientEnd))

@Composable
fun AccessibilityAccessScreen(
    onOpenSettings: () -> Unit,
    onDismiss: () -> Unit,
) {
    SkeinLinkScreen {
        SkeinLinkCenteredColumn(
            verticalArrangement = Arrangement.spacedBy(28.dp, Alignment.CenterVertically),
        ) {
            AccessibilityAccessIntro()
            AccessibilityAccessButtons(onOpenSettings, onDismiss)
        }
    }
}

@Composable
private fun AccessibilityAccessIntro() {
    Column(
        modifier = Modifier.fillMaxWidth(),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(20.dp),
    ) {
        Box(
            modifier =
                Modifier
                    .size(84.dp)
                    .background(MaterialTheme.colorScheme.surfaceContainerHigh, RoundedCornerShape(26.dp)),
            contentAlignment = Alignment.Center,
        ) {
            Canvas(modifier = Modifier.size(40.dp)) { drawAccessibilityGlyph() }
        }

        Text(
            stringResource(R.string.accessibility_access_title),
            style =
                MaterialTheme.typography.titleLarge.copy(
                    fontSize = 20.sp,
                    lineHeight = 25.sp,
                    fontWeight = FontWeight.Bold,
                ),
            color = MaterialTheme.colorScheme.onSurface,
            textAlign = TextAlign.Center,
        )
        Text(
            stringResource(R.string.accessibility_access_description, activePeerLabel()),
            style = MaterialTheme.typography.bodyLarge.copy(fontSize = 16.sp, lineHeight = 24.sp),
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            textAlign = TextAlign.Center,
        )

        Row(
            modifier =
                Modifier
                    .fillMaxWidth()
                    .background(MaterialTheme.colorScheme.surfaceContainer, RoundedCornerShape(16.dp))
                    .padding(16.dp),
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalAlignment = Alignment.Top,
        ) {
            val infoColor = MaterialTheme.colorScheme.onSurfaceVariant
            Canvas(modifier = Modifier.size(16.dp).padding(top = 2.dp)) {
                drawInfoGlyph(infoColor)
            }
            Text(
                stringResource(R.string.accessibility_access_optional_note, activePeerLabel()),
                modifier = Modifier.weight(1f),
                style = MaterialTheme.typography.bodySmall.copy(fontSize = 14.sp, lineHeight = 20.sp),
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

@Composable
private fun AccessibilityAccessButtons(
    onOpenSettings: () -> Unit,
    onDismiss: () -> Unit,
) {
    Column(
        modifier = Modifier.fillMaxWidth(),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        SkeinLinkButton(
            onClick = onOpenSettings,
            modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
        ) {
            Text(
                stringResource(R.string.accessibility_access_open_settings),
                style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.SemiBold),
            )
        }
        SkeinLinkButton(onClick = onDismiss, secondary = true, modifier = Modifier.fillMaxWidth()) {
            Text(
                stringResource(R.string.accessibility_access_dismiss),
                style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.SemiBold),
            )
        }
    }
}

@Composable
fun AccessibilityAlertBanner(
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val warnBg = SkeinLinkColors.WarningBackground
    val warnFg = SkeinLinkColors.WarningForeground
    Row(
        modifier =
            modifier
                .fillMaxWidth()
                .background(warnBg, RoundedCornerShape(16.dp))
                .clip(RoundedCornerShape(16.dp))
                .clickable(onClick = onClick)
                .padding(14.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalAlignment = Alignment.Top,
    ) {
        Canvas(modifier = Modifier.size(18.dp).padding(top = 1.dp)) { drawWarningGlyph(warnFg) }
        Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Text(
                stringResource(R.string.accessibility_alert_title),
                style = MaterialTheme.typography.bodyMedium,
                color = warnFg,
            )
            Text(
                stringResource(R.string.accessibility_alert_subtitle, activePeerLabel()),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        Canvas(modifier = Modifier.size(20.dp)) { drawChevronGlyph(warnFg) }
    }
}

private fun DrawScope.unitsToPx(units: Float) = units * (size.minDimension / 24f)

private fun DrawScope.point(
    x: Float,
    y: Float,
) = Offset(unitsToPx(x), unitsToPx(y))

private fun DrawScope.drawChevronGlyph(color: Color) {
    val chevron =
        Path().apply {
            moveTo(unitsToPx(8f), unitsToPx(5f))
            lineTo(unitsToPx(15f), unitsToPx(12f))
            lineTo(unitsToPx(8f), unitsToPx(19f))
        }
    drawPath(
        chevron,
        color = color,
        style = Stroke(width = unitsToPx(2f), cap = StrokeCap.Round, join = StrokeJoin.Round),
    )
}

private fun DrawScope.drawAccessibilityGlyph() {
    val strokeWidth = unitsToPx(1.8f)
    val roundStroke = Stroke(width = strokeWidth, cap = StrokeCap.Round)
    drawCircle(brush = AccessibilityGradient, radius = unitsToPx(2.2f), center = point(12f, 5.5f), style = roundStroke)

    val shoulders =
        Path().apply {
            moveTo(unitsToPx(4f), unitsToPx(9f))
            cubicTo(
                unitsToPx(7f),
                unitsToPx(10.3f),
                unitsToPx(9.5f),
                unitsToPx(10.8f),
                unitsToPx(12f),
                unitsToPx(10.8f),
            )
            cubicTo(unitsToPx(14.5f), unitsToPx(10.8f), unitsToPx(17f), unitsToPx(10.3f), unitsToPx(20f), unitsToPx(9f))
        }
    drawPath(shoulders, brush = AccessibilityGradient, style = roundStroke)

    drawLine(
        AccessibilityGradient,
        point(12f, 10.8f),
        point(12f, 14.5f),
        strokeWidth = strokeWidth,
        cap = StrokeCap.Round,
    )

    val legs =
        Path().apply {
            moveTo(unitsToPx(8f), unitsToPx(21f))
            lineTo(unitsToPx(10.2f), unitsToPx(14.5f))
            lineTo(unitsToPx(13.8f), unitsToPx(14.5f))
            lineTo(unitsToPx(16f), unitsToPx(21f))
        }
    drawPath(legs, brush = AccessibilityGradient, style = roundStroke)
}

private fun DrawScope.drawInfoGlyph(color: Color) {
    val strokeWidth = unitsToPx(2f)
    drawCircle(color = color, radius = unitsToPx(9f), center = point(12f, 12f), style = Stroke(strokeWidth))
    drawLine(color, point(12f, 16f), point(12f, 12f), strokeWidth = strokeWidth, cap = StrokeCap.Round)
    drawCircle(color = color, radius = unitsToPx(1f), center = point(12f, 8f))
}

private fun DrawScope.drawWarningGlyph(color: Color) {
    val strokeWidth = unitsToPx(2f)
    val triangle =
        Path().apply {
            moveTo(unitsToPx(10.3f), unitsToPx(3.6f))
            lineTo(unitsToPx(2.6f), unitsToPx(17f))
            cubicTo(unitsToPx(1.9f), unitsToPx(18.3f), unitsToPx(2.9f), unitsToPx(20f), unitsToPx(4.3f), unitsToPx(20f))
            lineTo(unitsToPx(19.7f), unitsToPx(20f))
            cubicTo(
                unitsToPx(21.1f),
                unitsToPx(20f),
                unitsToPx(22.1f),
                unitsToPx(18.3f),
                unitsToPx(21.4f),
                unitsToPx(17f),
            )
            lineTo(unitsToPx(13.7f), unitsToPx(3.6f))
            cubicTo(unitsToPx(13f), unitsToPx(2.3f), unitsToPx(11f), unitsToPx(2.3f), unitsToPx(10.3f), unitsToPx(3.6f))
            close()
        }
    val triangleStroke = Stroke(width = strokeWidth, join = StrokeJoin.Round, cap = StrokeCap.Round)
    drawPath(triangle, color = color, style = triangleStroke)
    drawLine(color, point(12f, 9f), point(12f, 13f), strokeWidth = strokeWidth, cap = StrokeCap.Round)
    drawCircle(color = color, radius = unitsToPx(1f), center = point(12f, 17f))
}

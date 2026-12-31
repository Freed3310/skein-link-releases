package com.skeinlink.features.pairing.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skeinlink.design.SkeinLinkButton
import com.skeinlink.design.SkeinLinkCenteredColumn
import com.skeinlink.design.SkeinLinkIcons
import com.skeinlink.design.SkeinLinkScreen
import com.skeinlink.features.pairing.R

@Composable
fun ConfirmCodeScreen(
    deviceName: String,
    code: String,
    onConfirm: () -> Unit,
    onReject: () -> Unit,
    additionalInfo: String? = null,
) {
    SkeinLinkScreen {
        SkeinLinkCenteredColumn {
            DeviceGlyph()
            Spacer(Modifier.height(16.dp))
            Text(
                deviceName,
                style =
                    MaterialTheme.typography.titleLarge.copy(
                        fontSize = 20.sp,
                        lineHeight = 24.sp,
                        fontWeight = FontWeight.Bold,
                    ),
                color = MaterialTheme.colorScheme.onSurface,
                textAlign = TextAlign.Center,
            )
            Spacer(Modifier.height(8.dp))
            Text(
                stringResource(R.string.pairing_confirm_body, deviceName),
                style = MaterialTheme.typography.bodyMedium.copy(fontSize = 15.sp, lineHeight = 21.sp),
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                textAlign = TextAlign.Center,
            )
            Spacer(Modifier.height(28.dp))
            CodeCells(code)
            Spacer(Modifier.height(28.dp))
            Text(
                stringResource(R.string.pairing_confirm_warning),
                style = MaterialTheme.typography.bodySmall.copy(fontSize = 14.sp, lineHeight = 20.sp),
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                textAlign = TextAlign.Center,
            )
            if (additionalInfo != null) {
                Spacer(Modifier.height(12.dp))
                Text(
                    additionalInfo,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    textAlign = TextAlign.Center,
                )
            }
            Spacer(Modifier.height(40.dp))
            ConfirmCodeActions(onReject = onReject, onConfirm = onConfirm)
        }
    }
}

@Composable
private fun ConfirmCodeActions(
    onReject: () -> Unit,
    onConfirm: () -> Unit,
) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        SkeinLinkButton(
            onClick = onReject,
            modifier = Modifier.weight(1f).heightIn(min = 48.dp),
            secondary = true,
        ) {
            Text(
                stringResource(R.string.pairing_confirm_mismatch),
                style = MaterialTheme.typography.labelLarge.copy(fontSize = 14.sp),
                textAlign = TextAlign.Center,
            )
        }
        SkeinLinkButton(
            onClick = onConfirm,
            modifier = Modifier.weight(1f).heightIn(min = 48.dp),
        ) {
            Text(
                stringResource(R.string.pairing_confirm_match),
                style = MaterialTheme.typography.labelLarge.copy(fontSize = 14.sp),
                textAlign = TextAlign.Center,
            )
        }
    }
}

@Composable
private fun CodeCells(code: String) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.CenterHorizontally),
    ) {
        repeat(6) { index -> CodeCell(code.getOrNull(index)?.toString().orEmpty(), Modifier.weight(1f)) }
    }
}

@Composable
private fun CodeCell(
    character: String,
    modifier: Modifier,
) {
    Surface(
        modifier = modifier.heightIn(min = 52.dp),
        color = MaterialTheme.colorScheme.surfaceContainerHigh,
        shape = RoundedCornerShape(12.dp),
    ) {
        Box(contentAlignment = Alignment.Center) {
            Text(
                text = character,
                style =
                    MaterialTheme.typography.headlineMedium.copy(
                        fontSize = 24.sp,
                        lineHeight = 28.sp,
                        fontWeight = FontWeight.Bold,
                    ),
                color = MaterialTheme.colorScheme.onSurface,
                textAlign = TextAlign.Center,
            )
        }
    }
}

@Composable
private fun DeviceGlyph() {
    androidx.compose.material3.Icon(
        SkeinLinkIcons.Laptop,
        null,
        Modifier.size(56.dp),
        tint = MaterialTheme.colorScheme.onSurface,
    )
}

package com.skeinlink.features.control

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.ScreenRotation
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.skeinlink.design.skeinLinkHeadingInset
import com.skeinlink.design.skeinLinkPalette

@Composable
internal fun MotionPointerPanel(embedded: Boolean) {
    val palette = skeinLinkPalette()
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(
            stringResource(R.string.mac_control_motion_title),
            modifier = Modifier.skeinLinkHeadingInset(),
            style = MaterialTheme.typography.titleMedium,
            color = palette.ink,
        )
        RemoteControlButtonSurface(
            modifier = Modifier.fillMaxWidth().height(if (embedded) 190.dp else 220.dp),
            enabled = true,
            selected = true,
        ) {
            Column(
                Modifier.padding(24.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Icon(Icons.Outlined.ScreenRotation, null, tint = palette.ink)
                Text(
                    stringResource(R.string.mac_control_motion_hint, activePeerLabel()),
                    style = MaterialTheme.typography.bodyMedium,
                    textAlign = TextAlign.Center,
                    color = palette.ink,
                )
            }
        }
    }
}

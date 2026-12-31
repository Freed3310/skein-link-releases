package com.skeinlink.features.mirror

import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import com.skeinlink.design.SkeinLinkIconButton

@Composable
internal fun MirrorQualityInfoButton(
    modifier: Modifier = Modifier,
    camera: Boolean = false,
) {
    var visible by rememberSaveable { mutableStateOf(false) }
    SkeinLinkIconButton(
        description = stringResource(R.string.mirror_quality_title),
        onClick = { visible = true },
        modifier = modifier,
        camera = camera,
    ) {
        Icon(
            painter = painterResource(R.drawable.ic_mirror_quality_info),
            contentDescription = null,
            tint = if (camera) Color.White else MaterialTheme.colorScheme.onSurface,
        )
    }
    if (visible) {
        AlertDialog(
            onDismissRequest = { visible = false },
            containerColor = MaterialTheme.colorScheme.surface,
            title = { Text(stringResource(R.string.mirror_quality_title)) },
            text = { Text(stringResource(R.string.mirror_internet_quality_notice)) },
            confirmButton = {
                TextButton(onClick = { visible = false }) { Text(stringResource(R.string.mirror_quality_close)) }
            },
        )
    }
}

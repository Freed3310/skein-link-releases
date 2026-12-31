package com.skeinlink.app

import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import com.skeinlink.features.files.FileTransferItem

@Composable
internal fun HomeFilePreview(
    transfer: FileTransferItem,
    modifier: Modifier,
    detail: Boolean = false,
) {
    val context = LocalContext.current.applicationContext
    val edge = if (detail) 640 else 128
    val preview by produceState<ImageBitmap?>(
        null,
        transfer.id,
        transfer.localUri,
        transfer.sourcePath,
        transfer.previewPath,
        transfer.state,
        edge,
    ) {
        value = HomeFilePreviewLoader.load(context, transfer, edge)?.asImageBitmap()
    }
    val opacity by animateFloatAsState(
        if (preview ==
            null
        ) {
            0f
        } else {
            1f
        },
        tween(240, easing = HomeEasing),
        label = "file-preview",
    )
    Box(
        modifier
            .clip(
                RoundedCornerShape(if (detail) 16.dp else 10.dp),
            ).background(MaterialTheme.colorScheme.surfaceContainer),
        Alignment.Center,
    ) {
        Icon(homeFileIcon(transfer), null, Modifier.size(if (detail) 38.dp else 23.dp))
        preview?.let {
            Image(
                it,
                null,
                Modifier.fillMaxSize().alpha(opacity),
                contentScale = if (detail) ContentScale.Fit else ContentScale.Crop,
            )
            if (transfer.mimeType.startsWith("video/")) {
                Icon(HomeIcons.Play, null, Modifier.size(22.dp).alpha(opacity), tint = Color.White)
            }
        }
    }
}

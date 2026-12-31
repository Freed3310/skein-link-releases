package com.skeinlink.app

import android.Manifest
import android.content.pm.PackageManager
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import com.skeinlink.design.SkeinLinkButton
import com.skeinlink.design.SkeinLinkGradientStart
import com.skeinlink.design.SkeinLinkIconButton
import com.skeinlink.design.SkeinLinkIcons
import com.skeinlink.design.SkeinLinkScreen
import com.skeinlink.design.SkeinLinkSegmentButton
import com.skeinlink.features.pairing.BarcodeScannerPreview
import com.skeinlink.features.pairing.ui.FlashToggleIcon

@Composable
internal fun RemoteScannerScreen(
    nfcAvailable: Boolean,
    onNfcModeChanged: (Boolean, Boolean) -> Unit,
    onCameraClosed: () -> Unit,
    onBack: () -> Unit,
    onBarcode: (String, String) -> Unit,
) {
    val context = androidx.compose.ui.platform.LocalContext.current
    var hasCameraPermission by remember {
        mutableStateOf(
            ContextCompat.checkSelfPermission(
                context,
                Manifest.permission.CAMERA,
            ) == PackageManager.PERMISSION_GRANTED,
        )
    }
    var torchEnabled by remember { mutableStateOf(false) }
    var nfcMode by remember { mutableStateOf(false) }
    val permissionLauncher =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
            hasCameraPermission = granted
        }
    BackHandler(onBack = onBack)

    val camera = !nfcMode && hasCameraPermission
    SkeinLinkScreen(camera = camera) {
        RemoteScannerBody(
            nfcMode,
            hasCameraPermission,
            torchEnabled,
            onCameraClosed,
            onBarcode,
            onRequestPermission = { permissionLauncher.launch(Manifest.permission.CAMERA) },
        )
        RemoteScannerTopBar(
            camera,
            nfcMode,
            torchEnabled,
            onBack,
            { torchEnabled = !torchEnabled },
            Modifier.align(Alignment.TopCenter),
        )
        RemoteScannerFooter(
            camera,
            nfcAvailable,
            nfcMode,
            onCamera = {
                nfcMode = false
                onNfcModeChanged(false, false)
            },
            onNfc = {
                if (!nfcMode) {
                    nfcMode = true
                    onNfcModeChanged(true, hasCameraPermission)
                }
            },
            modifier = Modifier.align(Alignment.BottomCenter),
        )
    }
}

@Composable
private fun androidx.compose.foundation.layout.BoxScope.RemoteScannerBody(
    nfcMode: Boolean,
    hasCameraPermission: Boolean,
    torchEnabled: Boolean,
    onCameraClosed: () -> Unit,
    onBarcode: (String, String) -> Unit,
    onRequestPermission: () -> Unit,
) {
    if (nfcMode) {
        Icon(
            SkeinLinkIcons.Nfc,
            contentDescription = null,
            tint = MaterialTheme.colorScheme.onSurface,
            modifier = Modifier.align(Alignment.Center).size(88.dp),
        )
    } else if (hasCameraPermission) {
        BarcodeScannerPreview(
            modifier = Modifier.fillMaxSize(),
            torchEnabled = torchEnabled,
            onCameraClosed = onCameraClosed,
            onBarcodeScanned = { scanned -> onBarcode(scanned.value, scanned.format) },
        )
        ScanFrame(Modifier.align(Alignment.Center).offset(y = (-24).dp))
    } else {
        Column(
            modifier =
                Modifier
                    .align(Alignment.Center)
                    .windowInsetsPadding(WindowInsets.safeDrawing)
                    .verticalScroll(rememberScrollState())
                    .padding(32.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Text(stringResource(R.string.remote_scan_camera_permission), textAlign = TextAlign.Center)
            SkeinLinkButton(onClick = { onRequestPermission() }) {
                Text(stringResource(R.string.remote_scan_allow_camera))
            }
        }
    }
}

@Composable
private fun RemoteScannerTopBar(
    camera: Boolean,
    nfcMode: Boolean,
    torchEnabled: Boolean,
    onBack: () -> Unit,
    onToggleTorch: () -> Unit,
    modifier: Modifier,
) {
    Row(
        modifier =
            modifier
                .fillMaxWidth()
                .statusBarsPadding()
                .padding(16.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        CircleButton(
            contentDescription = stringResource(R.string.remote_scan_close),
            onClick = onBack,
            camera = camera,
        ) {
            Icon(
                SkeinLinkIcons.Back,
                contentDescription = null,
            )
        }
        Text(
            stringResource(R.string.remote_scan_title, activePeerLabel()),
            modifier = Modifier.weight(1f),
            textAlign = TextAlign.Center,
            color = if (camera) Color.White else MaterialTheme.colorScheme.onSurface,
            style = MaterialTheme.typography.titleMedium,
        )
        if (!nfcMode) {
            CircleButton(
                contentDescription = stringResource(R.string.remote_scan_flash),
                onClick = onToggleTorch,
                camera = camera,
            ) {
                FlashToggleIcon(on = torchEnabled, camera = camera)
            }
        } else {
            Box(Modifier.size(48.dp))
        }
    }
}

@Composable
private fun RemoteScannerFooter(
    camera: Boolean,
    nfcAvailable: Boolean,
    nfcMode: Boolean,
    onCamera: () -> Unit,
    onNfc: () -> Unit,
    modifier: Modifier,
) {
    Column(
        modifier =
            modifier
                .windowInsetsPadding(WindowInsets.safeDrawing)
                .padding(horizontal = 24.dp, vertical = 24.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        if (nfcAvailable) {
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                SkeinLinkSegmentButton(
                    stringResource(R.string.remote_scan_camera_mode),
                    !nfcMode,
                    onClick = onCamera,
                    modifier = Modifier.weight(1f),
                    camera = camera,
                )
                SkeinLinkSegmentButton(
                    stringResource(R.string.remote_scan_nfc_mode),
                    nfcMode,
                    onClick = onNfc,
                    modifier = Modifier.weight(1f),
                    camera = camera,
                )
            }
        }
        Text(
            stringResource(if (nfcMode) R.string.remote_scan_nfc_hint else R.string.remote_scan_instruction),
            color = if (camera) Color.White else MaterialTheme.colorScheme.onSurfaceVariant,
            style = MaterialTheme.typography.bodyMedium,
            textAlign = TextAlign.Center,
        )
    }
}

@Composable
private fun CircleButton(
    contentDescription: String,
    onClick: () -> Unit,
    camera: Boolean,
    content: @Composable () -> Unit,
) {
    SkeinLinkIconButton(contentDescription, onClick, camera = camera, content = content)
}

@Composable
private fun ScanFrame(modifier: Modifier = Modifier) {
    Canvas(modifier.size(248.dp)) {
        drawRoundRect(
            color = SkeinLinkGradientStart.copy(alpha = 0.8f),
            topLeft = Offset(2.dp.toPx(), 2.dp.toPx()),
            size = Size(size.width - 4.dp.toPx(), size.height - 4.dp.toPx()),
            cornerRadius = CornerRadius(26.dp.toPx()),
            style = Stroke(width = 2.dp.toPx(), cap = StrokeCap.Round),
        )
    }
}

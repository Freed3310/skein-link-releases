package com.skeinlink.features.pairing.ui

import android.Manifest
import android.content.pm.PackageManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import com.skeinlink.design.SkeinLinkButton
import com.skeinlink.design.SkeinLinkGradientStart
import com.skeinlink.design.SkeinLinkIconButton
import com.skeinlink.design.SkeinLinkIcons
import com.skeinlink.design.SkeinLinkScreen
import com.skeinlink.features.pairing.QrScannerPreview
import com.skeinlink.features.pairing.R

private val ScanFrameSize = 240.dp
private val CornerLength = 28.dp
private val ScanAccent = SkeinLinkGradientStart

@Composable
fun ScanQrScreen(
    onBack: () -> Unit,
    onQrScanned: (ByteArray) -> Unit,
) {
    val context = LocalContext.current
    var hasCameraPermission by remember {
        mutableStateOf(
            ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) ==
                PackageManager.PERMISSION_GRANTED,
        )
    }
    var torchEnabled by remember { mutableStateOf(false) }
    val permissionLauncher =
        rememberLauncherForActivityResult(
            ActivityResultContracts.RequestPermission(),
        ) { granted -> hasCameraPermission = granted }

    val blePermissionLauncher =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {}
    LaunchedEffect(hasCameraPermission) {
        if (hasCameraPermission) {
            blePermissionLauncher.launch(
                arrayOf(Manifest.permission.BLUETOOTH_ADVERTISE, Manifest.permission.BLUETOOTH_CONNECT),
            )
        }
    }

    SkeinLinkScreen(camera = hasCameraPermission) {
        if (hasCameraPermission) {
            QrScannerPreview(
                modifier = Modifier.fillMaxSize(),
                torchEnabled = torchEnabled,
                onQrScanned = onQrScanned,
            )
            ScrimBottom(modifier = Modifier.align(Alignment.BottomCenter))
            Column(
                modifier =
                    Modifier
                        .align(Alignment.Center)
                        .windowInsetsPadding(WindowInsets.safeDrawing)
                        .verticalScroll(rememberScrollState())
                        .padding(vertical = 80.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(24.dp),
            ) {
                ScanFrame()
                Instructions()
            }
        } else {
            PermissionRationale(
                modifier = Modifier.align(Alignment.Center),
                onRequestPermission = { permissionLauncher.launch(Manifest.permission.CAMERA) },
            )
        }

        TopBar(
            onBack = onBack,
            torchEnabled = torchEnabled,
            onToggleTorch = { torchEnabled = !torchEnabled },
            camera = hasCameraPermission,
            modifier = Modifier.align(Alignment.TopCenter),
        )
    }
}

@Composable
private fun TopBar(
    onBack: () -> Unit,
    torchEnabled: Boolean,
    onToggleTorch: () -> Unit,
    camera: Boolean,
    modifier: Modifier = Modifier,
) {
    Row(
        modifier = modifier.fillMaxWidth().statusBarsPadding().padding(horizontal = 16.dp, vertical = 8.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        CircularTopBarButton(
            contentDescription = stringResource(R.string.pairing_scan_back),
            onClick = onBack,
            camera = camera,
        ) {
            Icon(SkeinLinkIcons.Back, contentDescription = null)
        }
        Text(
            stringResource(R.string.pairing_scan_title),
            modifier = Modifier.weight(1f),
            textAlign = TextAlign.Center,
            color = if (camera) Color.White else MaterialTheme.colorScheme.onSurface,
            style = MaterialTheme.typography.titleLarge.copy(fontSize = 18.sp),
        )
        CircularTopBarButton(
            contentDescription = stringResource(R.string.pairing_scan_flash),
            onClick = onToggleTorch,
            camera = camera,
        ) {
            FlashToggleIcon(on = torchEnabled, camera = camera)
        }
    }
}

@Composable
private fun CircularTopBarButton(
    contentDescription: String,
    onClick: () -> Unit,
    camera: Boolean,
    content: @Composable () -> Unit,
) {
    SkeinLinkIconButton(contentDescription, onClick, camera = camera, content = content)
}

@Composable
fun FlashToggleIcon(
    on: Boolean,
    camera: Boolean = true,
) {
    val ink = if (camera) Color.White else MaterialTheme.colorScheme.onSurface
    val color = if (on) ink else ink.copy(alpha = 0.7f)
    Canvas(modifier = Modifier.size(20.dp)) {
        val bolt =
            Path().apply {
                moveTo(size.width * 0.58f, 0f)
                lineTo(size.width * 0.18f, size.height * 0.58f)
                lineTo(size.width * 0.46f, size.height * 0.58f)
                lineTo(size.width * 0.38f, size.height)
                lineTo(size.width * 0.86f, size.height * 0.38f)
                lineTo(size.width * 0.54f, size.height * 0.38f)
                close()
            }
        if (on) {
            drawPath(bolt, color = color)
        } else {
            drawPath(bolt, color = color, style = Stroke(width = size.width * 0.08f, join = StrokeJoin.Round))
        }
    }
}

@Composable
private fun ScrimBottom(modifier: Modifier = Modifier) {
    Box(
        modifier
            .fillMaxWidth()
            .height(190.dp)
            .background(Brush.verticalGradient(listOf(Color.Transparent, Color.Black.copy(alpha = 0.7f)))),
    )
}

@Composable
private fun ScanFrame(modifier: Modifier = Modifier) {
    Canvas(modifier = modifier.size(ScanFrameSize)) {
        val corner = CornerLength.toPx()
        val stroke = Stroke(width = 3.dp.toPx(), cap = StrokeCap.Round, join = StrokeJoin.Round)

        fun corner(
            path: Path,
            x: Float,
            y: Float,
            dx: Int,
            dy: Int,
        ) {
            path.moveTo(x, y + corner * dy)
            path.lineTo(x, y)
            path.lineTo(x + corner * dx, y)
        }

        val path = Path()
        corner(path, 0f, 0f, 1, 1)
        corner(path, size.width, 0f, -1, 1)
        corner(path, 0f, size.height, 1, -1)
        corner(path, size.width, size.height, -1, -1)
        drawPath(path, color = ScanAccent, style = stroke)

        drawRoundRect(
            color = ScanAccent.copy(alpha = 0.8f),
            topLeft = Offset(14.dp.toPx(), size.height * 0.46f),
            size = Size(size.width - 28.dp.toPx(), 2.dp.toPx()),
            cornerRadius = CornerRadius(2.dp.toPx()),
        )
    }
}

@Composable
private fun Instructions(modifier: Modifier = Modifier) {
    Column(
        modifier = modifier.padding(horizontal = 32.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Text(
            stringResource(R.string.pairing_scan_instruction_title),
            color = Color.White,
            style = MaterialTheme.typography.titleMedium.copy(fontSize = 18.sp),
            textAlign = TextAlign.Center,
        )
        Text(
            stringResource(R.string.pairing_scan_instruction_body),
            color = Color.White.copy(alpha = 0.7f),
            style = MaterialTheme.typography.bodyMedium.copy(fontSize = 16.sp, lineHeight = 22.sp),
            textAlign = TextAlign.Center,
        )
    }
}

@Composable
private fun PermissionRationale(
    onRequestPermission: () -> Unit,
    modifier: Modifier = Modifier,
) {
    Column(
        modifier = modifier.padding(32.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Text(
            stringResource(R.string.pairing_camera_permission_rationale),
            color = MaterialTheme.colorScheme.onSurface,
            style = MaterialTheme.typography.bodyLarge.copy(fontSize = 17.sp, lineHeight = 25.sp),
            textAlign = TextAlign.Center,
        )
        SkeinLinkButton(
            onClick = onRequestPermission,
            modifier = Modifier.fillMaxWidth().heightIn(min = 56.dp),
        ) {
            Text(stringResource(R.string.pairing_camera_permission_grant))
        }
    }
}

package com.skeinlink.features.pairing

import android.util.Log
import androidx.annotation.OptIn
import androidx.camera.core.Camera
import androidx.camera.core.CameraSelector
import androidx.camera.core.CameraState
import androidx.camera.core.ExperimentalGetImage
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.Observer
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.google.mlkit.vision.barcode.BarcodeScanner
import com.google.mlkit.vision.barcode.BarcodeScannerOptions
import com.google.mlkit.vision.barcode.BarcodeScanning
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.common.InputImage
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

@Composable
fun QrScannerPreview(
    modifier: Modifier = Modifier,
    torchEnabled: Boolean = false,
    onQrScanned: (ByteArray) -> Unit,
) = BarcodeScannerPreview(
    modifier = modifier,
    torchEnabled = torchEnabled,
    barcodeFormats = intArrayOf(Barcode.FORMAT_QR_CODE),
    allowBinaryPayload = true,
    onBarcodeScanned = { scanned ->
        onQrScanned(scanned.rawBytes ?: scanned.value.toByteArray(Charsets.UTF_8))
    },
)

data class ScannedBarcode(
    val value: String,
    val format: String,
    val rawBytes: ByteArray?,
)

@Composable
fun BarcodeScannerPreview(
    modifier: Modifier = Modifier,
    torchEnabled: Boolean = false,
    barcodeFormats: IntArray = intArrayOf(Barcode.FORMAT_ALL_FORMATS),
    allowBinaryPayload: Boolean = false,
    onCameraClosed: (() -> Unit)? = null,
    onBarcodeScanned: (ScannedBarcode) -> Unit,
) {
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val hasEmitted = remember { AtomicBoolean(false) }
    val previewView = remember { PreviewView(context) }
    val analysisExecutor = remember { Executors.newSingleThreadExecutor() }
    var camera by remember { mutableStateOf<Camera?>(null) }
    val cameraClosedCallback by rememberUpdatedState(onCameraClosed)
    val scanner =
        remember(barcodeFormats.contentHashCode()) {
            val first = barcodeFormats.firstOrNull() ?: Barcode.FORMAT_ALL_FORMATS
            val remaining = barcodeFormats.drop(1).toIntArray()
            BarcodeScanning.getClient(
                BarcodeScannerOptions.Builder().setBarcodeFormats(first, *remaining).build(),
            )
        }

    DisposableEffect(lifecycleOwner) {
        val cameraProviderFuture = ProcessCameraProvider.getInstance(context)
        val disposed = AtomicBoolean(false)
        var boundCamera: Camera? = null
        cameraProviderFuture.addListener(
            {
                if (disposed.get()) return@addListener
                val cameraProvider = cameraProviderFuture.get()
                val preview =
                    Preview.Builder().build().also {
                        it.surfaceProvider = previewView.surfaceProvider
                    }
                val analysis =
                    ImageAnalysis
                        .Builder()
                        .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                        .build()
                        .also {
                            it.setAnalyzer(analysisExecutor) { proxy ->
                                analyzeFrame(
                                    imageProxy = proxy,
                                    scanner = scanner,
                                    hasEmitted = hasEmitted,
                                    allowBinaryPayload = allowBinaryPayload,
                                    onBarcodeScanned = onBarcodeScanned,
                                )
                            }
                        }

                cameraProvider.unbindAll()
                camera =
                    cameraProvider.bindToLifecycle(
                        lifecycleOwner,
                        CameraSelector.DEFAULT_BACK_CAMERA,
                        preview,
                        analysis,
                    )
                boundCamera = camera
            },
            ContextCompat.getMainExecutor(context),
        )

        onDispose {
            disposed.set(true)
            val releasedCamera = boundCamera
            if (cameraClosedCallback != null && releasedCamera != null) {
                val cameraState = releasedCamera.cameraInfo.cameraState
                val observer =
                    object : Observer<CameraState> {
                        override fun onChanged(value: CameraState) {
                            if (value.type == CameraState.Type.CLOSED) {
                                cameraState.removeObserver(this)
                                cameraClosedCallback?.invoke()
                            }
                        }
                    }
                cameraState.observe(lifecycleOwner, observer)
            }
            ProcessCameraProvider.getInstance(context).get().unbindAll()
            if (releasedCamera == null) cameraClosedCallback?.invoke()
            camera = null
            analysisExecutor.shutdown()
            scanner.close()
        }
    }

    LaunchedEffect(camera, torchEnabled) {
        camera?.cameraControl?.enableTorch(torchEnabled)
    }

    AndroidView(modifier = modifier.fillMaxSize(), factory = { previewView })
}

@OptIn(ExperimentalGetImage::class)
private fun analyzeFrame(
    imageProxy: ImageProxy,
    scanner: BarcodeScanner,
    hasEmitted: AtomicBoolean,
    allowBinaryPayload: Boolean,
    onBarcodeScanned: (ScannedBarcode) -> Unit,
) {
    val mediaImage = imageProxy.image
    if (mediaImage == null || hasEmitted.get()) {
        imageProxy.close()
        return
    }
    val inputImage = InputImage.fromMediaImage(mediaImage, imageProxy.imageInfo.rotationDegrees)
    scanner
        .process(inputImage)
        .addOnSuccessListener { barcodes ->
            val barcode =
                barcodes.firstOrNull {
                    hasUsableBarcodePayload(
                        rawValue = it.rawValue,
                        rawBytes = it.rawBytes,
                        allowBinaryPayload = allowBinaryPayload,
                    )
                }
            if (barcode != null && hasEmitted.compareAndSet(false, true)) {
                Log.d(
                    TAG,
                    "Barcode detected: format=${barcode.format.wireName()}, " +
                        "text=${!barcode.rawValue.isNullOrEmpty()}, bytes=${barcode.rawBytes?.size ?: 0}",
                )
                onBarcodeScanned(
                    ScannedBarcode(
                        value = barcode.rawValue.orEmpty(),
                        format = barcode.format.wireName(),
                        rawBytes = barcode.rawBytes,
                    ),
                )
            }
        }.addOnFailureListener { error ->
            Log.w(TAG, "Barcode analysis failed", error)
        }.addOnCompleteListener { imageProxy.close() }
}

internal fun hasUsableBarcodePayload(
    rawValue: String?,
    rawBytes: ByteArray?,
    allowBinaryPayload: Boolean,
): Boolean = !rawValue.isNullOrEmpty() || (allowBinaryPayload && rawBytes != null && rawBytes.isNotEmpty())

private fun Int.wireName(): String =
    when (this) {
        Barcode.FORMAT_QR_CODE -> "QR_CODE"
        Barcode.FORMAT_AZTEC -> "AZTEC"
        Barcode.FORMAT_DATA_MATRIX -> "DATA_MATRIX"
        Barcode.FORMAT_PDF417 -> "PDF417"
        Barcode.FORMAT_CODE_128 -> "CODE_128"
        Barcode.FORMAT_CODE_39 -> "CODE_39"
        Barcode.FORMAT_CODE_93 -> "CODE_93"
        Barcode.FORMAT_CODABAR -> "CODABAR"
        Barcode.FORMAT_EAN_13 -> "EAN_13"
        Barcode.FORMAT_EAN_8 -> "EAN_8"
        Barcode.FORMAT_ITF -> "ITF"
        Barcode.FORMAT_UPC_A -> "UPC_A"
        Barcode.FORMAT_UPC_E -> "UPC_E"
        else -> "BARCODE"
    }

private const val TAG = "SkeinLinkQrScanner"

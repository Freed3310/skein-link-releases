package com.skeinlink.app

import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.pdf.PdfDocument
import android.net.Uri
import androidx.test.platform.app.InstrumentationRegistry
import com.skeinlink.features.files.FileTransferDirection
import com.skeinlink.features.files.FileTransferItem
import com.skeinlink.features.files.FileTransferState
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.util.UUID

class HomeFilePreviewLoaderTest {
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext

    @Test
    fun imageIsBoundedAndCachedIncludingJpegVideoPreview() =
        runBlocking {
            val file = context.cacheDir.resolve("preview-${UUID.randomUUID()}.jpg")
            try {
                val bitmap = Bitmap.createBitmap(1600, 900, Bitmap.Config.ARGB_8888)
                bitmap.eraseColor(Color.CYAN)
                file.outputStream().use { bitmap.compress(Bitmap.CompressFormat.JPEG, 90, it) }
                bitmap.recycle()
                val transfer = item(file, "video/mp4").copy(previewPath = file.path)
                val preview = HomeFilePreviewLoader.load(context, transfer, 128)
                assertNotNull(preview)
                assertTrue(maxOf(requireNotNull(preview).width, preview.height) <= 128)
                assertSame(preview, HomeFilePreviewLoader.load(context, transfer, 128))
            } finally {
                file.delete()
            }
        }

    @Test
    fun pdfFirstPageKeepsAspectRatioAndPartialIncomingIsNotRead() =
        runBlocking {
            val file = context.cacheDir.resolve("preview-${UUID.randomUUID()}.pdf")
            try {
                val pdf = PdfDocument()
                val page = pdf.startPage(PdfDocument.PageInfo.Builder(200, 400, 1).create())
                page.canvas.drawColor(Color.WHITE)
                pdf.finishPage(page)
                file.outputStream().use { pdf.writeTo(it) }
                pdf.close()
                val transfer = item(file, "application/pdf")
                val preview = requireNotNull(HomeFilePreviewLoader.load(context, transfer, 128))
                assertEquals(64, preview.width)
                assertEquals(128, preview.height)
                assertNull(
                    HomeFilePreviewLoader.load(context, transfer.copy(state = FileTransferState.IN_PROGRESS), 128),
                )
            } finally {
                file.delete()
            }
        }

    @Test
    fun unavailableAndUnsupportedSourcesReturnNoPreview() =
        runBlocking {
            val file = context.cacheDir.resolve("preview-${UUID.randomUUID()}.txt")
            try {
                file.writeText("unsupported document")
                assertNull(HomeFilePreviewLoader.load(context, item(file, "text/plain"), 128))
                assertNull(
                    HomeFilePreviewLoader.load(
                        context,
                        item(file, "image/png").copy(localUri = "https://example.com/image.png"),
                        128,
                    ),
                )
            } finally {
                file.delete()
            }
        }

    private fun item(
        file: File,
        mime: String,
    ) = FileTransferItem(
        id = UUID.randomUUID().toString(),
        fileName = file.name,
        mimeType = mime,
        sizeBytes = file.length(),
        direction = FileTransferDirection.RECEIVED,
        peerName = "Preview test",
        progress = 1f,
        state = FileTransferState.COMPLETED,
        timestamp = System.currentTimeMillis(),
        localUri = Uri.fromFile(file).toString(),
    )
}

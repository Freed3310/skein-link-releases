package com.skeinlink.app

import android.graphics.Color
import android.graphics.pdf.PdfDocument
import android.graphics.pdf.PdfRenderer
import android.net.Uri
import android.os.ParcelFileDescriptor
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.UUID

class DocumentPdfExportTest {
    @Test
    fun retainsAllPagesWithoutChangingPdfBytes() =
        runBlocking {
            val context = InstrumentationRegistry.getInstrumentation().targetContext
            val requestId = UUID.randomUUID().toString()
            val target = requireNotNull(documentScanFile(context, requestId))
            val source = context.cacheDir.resolve("pdf-import-test-${UUID.randomUUID()}.pdf")
            try {
                val document = PdfDocument()
                try {
                    repeat(2) { index ->
                        val page = document.startPage(PdfDocument.PageInfo.Builder(120, 180, index + 1).create())
                        page.canvas.drawColor(if (index == 0) Color.WHITE else Color.LTGRAY)
                        document.finishPage(page)
                    }
                    source.outputStream().use { document.writeTo(it) }
                } finally {
                    document.close()
                }
                copyDocumentPdf(context, Uri.fromFile(source), requestId)
                assertArrayEquals(source.readBytes(), target.readBytes())
                PdfRenderer(ParcelFileDescriptor.open(target, ParcelFileDescriptor.MODE_READ_ONLY)).use { pdf ->
                    assertEquals(2, pdf.pageCount)
                }
                assertFalse(context.cacheDir.resolve("document-scans/Scan-$requestId.pdf.partial").exists())
            } finally {
                source.delete()
                target.delete()
            }
        }

    @Test
    fun rejectsInvalidPdfWithoutPublishingOrLeavingPartialFile() =
        runBlocking {
            val context = InstrumentationRegistry.getInstrumentation().targetContext
            val requestId = UUID.randomUUID().toString()
            val target = requireNotNull(documentScanFile(context, requestId))
            val source = context.cacheDir.resolve("pdf-import-invalid-${UUID.randomUUID()}.pdf")
            try {
                source.writeText("This is not a PDF")
                assertTrue(runCatching { copyDocumentPdf(context, Uri.fromFile(source), requestId) }.isFailure)
                assertFalse(target.exists())
                assertFalse(context.cacheDir.resolve("document-scans/Scan-$requestId.pdf.partial").exists())
            } finally {
                source.delete()
                target.delete()
            }
        }
}

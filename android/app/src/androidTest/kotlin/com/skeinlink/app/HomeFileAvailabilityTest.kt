package com.skeinlink.app

import android.net.Uri
import androidx.core.content.FileProvider
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.UUID

class HomeFileAvailabilityTest {
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext

    @Test
    fun retainedContentUriBecomesUnavailableAfterDeletion() =
        runBlocking {
            val file =
                context.filesDir
                    .resolve("file-transfer-sources")
                    .apply {
                        mkdirs()
                    }.resolve("availability-${UUID.randomUUID()}.txt")
            try {
                file.writeText("Skein Link availability test")
                val uri = FileProvider.getUriForFile(context, "${context.packageName}.transfer-files", file)
                assertTrue(homeFileIsAvailable(context, uri.toString()))
                assertTrue(file.delete())
                assertFalse(homeFileIsAvailable(context, uri.toString()))
            } finally {
                file.delete()
            }
        }

    @Test
    fun emptyReadableFileIsAvailableButMissingFileAndDirectoryAreNot() =
        runBlocking {
            val file =
                context.filesDir
                    .resolve("file-transfer-sources")
                    .apply {
                        mkdirs()
                    }.resolve("availability-${UUID.randomUUID()}.txt")
            try {
                file.writeBytes(byteArrayOf())
                assertTrue(homeFileIsAvailable(context, Uri.fromFile(file).toString()))
                assertTrue(file.delete())
                assertFalse(homeFileIsAvailable(context, Uri.fromFile(file).toString()))
                assertFalse(homeFileIsAvailable(context, Uri.fromFile(context.filesDir).toString()))
            } finally {
                file.delete()
            }
        }

    @Test
    fun noUriOrPermissionOrLocalSourceMeansUnavailable() =
        runBlocking {
            assertFalse(homeFileIsAvailable(context, null))
            assertFalse(homeFileIsAvailable(context, "https://example.com/file.pdf"))
            assertFalse(homeFileIsAvailable(context, "content://unavailable.skein.test/missing"))
        }
}

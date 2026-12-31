package com.skeinlink.features.files

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Color
import com.skeinlink.core.protocol.Message
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class FileThumbnailGenerationTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun `real JPEG previews retain requested dimensions and file changes replace cached image`() {
        val file = temporary.newFile("photo.png")

        fun write(color: Int) {
            val bitmap = Bitmap.createBitmap(800, 400, Bitmap.Config.ARGB_8888)
            bitmap.eraseColor(color)
            file.outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }
            bitmap.recycle()
        }
        write(Color.RED)
        val operations =
            AndroidFileOperations(
                { true },
                { Result.success(BrowserFile(file, file.name, "image/png", file.length())) },
                { file },
                FileThumbnailCache(),
            )
        val request = Message.StorageThumbnailRequest("first", "entry", 256)
        val response = operations.thumbnail(request)
        assertNull(response.error)
        assertEquals("image/jpeg", response.mimeType)
        val image = BitmapFactory.decodeByteArray(response.imageData, 0, response.imageData.size)
        assertNotNull(image)
        assertEquals(256, image.width)
        assertEquals(128, image.height)
        assertTrue(Color.red(image.getPixel(100, 50)) > 240)
        image.recycle()
        assertArrayEquals(response.imageData, operations.thumbnail(request.copy(requestId = "second")).imageData)
        write(Color.BLUE)
        val changed = operations.thumbnail(request.copy(requestId = "third"))
        assertNull(changed.error)
        assertEquals("third", changed.requestId)
        val blue = BitmapFactory.decodeByteArray(changed.imageData, 0, changed.imageData.size)
        assertTrue(Color.blue(blue.getPixel(100, 50)) > 240)
        blue.recycle()
    }

    @Test
    fun `three passes over 24 real photos encode only 24 JPEG previews`() {
        val bitmap = Bitmap.createBitmap(400, 800, Bitmap.Config.ARGB_8888)
        bitmap.eraseColor(Color.MAGENTA)
        val original = temporary.newFile("original.png")
        original.outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }
        bitmap.recycle()
        val sources =
            List(24) { index ->
                temporary.newFile("photo-$index.png").also { original.copyTo(it, overwrite = true) }
            }
        val cache = FileThumbnailCache()
        var encodes = 0
        repeat(3) {
            sources.forEachIndexed { index, source ->
                val resolve = { BrowserFile(source, source.name, "image/png", source.length()) }
                val bytes =
                    cache.load("entry-$index", 256, resolve) { _, edge ->
                        encodes++
                        val encoder =
                            AndroidFileOperations(
                                { true },
                                { Result.success(resolve()) },
                                { source },
                                FileThumbnailCache(0),
                            )
                        val result = encoder.thumbnail(Message.StorageThumbnailRequest("encode", "entry-$index", edge))
                        assertNull(result.error)
                        result.imageData
                    }
                assertTrue(bytes.isNotEmpty())
            }
        }
        assertEquals(24, encodes)
    }
}

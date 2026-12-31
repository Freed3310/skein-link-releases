package com.skeinlink.features.files

import com.skeinlink.core.protocol.Message
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.nio.file.Files
import java.nio.file.attribute.FileTime
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

class FileThumbnailCacheTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun `repeat requests reuse bytes but keep their own response identifiers`() {
        val file = temporary.newFile().apply { writeText("first") }
        val count = AtomicInteger()
        val cache = FileThumbnailCache()
        val operations =
            AndroidFileOperations(
                { true },
                { Result.success(BrowserFile(file, file.name, "image/png", file.length())) },
                { file },
                cache,
            ) { _, _ ->
                count.incrementAndGet()
                byteArrayOf(1, 2)
            }
        val first = operations.thumbnail(Message.StorageThumbnailRequest("one", "entry", 256))
        val second = operations.thumbnail(Message.StorageThumbnailRequest("two", "entry", 256))
        assertEquals("one", first.requestId)
        assertEquals("two", second.requestId)
        assertArrayEquals(first.imageData, second.imageData)
        assertEquals(1, count.get())
    }

    @Test
    fun `permission revocation deletion version and requested edge invalidate reuse`() {
        val file = temporary.newFile().apply { writeText("first") }
        var permitted = true
        val count = AtomicInteger()
        val operations =
            AndroidFileOperations(
                { true },
                {
                    runCatching {
                        check(permitted) { "permission_required" }
                        BrowserFile(file, file.name, "image/png", file.length())
                    }
                },
                { file },
                FileThumbnailCache(),
            ) { _, _ ->
                count.incrementAndGet()
                byteArrayOf(7)
            }

        fun request(edge: Int = 256) = operations.thumbnail(Message.StorageThumbnailRequest("request", "entry", edge))
        assertNull(request().error)
        assertNull(request(128).error)
        assertNull(request().error)
        assertEquals(2, count.get())
        file.writeText("other")
        Files.setLastModifiedTime(file.toPath(), FileTime.from(123456789, TimeUnit.NANOSECONDS))
        assertNull(request().error)
        assertEquals(3, count.get())
        permitted = false
        assertEquals("permission_required", request().error)
        permitted = true
        assertNull(request().error)
        assertEquals(4, count.get())
        assertTrue(file.delete())
        assertNotNull(request().error)
        assertEquals(4, count.get())
    }

    @Test
    fun `concurrent duplicates decode once and clearing during decode prevents late cache write`() {
        val file = temporary.newFile().apply { writeText("image") }
        val cache = FileThumbnailCache()
        val count = AtomicInteger()
        val entered = CountDownLatch(1)
        val release = CountDownLatch(1)
        val executor = Executors.newFixedThreadPool(2)

        fun load() =
            cache.load("entry", 256, { BrowserFile(file, file.name, "image/png", file.length()) }) { _, _ ->
                count.incrementAndGet()
                entered.countDown()
                assertTrue(release.await(5, TimeUnit.SECONDS))
                byteArrayOf(1)
            }
        try {
            val first = executor.submit<ByteArray> { load() }
            assertTrue(entered.await(5, TimeUnit.SECONDS))
            val second = executor.submit<ByteArray> { load() }
            release.countDown()
            assertArrayEquals(first.get(5, TimeUnit.SECONDS), second.get(5, TimeUnit.SECONDS))
            assertEquals(1, count.get())
            cache.clear()
            cache.load("entry", 256, { BrowserFile(file, file.name, "image/png", file.length()) }) { _, _ ->
                cache.clear()
                byteArrayOf(2)
            }
            assertArrayEquals(byteArrayOf(1), load())
            assertEquals(2, count.get())
        } finally {
            release.countDown()
            executor.shutdownNow()
        }
    }

    @Test
    fun `byte budget evicts oldest preview and decode failures are not cached`() {
        val file = temporary.newFile().apply { writeText("data") }
        val cache = FileThumbnailCache(4)
        var count = 0

        fun load(id: String) =
            cache.load(id, 256, { BrowserFile(file, file.name, "image/png", file.length()) }) { _, _ ->
                count++
                byteArrayOf(1, 2, 3)
            }
        load("first")
        load("second")
        load("first")
        assertEquals(3, count)
        runCatching {
            cache.load(
                "failure",
                256,
                { BrowserFile(file, file.name, "image/png", file.length()) },
            ) { _, _ -> error("decode") }
        }
        assertArrayEquals(byteArrayOf(1, 2, 3), load("failure"))
        assertEquals(4, count)
    }

    @Test
    fun `file modified during generation is not cached or returned`() {
        val file = temporary.newFile().apply { writeText("data") }
        val operations =
            AndroidFileOperations(
                { true },
                { Result.success(BrowserFile(file, file.name, "image/png", file.length())) },
                { file },
                FileThumbnailCache(),
            ) { _, _ ->
                file.appendText("changed")
                byteArrayOf(1)
            }
        val response = operations.thumbnail(Message.StorageThumbnailRequest("own-id", "entry", 256))
        assertEquals("own-id", response.requestId)
        assertEquals("preview_unavailable", response.error)
        assertTrue(response.imageData.isEmpty())
    }
}

package com.skeinlink.features.clipboard.ui

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.os.Looper
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotSame
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import java.io.ByteArrayOutputStream
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class ClipboardThumbnailLoaderTest {
    @Test
    fun `decodes off main and reuses equal bytes after Room emits a new array`() =
        runBlocking {
            val calls = AtomicInteger()
            val loader =
                ClipboardThumbnailLoader { bytes ->
                    assertTrue(Looper.myLooper() != Looper.getMainLooper())
                    calls.incrementAndGet()
                    BitmapFactory.decodeByteArray(bytes, 0, bytes.size)
                }
            try {
                val bytes = png()
                val first = requireNotNull(loader.load("row", bytes))
                assertSame(first, loader.peek("row", bytes.copyOf()))
                assertSame(first, loader.load("row", bytes.copyOf()))
                assertEquals(1, calls.get())
            } finally {
                loader.close()
            }
        }

    @Test
    fun `content hash collision cannot return an old thumbnail`() =
        runBlocking {
            val first = byteArrayOf(0, 31)
            val second = byteArrayOf(1, 0)
            assertEquals(first.contentHashCode(), second.contentHashCode())
            val loader = ClipboardThumbnailLoader { bitmap() }
            try {
                val old = loader.load("row", first)
                assertNull(loader.peek("row", second))
                val updated = loader.load("row", second)
                assertNotSame(old, updated)
                assertSame(updated, loader.peek("row", second))
            } finally {
                loader.close()
            }
        }

    @Test
    fun `LRU evicts by allocated bytes without recycling a displayed bitmap`() =
        runBlocking {
            val bytes = byteArrayOf(1)
            val cost = 128 + bytes.size + bitmap().allocationByteCount
            val loader = ClipboardThumbnailLoader(maxBytes = cost * 2, decode = { bitmap() })
            try {
                val old = requireNotNull(loader.load("old", bytes))
                val retained = loader.load("retained", bytes)
                loader.peek("retained", bytes)
                loader.load("new", bytes)
                assertNull(loader.peek("old", bytes))
                assertSame(retained, loader.peek("retained", bytes))
                assertFalse(old.isRecycled)
                loader.close()
                assertNull(loader.peek("retained", bytes))
                assertFalse(requireNotNull(retained).isRecycled)
            } finally {
                loader.close()
            }
        }

    @Test
    fun `oversized entry is returned but cannot exceed cache budget`() =
        runBlocking {
            val calls = AtomicInteger()
            val loader =
                ClipboardThumbnailLoader(maxBytes = 128, decode = {
                    calls.incrementAndGet()
                    bitmap()
                })
            try {
                assertTrue(loader.load("row", byteArrayOf(1)) != null)
                assertNull(loader.peek("row", byteArrayOf(1)))
                loader.load("row", byteArrayOf(1))
                assertEquals(2, calls.get())
            } finally {
                loader.close()
            }
        }

    @Test
    fun `invalid preview is cached until its exact bytes change`() =
        runBlocking {
            val calls = AtomicInteger()
            val loader =
                ClipboardThumbnailLoader {
                    calls.incrementAndGet()
                    null
                }
            try {
                repeat(3) { assertNull(loader.load("row", byteArrayOf(1))) }
                assertEquals(1, calls.get())
                assertNull(loader.load("row", byteArrayOf(2)))
                assertEquals(2, calls.get())
            } finally {
                loader.close()
            }
        }

    @Test
    fun `concurrent requests for one row share a single decode`() =
        runBlocking {
            val calls = AtomicInteger()
            val loader =
                ClipboardThumbnailLoader {
                    calls.incrementAndGet()
                    bitmap()
                }
            try {
                val results = List(12) { async { loader.load("same", byteArrayOf(1)) } }.awaitAll()
                results.forEach { assertSame(results.first(), it) }
                assertEquals(1, calls.get())
            } finally {
                loader.close()
            }
        }

    @Test
    fun `at most two different previews decode concurrently`() =
        runBlocking {
            val started = CountDownLatch(2)
            val release = CountDownLatch(1)
            val active = AtomicInteger()
            val peak = AtomicInteger()
            val loader =
                ClipboardThumbnailLoader {
                    val running = active.incrementAndGet()
                    peak.updateAndGet { maxOf(it, running) }
                    started.countDown()
                    try {
                        assertTrue(release.await(5, TimeUnit.SECONDS))
                        bitmap()
                    } finally {
                        active.decrementAndGet()
                    }
                }
            try {
                val tasks =
                    List(8) { index ->
                        async(kotlinx.coroutines.Dispatchers.Default) {
                            loader.load("row-$index", byteArrayOf(1))
                        }
                    }
                assertTrue(started.await(5, TimeUnit.SECONDS))
                assertEquals(2, active.get())
                release.countDown()
                tasks.awaitAll()
                assertEquals(2, peak.get())
            } finally {
                release.countDown()
                loader.close()
            }
        }

    @Test
    fun `cancelled decode is not published and releases its worker`() =
        runBlocking {
            val started = CountDownLatch(1)
            val release = CountDownLatch(1)
            val calls = AtomicInteger()
            val loader =
                ClipboardThumbnailLoader {
                    calls.incrementAndGet()
                    started.countDown()
                    assertTrue(release.await(5, TimeUnit.SECONDS))
                    bitmap()
                }
            try {
                val task = async(kotlinx.coroutines.Dispatchers.Default) { loader.load("row", byteArrayOf(1)) }
                assertTrue(started.await(5, TimeUnit.SECONDS))
                task.cancel()
                release.countDown()
                task.cancelAndJoin()
                assertNull(loader.peek("row", byteArrayOf(1)))
                assertTrue(loader.load("row", byteArrayOf(1)) != null)
                assertEquals(2, calls.get())
            } finally {
                release.countDown()
                loader.close()
            }
        }

    @Test
    fun `closing screen during decode prevents late cache writes and further work`() =
        runBlocking {
            val started = CountDownLatch(1)
            val release = CountDownLatch(1)
            val calls = AtomicInteger()
            val loader =
                ClipboardThumbnailLoader {
                    calls.incrementAndGet()
                    started.countDown()
                    assertTrue(release.await(5, TimeUnit.SECONDS))
                    bitmap()
                }
            try {
                val task = async(kotlinx.coroutines.Dispatchers.Default) { loader.load("row", byteArrayOf(1)) }
                assertTrue(started.await(5, TimeUnit.SECONDS))
                loader.close()
                release.countDown()
                task.await()
                assertNull(loader.peek("row", byteArrayOf(1)))
                assertNull(loader.load("another", byteArrayOf(1)))
                assertEquals(1, calls.get())
            } finally {
                release.countDown()
                loader.close()
            }
        }

    @Test
    fun `three passes over 24 real previews decode once per content version`() =
        runBlocking {
            val calls = AtomicInteger()
            val loader =
                ClipboardThumbnailLoader { bytes ->
                    calls.incrementAndGet()
                    BitmapFactory.decodeByteArray(bytes, 0, bytes.size)
                }
            try {
                val bytes = png()
                repeat(3) {
                    repeat(24) { index -> assertTrue(loader.load("image-$index", bytes.copyOf()) != null) }
                }
                assertEquals(24, calls.get())
            } finally {
                loader.close()
            }
        }

    private fun bitmap(): Bitmap = Bitmap.createBitmap(4, 4, Bitmap.Config.ARGB_8888)

    private fun png(): ByteArray {
        val source = Bitmap.createBitmap(160, 160, Bitmap.Config.ARGB_8888)
        return try {
            ByteArrayOutputStream().use { stream ->
                source.compress(Bitmap.CompressFormat.PNG, 100, stream)
                stream.toByteArray()
            }
        } finally {
            source.recycle()
        }
    }
}

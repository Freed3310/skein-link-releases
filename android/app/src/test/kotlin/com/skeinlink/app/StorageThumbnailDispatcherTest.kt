package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

class StorageThumbnailDispatcherTest {
    @Test
    fun `queue is bounded to capacity with only two concurrent generators and survives failure`() =
        runBlocking {
            val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
            val entered = CountDownLatch(2)
            val release = CountDownLatch(1)
            val active = AtomicInteger()
            val maximum = AtomicInteger()
            val results = Channel<Message.StorageThumbnailResult>(Channel.UNLIMITED)
            val dispatcher =
                StorageThumbnailDispatcher(scope, { request ->
                    val count = active.incrementAndGet()
                    maximum.updateAndGet { maxOf(it, count) }
                    entered.countDown()
                    try {
                        check(release.await(5, TimeUnit.SECONDS))
                        if (request.requestId == "failure") error("decode failed")
                        Message.StorageThumbnailResult(request.requestId, request.entryId, imageData = byteArrayOf(1))
                    } finally {
                        active.decrementAndGet()
                    }
                }, capacity = 4)
            try {
                assertTrue(dispatcher.submit(request("failure"), { true }) { results.send(it) })
                assertTrue(dispatcher.submit(request("active"), { true }) { results.send(it) })
                assertTrue(entered.await(5, TimeUnit.SECONDS))
                repeat(4) { assertTrue(dispatcher.submit(request("queued-$it"), { true }) { results.send(it) }) }
                assertFalse(dispatcher.submit(request("overflow"), { true }) { results.send(it) })
                release.countDown()
                val responses = withTimeout(5000) { List(6) { results.receive() } }
                assertEquals(2, maximum.get())
                assertEquals(
                    setOf("failure", "active") + (0..3).map { "queued-$it" },
                    responses.map { it.requestId }.toSet(),
                )
                assertEquals("preview_unavailable", responses.single { it.requestId == "failure" }.error)
                assertTrue(dispatcher.submit(request("after-failure"), { true }) { results.send(it) })
                assertEquals("after-failure", withTimeout(5000) { results.receive().requestId })
            } finally {
                release.countDown()
                dispatcher.close()
                scope.cancel()
                results.cancel()
            }
        }

    @Test
    fun `reconnected session does not receive old generated results and close rejects more work`() =
        runBlocking {
            val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
            val entered = CountDownLatch(2)
            val release = CountDownLatch(1)
            val results = Channel<Message.StorageThumbnailResult>(Channel.UNLIMITED)
            val session = AtomicInteger(1)
            val dispatcher =
                StorageThumbnailDispatcher(scope, { request ->
                    if (request.requestId.startsWith("old")) {
                        entered.countDown()
                        check(release.await(5, TimeUnit.SECONDS))
                    }
                    Message.StorageThumbnailResult(request.requestId, request.entryId, imageData = byteArrayOf(1))
                })
            try {
                repeat(
                    2,
                ) { assertTrue(dispatcher.submit(request("old-$it"), { session.get() == 1 }) { results.send(it) }) }
                assertTrue(entered.await(5, TimeUnit.SECONDS))
                assertTrue(dispatcher.submit(request("old-queued"), { session.get() == 1 }) { results.send(it) })
                session.set(2)
                release.countDown()
                assertTrue(dispatcher.submit(request("new"), { session.get() == 2 }) { results.send(it) })
                assertEquals("new", withTimeout(5000) { results.receive().requestId })
                dispatcher.close()
                assertFalse(dispatcher.submit(request("closed"), { true }) { results.send(it) })
            } finally {
                release.countDown()
                dispatcher.close()
                scope.cancel()
                results.cancel()
            }
        }

    private fun request(id: String) = Message.StorageThumbnailRequest(id, "entry", 256)
}

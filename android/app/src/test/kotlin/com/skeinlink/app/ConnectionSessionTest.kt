package com.skeinlink.app

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.yield
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class ConnectionSessionTest {
    @Test
    fun `incoming failure cancels transport and outbound workers before session exits`() =
        runTest {
            val transportCancelled = CompletableDeferred<Unit>()
            val outboundCancelled = CompletableDeferred<Unit>()
            var failure: Throwable? = null

            try {
                runConnectionSession(
                    runTransport = {
                        try {
                            awaitCancellation()
                        } finally {
                            transportCancelled.complete(Unit)
                        }
                    },
                    syncOutbound = {
                        try {
                            awaitCancellation()
                        } finally {
                            outboundCancelled.complete(Unit)
                        }
                    },
                    collectIncoming = {
                        yield()
                        error("incoming failed")
                    },
                )
            } catch (e: IllegalStateException) {
                failure = e
            }

            assertEquals("incoming failed", failure?.message)
            assertTrue(transportCancelled.isCompleted)
            assertTrue(outboundCancelled.isCompleted)
        }

    @Test
    fun `normal completion of one worker cancels the rest of the session`() =
        runTest {
            val outboundCancelled = CompletableDeferred<Unit>()
            val incomingCancelled = CompletableDeferred<Unit>()

            runConnectionSession(
                runTransport = { yield() },
                syncOutbound = {
                    try {
                        awaitCancellation()
                    } finally {
                        outboundCancelled.complete(Unit)
                    }
                },
                collectIncoming = {
                    try {
                        awaitCancellation()
                    } finally {
                        incomingCancelled.complete(Unit)
                    }
                },
            )

            assertTrue(outboundCancelled.isCompleted)
            assertTrue(incomingCancelled.isCompleted)
        }
}

package com.skeinlink.features.files

import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.lang.management.ManagementFactory

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
@OptIn(ExperimentalCoroutinesApi::class)
class SyncFolderScanLoadTest {
    @Test
    fun `ten minutes idle schedule reduces queries without rereading stable content`() =
        runTest {
            val provider =
                SyncFolderProviderFixture().apply {
                    install()
                    notifying = false
                }
            repeat(1000) { provider.write("group-${it / 100}/file-$it.txt", "x".repeat(256)) }
            val documents = SyncFolderDocuments(provider.app, provider.tree)
            val baseline =
                documents.scan().associate { doc ->
                    doc.relativePath to
                        Message.SyncFolderEntry(
                            relativePath = doc.relativePath,
                            sizeBytes = doc.sizeBytes,
                            modifiedAt = doc.modifiedAt,
                            sha256 = doc.sha256,
                            versionId = "baseline",
                        )
                }
            assertEquals(256_000L, provider.readBytes)
            provider.readBytes = 0
            provider.listings = 0
            val cpu = ManagementFactory.getThreadMXBean()
            val beforeLegacy = cpu.currentThreadCpuTime
            repeat(60) { assertEquals(1000, documents.scan(baseline).size) }
            val legacyCpu = cpu.currentThreadCpuTime - beforeLegacy
            val legacyQueries = provider.listings
            provider.listings = 0
            val beforeAdaptive = cpu.currentThreadCpuTime
            var passes = 0
            backgroundScope.launch {
                SyncFolderPoller().run(Channel(Channel.CONFLATED)) {
                    passes++
                    assertEquals(1000, documents.scan(baseline).size)
                    SyncFolderPass.IDLE
                }
            }
            advanceTimeBy(600_000)
            val adaptiveCpu = cpu.currentThreadCpuTime - beforeAdaptive
            assertEquals(12, passes)
            assertEquals(660, legacyQueries)
            assertEquals(132, provider.listings)
            assertEquals(0L, provider.readBytes)
            println(
                "POINT6_LOAD files=1000 dirs=10 virtualWindowMs=600000 legacyScans=60 adaptiveScans=$passes " +
                    "legacyQueries=$legacyQueries adaptiveQueries=${provider.listings} " +
                    "stableReadBytes=${provider.readBytes} hostLegacyCpuNs=$legacyCpu hostAdaptiveCpuNs=$adaptiveCpu",
            )
        }
}

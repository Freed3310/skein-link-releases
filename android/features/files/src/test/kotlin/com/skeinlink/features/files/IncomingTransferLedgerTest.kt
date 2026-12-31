package com.skeinlink.features.files

import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test
import java.nio.file.Files

class IncomingTransferLedgerTest {
    @Test
    fun `partial checkpoint and terminal result survive process recreation`() {
        val directory = Files.createTempDirectory("skein-link-ledger").toFile()
        try {
            val file = directory.resolve("ledger.bin")
            val initial = record()
            val first = IncomingTransferLedger(file)
            first.begin(initial)
            first.setExpectedDigest(initial.transferId, FULL_DIGEST)
            first.checkpoint(initial.transferId, 5, PREFIX_DIGEST)

            val afterKill = requireNotNull(IncomingTransferLedger(file).record(initial.transferId))
            assertEquals(5, afterKill.confirmedOffset)
            assertEquals(PREFIX_DIGEST, afterKill.prefixSha256)
            assertEquals(IncomingTransferState.PARTIAL, afterKill.state)

            val completing = IncomingTransferLedger(file)
            completing.checkpoint(initial.transferId, 17, FULL_DIGEST)
            completing.markPublishing(initial.transferId)
            completing.complete(initial.transferId, "content://downloads/42")

            val afterLostAck = requireNotNull(IncomingTransferLedger(file).record(initial.transferId))
            assertEquals(IncomingTransferState.COMPLETED, afterLostAck.state)
            assertEquals(true, afterLostAck.terminalSuccess)
            assertEquals("content://downloads/42", afterLostAck.publishedUri)
        } finally {
            directory.deleteRecursively()
        }
    }

    @Test
    fun `existing transfer id cannot be started with changed metadata`() {
        val directory = Files.createTempDirectory("skein-link-ledger").toFile()
        try {
            val ledger = IncomingTransferLedger(directory.resolve("ledger.bin"))
            ledger.begin(record())

            assertThrows(IllegalStateException::class.java) {
                ledger.begin(record().copy(fileName = "changed.txt"))
            }
            assertEquals("report.txt", ledger.record("transfer-1")?.fileName)
        } finally {
            directory.deleteRecursively()
        }
    }

    @Test
    fun publishingStateSurvivesOrdinaryErrorHandlingUntilRecoveryDecidesOutcome() {
        val directory = Files.createTempDirectory("skein-link-publishing-ledger").toFile()
        try {
            val file = directory.resolve("ledger.bin")
            val ledger = IncomingTransferLedger(file)
            val initial = record()
            ledger.begin(initial)
            ledger.setExpectedDigest(initial.transferId, FULL_DIGEST)
            ledger.checkpoint(initial.transferId, initial.sizeBytes, FULL_DIGEST)
            ledger.markPublishing(initial.transferId)

            ledger.terminate(initial.transferId, IncomingTransferState.FAILED, "late_callback_failed")
            assertEquals(
                IncomingTransferState.PUBLISHING,
                IncomingTransferLedger(file).record(initial.transferId)?.state,
            )

            ledger.terminate(
                initial.transferId,
                IncomingTransferState.FAILED,
                "publication_recovery_failed",
                allowPublishing = true,
            )
            assertEquals(IncomingTransferState.FAILED, IncomingTransferLedger(file).record(initial.transferId)?.state)
        } finally {
            directory.deleteRecursively()
        }
    }

    private fun record(): IncomingTransferRecord {
        val now = System.currentTimeMillis()
        return IncomingTransferRecord(
            transferId = "transfer-1",
            kind = IncomingTransferKind.FILE_OFFER,
            requestId = null,
            destinationDirectoryId = null,
            fileName = "report.txt",
            mimeType = "text/plain",
            sizeBytes = 17,
            peerId = "peer-1",
            destination =
                TransferDestinationDescriptor(
                    kind = TransferDestinationKind.FILESYSTEM,
                    stagingLocator = "/tmp/.transfer-1.skeinpart",
                    folderLocator = "file:///tmp",
                    targetLocator = "/tmp/report.txt",
                ),
            ownerGeneration = "owner-1",
            expectedSha256 = null,
            confirmedOffset = 0,
            prefixSha256 = EMPTY_SHA256,
            state = IncomingTransferState.PARTIAL,
            terminalSuccess = null,
            terminalError = null,
            publishedUri = null,
            createdAt = now,
            updatedAt = now,
        )
    }

    private companion object {
        const val PREFIX_DIGEST = "9b1dd2c28033f34616882fa6ab31937f1de6d570cbbb680c5657e646f461ec89"
        const val FULL_DIGEST = "1c30b3ee7c296917625e9d1369a02af92cfde82d3ae761e4b129631429ffa41d"
    }
}

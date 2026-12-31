package com.skeinlink.core.golden

import com.skeinlink.core.pairing.PairingPayloadCodec
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.protocol.UnsupportedMessageEnvelopeVersion
import kotlinx.serialization.ExperimentalSerializationApi
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

@OptIn(ExperimentalSerializationApi::class)
class WireFixtureManifestTest {
    private val directory = File("src/test/resources/golden")

    @Test
    fun `manifest inventories every fixture and every current message type`() {
        val manifest = manifest()
        assertEquals(manifest.size, manifest.map { it[0] }.toSet().size)
        val files =
            directory
                .listFiles()!!
                .filter { it.extension == "hex" }
                .map { it.name }
                .toSet()
        assertEquals(files, manifest.map { it[0] }.toSet())
        val coverage =
            directory
                .resolve("coverage.tsv")
                .readLines()
                .drop(1)
                .map { it.split('\t') }
        assertTrue(coverage.all { it.size == 2 && it[1] in setOf("covered", "uncovered") })
        assertEquals(coverage.size, coverage.map { it[0] }.toSet().size)
        val descriptor = Message.serializer().descriptor.getElementDescriptor(1)
        val types = (0 until descriptor.elementsCount).map { descriptor.getElementDescriptor(it).serialName }.toSet()
        assertEquals(types, coverage.map { it[0] }.toSet())
        val covered = manifest.filter { it[2] != "unsupported" && it[1] != "pairing_payload" }.map { it[1] }.toSet()
        assertEquals(covered, coverage.filter { it[1] == "covered" }.map { it[0] }.toSet())
        assertEquals(WireFixtureCases.all().keys, manifest.filter { it[2] == "case" }.map { it[3] }.toSet())
        val androidOnly = manifest.filter { it[2] == "legacy_android_receiver" }.map { it[1] }.toSet()
        assertEquals(setOf("contact_save", "place_call", "send_mms"), androidOnly)
        for (row in manifest) {
            assertTrue(row[2] in setOf("legacy", "legacy_android_receiver", "case", "unsupported"))
            bytes(row[0])
            if (row[2] != "unsupported") {
                assertTrue(row[4] in manifest.map { it[0] })
                assertTrue(row[5] in manifest.map { it[0] })
            }
        }
    }

    @Test
    fun `both peers bytes decode to typed cases and Android encoding stays frozen`() {
        val cases = WireFixtureCases.all()
        for (row in manifest().filter { it[2] == "case" }) {
            val expected = cases.getValue(row[3])
            val decoded = MessageCodec.decode(bytes(row[0]))
            assertEquals(row[0], expected::class, decoded::class)
            assertArrayEquals(row[0], MessageCodec.encode(expected), MessageCodec.encode(decoded))
            assertArrayEquals(row[0], bytes(row[4]), MessageCodec.encode(expected))
        }
    }

    @Test
    fun `all legacy fixtures decode and retain their existing encoded bytes`() {
        for (row in manifest().filter { it[2].startsWith("legacy") }) {
            val raw = bytes(row[0])
            val reencoded =
                if (row[1] == "pairing_payload") {
                    PairingPayloadCodec.encode(PairingPayloadCodec.decode(raw))
                } else {
                    val message = MessageCodec.decode(raw)
                    MessageCodec.encode(message)
                }
            assertArrayEquals(row[0], raw, reencoded)
        }
    }

    @Test
    fun `unknown shared envelope versions are rejected with exact version`() {
        for (row in manifest().filter { it[2] == "unsupported" }) {
            val failure =
                assertThrows(row[0], UnsupportedMessageEnvelopeVersion::class.java) {
                    MessageCodec.decode(bytes(row[0]))
                }
            assertEquals(row[3].toInt(), failure.foundVersion)
        }
    }

    private fun manifest(): List<List<String>> {
        val lines = directory.resolve("manifest.tsv").readLines()
        assertEquals("fixture\ttype\tpolicy\tcase\tandroidEncoding\tmacEncoding", lines.first())
        return lines.drop(1).map { line ->
            line.split('\t').also { assertEquals(line, 6, it.size) }
        }
    }

    private fun bytes(name: String): ByteArray {
        assertTrue("Unsafe fixture name: $name", name.matches(Regex("[a-z0-9_]+\\.hex")))
        val hex = directory.resolve(name).readText().trim()
        assertTrue(name, hex.isNotEmpty() && hex.length % 2 == 0 && hex.all { it in '0'..'9' || it in 'a'..'f' })
        return hex.chunked(2).map { it.toInt(16).toByte() }.toByteArray()
    }
}

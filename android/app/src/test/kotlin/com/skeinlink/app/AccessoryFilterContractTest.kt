package com.skeinlink.app

import com.skeinlink.core.transport.UsbAccessoryProtocol
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

class AccessoryFilterContractTest {
    private val filter = File("src/main/res/xml/accessory_filter.xml").readText()
    private val manifest = File("src/main/AndroidManifest.xml").readText()

    @Test
    fun `filter file exists where the manifest points`() {
        assertTrue("accessory_filter.xml не найден", filter.isNotBlank())
    }

    @Test
    fun `manufacturer and model match the shared protocol constants`() {
        assertEquals(UsbAccessoryProtocol.MANUFACTURER, attribute("manufacturer"))
        assertEquals(UsbAccessoryProtocol.MODEL, attribute("model"))
        assertEquals(UsbAccessoryProtocol.VERSION, attribute("version"))
    }

    @Test
    fun `USB attach reuses the existing MainActivity`() {
        val mainActivity =
            Regex("""(?s)<activity\s+[^>]*android:name="\.MainActivity"[^>]*>""")
                .find(manifest)
                ?.value
                .orEmpty()
        assertTrue(
            "MainActivity должна быть singleTask для USB attach",
            mainActivity.contains("android:launchMode=\"singleTask\""),
        )
    }

    private fun attribute(name: String): String? =
        Regex("""(?m)^\s*$name="([^"]*)"""").find(filter)?.groupValues?.get(1)
}

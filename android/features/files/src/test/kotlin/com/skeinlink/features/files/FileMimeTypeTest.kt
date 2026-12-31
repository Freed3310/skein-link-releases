package com.skeinlink.features.files

import org.junit.Assert.assertEquals
import org.junit.Test

class FileMimeTypeTest {
    private val knownExtensions = mapOf("jpg" to "image/jpeg")

    @Test
    fun `a declared type that says something is kept as is`() {
        assertEquals("image/png", resolve("photo.jpg", "image/png"))
    }

    @Test
    fun `octet-stream is replaced by the type the extension implies`() {
        assertEquals("application/vnd.android.package-archive", resolve("app-release.apk", "application/octet-stream"))
    }

    @Test
    fun `a missing declared type falls back to the extension too`() {
        assertEquals("image/jpeg", resolve("holiday.jpg", null))
        assertEquals("image/jpeg", resolve("holiday.jpg", "  "))
    }

    @Test
    fun `the extension is matched regardless of case`() {
        assertEquals("application/vnd.android.package-archive", resolve("APP-RELEASE.APK", "*/*"))
    }

    @Test
    fun `apk resolves even when the system table does not know it`() {
        assertEquals("application/vnd.android.package-archive", resolve("app-release.apk", null))
    }

    @Test
    fun `an unknown extension keeps the generic type rather than inventing one`() {
        assertEquals("application/octet-stream", resolve("archive.wat", "application/octet-stream"))
        assertEquals("application/octet-stream", resolve("README", null))
    }

    private fun resolve(
        fileName: String,
        declared: String?,
    ): String = resolveMimeType(fileName, declared) { knownExtensions[it] }
}

package com.skeinlink.features.files

import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Test
import java.io.File
import java.util.Locale
import kotlin.random.Random

class DirectoryEntryOrderingTest {
    @Test
    fun `prepared keys preserve legacy ordering across default locales`() {
        val names = listOf("I", "i", "İ", "ı", "É", "é", "ß", "ss", "А", "а", "file2", "file10", ".hidden")
        val files =
            (0 until 2000)
                .map { index -> CountingFile("parent-$index", names[index % names.size], directory = index % 7 == 0) }
                .shuffled(Random(517))
        val previousLocale = Locale.getDefault()
        try {
            for (locale in listOf(Locale.ROOT, Locale.forLanguageTag("tr-TR"), Locale.forLanguageTag("ru-RU"))) {
                Locale.setDefault(locale)
                val expected =
                    files.sortedWith(
                        compareByDescending<File> { it.isDirectory }
                            .thenBy { it.name.lowercase(Locale.ROOT) }
                            .thenBy { it.name },
                    )
                files.forEach { it.resetCounts() }
                val actual = sortedDirectoryEntries(files.asSequence())
                expected.zip(actual).forEach { (left, right) -> assertSame(left, right) }
                assertEquals(files.size, actual.size)
                files.forEach {
                    assertEquals(1, it.directoryReads)
                    assertEquals(1, it.nameReads)
                }
            }
        } finally {
            Locale.setDefault(previousLocale)
        }
    }

    @Test
    fun `equal keys retain incoming order and directories precede files`() {
        val first = CountingFile("first", "same", directory = false)
        val second = CountingFile("second", "same", directory = false)
        val folder = CountingFile("third", "z", directory = true)
        val result = sortedDirectoryEntries(sequenceOf(first, second, folder))
        assertSame(folder, result[0])
        assertSame(first, result[1])
        assertSame(second, result[2])
        assertEquals(emptyList<File>(), sortedDirectoryEntries(emptySequence()))
    }

    @Test
    fun `directory type is read once even if it changes during sorting`() {
        val changing = CountingFile("first", "z", directory = true, flipAfterRead = true)
        val file = CountingFile("second", "a", directory = false)
        val result = sortedDirectoryEntries(sequenceOf(file, changing))
        assertSame(changing, result.first())
        assertEquals(1, changing.directoryReads)
        assertEquals(1, changing.nameReads)
    }

    private class CountingFile(
        parent: String,
        private val entryName: String,
        private val directory: Boolean,
        private val flipAfterRead: Boolean = false,
    ) : File(parent, entryName) {
        var directoryReads = 0
            private set
        var nameReads = 0
            private set

        override fun isDirectory(): Boolean {
            directoryReads++
            return if (flipAfterRead && directoryReads > 1) !directory else directory
        }

        override fun getName(): String {
            nameReads++
            return entryName
        }

        fun resetCounts() {
            directoryReads = 0
            nameReads = 0
        }
    }
}

package com.skeinlink.features.files

import java.io.File
import java.util.Locale

internal fun sortedDirectoryEntries(children: Sequence<File>): List<File> =
    children
        .map(::DirectorySortEntry)
        .sortedWith(
            compareByDescending<DirectorySortEntry> { it.isDirectory }
                .thenBy { it.normalizedName }
                .thenBy { it.name },
        ).map { it.file }
        .toList()

private class DirectorySortEntry(
    val file: File,
) {
    val isDirectory = file.isDirectory
    val name = file.name
    val normalizedName = name.lowercase(Locale.ROOT)
}

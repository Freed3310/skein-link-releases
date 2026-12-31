package com.skeinlink.app

import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

internal class SnapshotPageAssembler<T : Any>(
    private val syncIdOf: (T) -> String,
    private val indexOf: (T) -> Int,
    private val countOf: (T) -> Int,
) {
    private val mutex = Mutex()
    private var pending: Pending<T>? = null

    fun isValid(page: T): Boolean {
        val count = countOf(page)
        return count > 0 && indexOf(page) in 0 until count
    }

    suspend fun accept(page: T): List<T>? =
        mutex.withLock {
            val current = pending
            val target =
                if (current == null || current.syncId != syncIdOf(page) || current.pageCount != countOf(page)) {
                    Pending<T>(syncIdOf(page), countOf(page)).also { pending = it }
                } else {
                    current
                }
            target.pages[indexOf(page)] = page
            if (target.pages.size != target.pageCount) return@withLock null
            pending = null
            target.pages
                .toSortedMap()
                .values
                .toList()
        }

    private class Pending<T>(
        val syncId: String,
        val pageCount: Int,
        val pages: MutableMap<Int, T> = mutableMapOf(),
    )
}

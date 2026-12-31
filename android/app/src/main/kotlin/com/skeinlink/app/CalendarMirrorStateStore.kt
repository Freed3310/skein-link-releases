package com.skeinlink.app

import android.content.Context

internal class CalendarMirrorStateStore(
    context: Context,
    namespace: String? = null,
) {
    private val preferences =
        context.applicationContext.getSharedPreferences(PREFERENCES_NAME + namespace.orEmpty(), Context.MODE_PRIVATE)

    @Synchronized
    fun detectMissing(
        prefix: String,
        currentKeys: Set<String>,
    ): Set<String> {
        val baseline = preferences.getStringSet(calendarBaselineKey(prefix), emptySet()).orEmpty().toSet()
        val missing = missingMirrorKeys(baseline, currentKeys)
        if (missing.isNotEmpty()) {
            val persisted =
                preferences
                    .edit()
                    .putStringSet(calendarPendingKey(prefix), pendingDeletions(prefix) + missing)
                    .commit()
            check(persisted) { "Could not persist calendar deletion journal" }
        }
        return pendingDeletions(prefix)
    }

    @Synchronized
    fun markDeletion(
        prefix: String,
        eventKey: String,
    ) {
        val persisted =
            preferences
                .edit()
                .putStringSet(calendarPendingKey(prefix), pendingDeletions(prefix) + eventKey)
                .commit()
        check(persisted) { "Could not persist calendar deletion tombstone" }
    }

    @Synchronized
    fun pendingDeletions(prefix: String): Set<String> =
        preferences.getStringSet(calendarPendingKey(prefix), emptySet()).orEmpty().toSet()

    @Synchronized
    fun recordSnapshot(
        prefix: String,
        sourceKeys: Set<String>,
    ) {
        val stillPending = pendingDeletions(prefix).intersect(sourceKeys)
        val persisted =
            preferences
                .edit()
                .putStringSet(calendarBaselineKey(prefix), sourceKeys)
                .putStringSet(calendarPendingKey(prefix), stillPending)
                .commit()
        check(persisted) { "Could not persist calendar snapshot baseline" }
    }

    @Synchronized
    fun confirmDeletion(
        prefix: String,
        eventKey: String,
    ) {
        val persisted =
            preferences
                .edit()
                .putStringSet(
                    calendarBaselineKey(prefix),
                    preferences.getStringSet(calendarBaselineKey(prefix), emptySet()).orEmpty() - eventKey,
                ).putStringSet(calendarPendingKey(prefix), pendingDeletions(prefix) - eventKey)
                .commit()
        check(persisted) { "Could not confirm calendar deletion journal" }
    }

    private companion object {
        const val PREFERENCES_NAME = "calendar-mirror-state"
    }
}

private fun calendarBaselineKey(prefix: String) = "baseline:$prefix"

private fun calendarPendingKey(prefix: String) = "pending-delete:$prefix"

internal fun missingMirrorKeys(
    baseline: Set<String>,
    currentKeys: Set<String>,
): Set<String> = baseline - currentKeys

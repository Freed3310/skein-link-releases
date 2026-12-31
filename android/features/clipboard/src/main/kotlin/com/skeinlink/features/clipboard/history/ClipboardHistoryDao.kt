package com.skeinlink.features.clipboard.history

import androidx.room.Dao
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.Query
import androidx.room.Transaction
import kotlinx.coroutines.flow.Flow

@Suppress("TooManyFunctions")
@Dao
interface ClipboardHistoryDao {
    @Query("SELECT * FROM clipboard_history ORDER BY pinnedAt DESC, createdAt DESC")
    fun observeAll(): Flow<List<ClipboardHistoryEntity>>

    @Query(
        """
        SELECT * FROM clipboard_history WHERE contentType = 'IMAGE'
        AND substr(CAST(text AS BLOB), 1, length(:pixelPrefix)) != :pixelPrefix
        """,
    )
    suspend fun legacyImages(pixelPrefix: ByteArray): List<ClipboardHistoryEntity>

    @Query("SELECT * FROM clipboard_history WHERE text = :text LIMIT 1")
    suspend fun findByText(text: String): ClipboardHistoryEntity?

    @Query("SELECT * FROM clipboard_history WHERE eventId = :eventId LIMIT 1")
    suspend fun findByEventId(eventId: String): ClipboardHistoryEntity?

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    suspend fun upsert(entity: ClipboardHistoryEntity)

    @Query("DELETE FROM clipboard_history WHERE id IN (:ids)")
    suspend fun deleteByIds(ids: List<String>)

    @Transaction
    suspend fun mergeEquivalentImages(
        entry: ClipboardHistoryEntity,
        duplicateIds: List<String>,
    ) {
        deleteByIds(duplicateIds)
        upsert(entry)
    }

    @Query("SELECT imageFileName FROM clipboard_history WHERE imageFileName IS NOT NULL")
    suspend fun imageFileNames(): List<String>

    @Transaction
    suspend fun upsertBumping(
        contentKey: String,
        contentType: ClipboardHistoryContentType,
        imagePreview: ByteArray?,
        imageFileName: String?,
        imageMimeType: String?,
        source: ClipboardSource,
        originDeviceId: String?,
        eventId: String?,
        createdAt: Long,
        newId: String,
    ): Boolean {
        val eventWasAlreadyRecorded = eventId != null && findByEventId(eventId) != null
        return if (eventWasAlreadyRecorded) {
            false
        } else {
            val existing = findByText(contentKey)
            val existingIsNewer = existing != null && existing.createdAt > createdAt
            val remoteWinsTimestampTie =
                existing != null &&
                    existing.createdAt == createdAt &&
                    existing.source == ClipboardSource.REMOTE &&
                    source == ClipboardSource.LOCAL
            if (existingIsNewer || remoteWinsTimestampTie) {
                false
            } else {
                upsert(
                    ClipboardHistoryEntity(
                        id = existing?.id ?: newId,
                        text = contentKey,
                        contentType = contentType,
                        imagePreview = imagePreview,
                        imageFileName = imageFileName,
                        imageMimeType = imageMimeType,
                        source = source,
                        createdAt = createdAt,
                        originDeviceId = originDeviceId,
                        eventId = eventId,
                        pinnedAt = existing?.pinnedAt,
                    ),
                )
                true
            }
        }
    }

    @Query(
        """
        DELETE FROM clipboard_history WHERE pinnedAt IS NULL AND id NOT IN (
            SELECT id FROM clipboard_history WHERE pinnedAt IS NULL ORDER BY createdAt DESC LIMIT :limit
        )
        """,
    )
    suspend fun trimToLimit(limit: Int)

    @Query(
        """
        UPDATE clipboard_history SET pinnedAt = CASE WHEN :pinned THEN
            MAX(:now, COALESCE((SELECT MAX(pinnedAt) FROM clipboard_history), 0) + 1)
            ELSE NULL END WHERE id = :id
        """,
    )
    suspend fun setPinned(
        id: String,
        pinned: Boolean,
        now: Long,
    )

    @Query("DELETE FROM clipboard_history WHERE pinnedAt IS NULL")
    suspend fun clearUnpinned()

    @Query("DELETE FROM clipboard_history")
    suspend fun clearAll()
}

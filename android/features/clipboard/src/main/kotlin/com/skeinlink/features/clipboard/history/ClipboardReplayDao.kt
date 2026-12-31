package com.skeinlink.features.clipboard.history

import androidx.room.Dao
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.Query

@Dao
interface ClipboardReplayDao {
    @Insert(onConflict = OnConflictStrategy.IGNORE)
    suspend fun insert(event: ClipboardReplayEventEntity): Long

    @Query("DELETE FROM clipboard_replay_events")
    suspend fun clearAll()
}

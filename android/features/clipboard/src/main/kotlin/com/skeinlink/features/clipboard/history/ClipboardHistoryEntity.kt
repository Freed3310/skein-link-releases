package com.skeinlink.features.clipboard.history

import androidx.room.ColumnInfo
import androidx.room.Entity
import androidx.room.Index
import androidx.room.PrimaryKey
import androidx.room.TypeConverter

enum class ClipboardSource { LOCAL, REMOTE }

enum class ClipboardHistoryContentType { TEXT, IMAGE }

@Entity(
    tableName = "clipboard_history",
    indices = [
        Index(value = ["text"], unique = true),
        Index(value = ["eventId"], unique = true),
    ],
)
data class ClipboardHistoryEntity(
    @PrimaryKey val id: String,
    val text: String,
    @ColumnInfo(defaultValue = "'TEXT'")
    val contentType: ClipboardHistoryContentType,
    val imagePreview: ByteArray?,
    val imageFileName: String?,
    val imageMimeType: String?,
    val source: ClipboardSource,
    val createdAt: Long,
    val originDeviceId: String?,
    val eventId: String?,
    @ColumnInfo(defaultValue = "NULL")
    val pinnedAt: Long? = null,
) {
    val isPinned: Boolean get() = pinnedAt != null
}

class ClipboardSourceConverters {
    @TypeConverter
    fun fromSource(source: ClipboardSource): String = source.name

    @TypeConverter
    fun toSource(value: String): ClipboardSource = ClipboardSource.valueOf(value)

    @TypeConverter
    fun fromContentType(type: ClipboardHistoryContentType): String = type.name

    @TypeConverter
    fun toContentType(value: String): ClipboardHistoryContentType = ClipboardHistoryContentType.valueOf(value)
}

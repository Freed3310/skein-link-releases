package com.skeinlink.features.clipboard.history

import android.content.Context
import androidx.room.Database
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.TypeConverters
import androidx.room.migration.Migration
import androidx.sqlite.db.SupportSQLiteDatabase

private const val DATABASE_NAME = "skeinlink_clipboard_history.db"

@Database(
    entities = [ClipboardHistoryEntity::class, ClipboardReplayEventEntity::class],
    version = 5,
    exportSchema = true,
)
@TypeConverters(ClipboardSourceConverters::class)
abstract class ClipboardDatabase : RoomDatabase() {
    abstract fun clipboardHistoryDao(): ClipboardHistoryDao

    abstract fun clipboardReplayDao(): ClipboardReplayDao

    companion object {
        private val instances = mutableMapOf<String?, ClipboardDatabase>()

        fun getInstance(
            context: Context,
            namespace: String? = null,
        ): ClipboardDatabase =
            synchronized(this) {
                instances.getOrPut(namespace) {
                    val name = if (namespace == null) DATABASE_NAME else "$namespace-$DATABASE_NAME"
                    Room
                        .databaseBuilder(context.applicationContext, ClipboardDatabase::class.java, name)
                        .addMigrations(MIGRATION_1_2, MIGRATION_2_3, MIGRATION_3_4, MIGRATION_4_5)
                        .build()
                }
            }

        private val MIGRATION_1_2 =
            object : Migration(1, 2) {
                override fun migrate(db: SupportSQLiteDatabase) {
                    db.execSQL(
                        """
                        CREATE TABLE IF NOT EXISTS `clipboard_replay_events` (
                            `originDeviceId` TEXT NOT NULL,
                            `eventId` TEXT NOT NULL,
                            `recordedAt` INTEGER NOT NULL,
                            PRIMARY KEY(`originDeviceId`, `eventId`)
                        )
                        """.trimIndent(),
                    )
                }
            }

        internal val MIGRATION_2_3 =
            object : Migration(2, 3) {
                override fun migrate(db: SupportSQLiteDatabase) {
                    db.execSQL(
                        "ALTER TABLE `clipboard_history` " +
                            "ADD COLUMN `contentType` TEXT NOT NULL DEFAULT 'TEXT'",
                    )
                    db.execSQL(
                        "ALTER TABLE `clipboard_history` ADD COLUMN `imagePreview` BLOB DEFAULT NULL",
                    )
                }
            }

        internal val MIGRATION_3_4 =
            object : Migration(3, 4) {
                override fun migrate(db: SupportSQLiteDatabase) {
                    db.execSQL(
                        "ALTER TABLE `clipboard_history` ADD COLUMN `imageFileName` TEXT DEFAULT NULL",
                    )
                    db.execSQL(
                        "ALTER TABLE `clipboard_history` ADD COLUMN `imageMimeType` TEXT DEFAULT NULL",
                    )
                }
            }

        internal val MIGRATION_4_5 =
            object : Migration(4, 5) {
                override fun migrate(db: SupportSQLiteDatabase) {
                    db.execSQL("ALTER TABLE `clipboard_history` ADD COLUMN `pinnedAt` INTEGER DEFAULT NULL")
                }
            }
    }
}

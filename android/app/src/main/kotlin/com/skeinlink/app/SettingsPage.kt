package com.skeinlink.app

import androidx.annotation.StringRes

internal enum class SettingsPage(
    @StringRes val titleRes: Int,
) {
    OVERVIEW(R.string.settings_title),
    CONNECTION(R.string.settings_category_connection),
    SYNCHRONIZATION(R.string.settings_category_sync),
    FILES_AND_MEDIA(R.string.settings_category_files),
    CALLS_AND_MESSAGES(R.string.settings_category_calls),
    PERMISSIONS(R.string.settings_category_permissions),
    APPEARANCE(R.string.settings_category_appearance),
    ABOUT(R.string.settings_category_about),
}

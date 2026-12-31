package com.skeinlink.app

enum class SettingsSectionTarget {
    SYNCHRONIZATION,
    CALENDAR,
}

internal fun SettingsSectionTarget?.settingsPage(): SettingsPage =
    when (this) {
        SettingsSectionTarget.SYNCHRONIZATION,
        SettingsSectionTarget.CALENDAR,
        -> SettingsPage.SYNCHRONIZATION
        null -> SettingsPage.OVERVIEW
    }

internal fun SettingsSectionTarget?.returnsToHomeOnBack(): Boolean = this == SettingsSectionTarget.CALENDAR

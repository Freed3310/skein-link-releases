package com.skeinlink.design

enum class AppThemeChoice {
    SYSTEM,
    LIGHT,
    DARK,
    ;

    companion object {
        fun fromStorage(value: String?): AppThemeChoice = entries.firstOrNull { it.name == value } ?: SYSTEM
    }
}
